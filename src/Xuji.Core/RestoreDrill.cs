using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record DrillPreview(string Snapshot,string Revision,string Version,string Target,string Intent,long Generation,
    long Bytes,long RequiredBytes,int Files,int Tables,RestoreInventoryRow[] Inventory,RestoreReceiptRow[] Receipts){
    public bool NeedsReview=>Inventory.Any(x=>x.Review)||Receipts.Any(x=>x.Review);
}
public sealed record DrillResult(string Directory,string Baseline,string Trial,string SourceRevision,string Target,
    long RestoredGeneration,long TrialGeneration,int Tables,bool NeedsReview);

public static class RestoreDrill {
    const string Developer="开发版",Unknown="未标记",Proof="drill.json",Main="offline.db";
    sealed record Receipt(string Source,string Version,string Target,string Baseline,string Before,string Trial,string After,int Tables,bool Review);
    static string Seal(byte[] bytes)=>"drill-"+Convert.ToHexString(SHA256.HashData(bytes))[..32];
    static void Require(bool valid,string detail){
        if(!valid)throw new InvalidDataException(detail);
    }
    static Version Parse(string version){
        if(!Version.TryParse(version,out var v)||v.Build<0||v.Revision!=-1||v.ToString()!=version)
            throw new InvalidDataException("安装标记不是规范三段版本号。");
        return v;
    }
    static bool Upgrade(string previous,string target){
        if(target==Developer)return false;
        var v=Parse(target);
        if(previous==Unknown)return true;
        var src=Parse(previous);
        if(src>v)throw new InvalidOperationException("源库版本更高，不能降版试开。");
        return src!=v;
    }
    static SqliteConnection Open(string folder,string name=Main){
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(folder,name),Mode=SqliteOpenMode.ReadOnly,Pooling=false,Cache=SqliteCacheMode.Private
        }.ToString());
        try{
            db.Open();
            using var q=db.CreateCommand();
            q.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON; BEGIN;";
            q.ExecuteNonQuery();
            return db;
        }catch{db.Dispose();throw;}
    }
    static string Marker(SqliteConnection db,BackupFile main){
        if(!main.Tables.TryGetValue("installed_version",out var rows))return Unknown;
        using var q=db.CreateCommand();
        q.CommandText="SELECT version FROM installed_version WHERE id=1";
        if(rows!=1||q.ExecuteScalar() is not string version)
            throw new InvalidDataException("安装标记损坏。");
        return Parse(version).ToString();
    }
    static DrillPreview Preview(BackupCompare.Pinned pin,CancellationToken token){
        var files=pin.Snapshot.Files;
        var main=files[0];
        using var db=Open(pin.Folder);
        var version=Marker(db,main);
        var target=Store.InstalledVersion??Developer;
        var upgrade=Upgrade(version,target);
        Require(main.Generation<long.MaxValue-(upgrade?2:1),"代次不足以安全试开。");
        var size=files.Sum(f=>f.Bytes);
        var inventory=RestoreInventory.Read(pin.Folder,token);
        var receipts=RestoreReceipts.Read(pin.Folder,token);
        pin.Check();
        return new(pin.Folder,pin.Revision,version,target,main.Intent,main.Generation,size,
            checked(4*size+32L*1024*1024),files.Length,files.Sum(f=>f.Tables.Count),inventory,receipts);
    }
    static string Completed(string path){
        var dir=ShelfFiles.Folder(path);
        Require(!dir.Split(Path.DirectorySeparatorChar).Any(segment=>segment.EndsWith(".partial",StringComparison.OrdinalIgnoreCase)),
            "尚未发布的快照或目录不能用于演练。");
        return dir;
    }
    public static DrillPreview Inspect(string snapshot,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        using var pin=new BackupCompare.Pinned(Completed(snapshot),"所选快照",token);
        return Preview(pin,token);
    }
    static bool Inside(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||
        a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    public static Task<DrillResult> Run(DrillPreview preview,string root,CancellationToken token=default,IProgress<string>? progress=null)=>
        Task.Run(async ()=>{
            void Step(string name){
                token.ThrowIfCancellationRequested();
                progress?.Report(name);
                token.ThrowIfCancellationRequested();
            }
            Step("重新核验所选快照与磁盘空间");
            root=Completed(root);
            using var src=new BackupCompare.Pinned(Completed(preview.Snapshot),"预检源",token);
            Require(!Inside(root,src.Folder)&&!Inside(src.Folder,root),"演练目录不能与原快照重叠。");
            var p=Preview(src,token);
            Require(p.Revision==preview.Revision&&p.Target==preview.Target&&p.Version==preview.Version&&
                p.Generation==preview.Generation&&p.Inventory.SequenceEqual(preview.Inventory)&&p.Receipts.SequenceEqual(preview.Receipts),
                "快照或版本已变化，请重新预检。");
            // Leave room for the transient WAL/journal name as well as the longer auxiliary file.
            if(root.Length>150)throw new PathTooLongException("演练目录过长，请使用较短的本机资料目录。");
            if(new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace<p.RequiredBytes)throw new IOException("磁盘空间不足。");
            using var gate=new FileStream(Path.Combine(root,".drill.lock"),FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
            var stage=Directory.CreateDirectory(Path.Combine(root,"drill-"+Guid.NewGuid().ToString("N")+".partial")).FullName;
            Step("创建独立停机基线");
            var baseline=OfflineBackup.RestoreCore(src.Folder,ShelfFiles.Folder(stage),true);
            Step("核对原快照与停机基线的逐表记录");
            Require((await BackupCompare.Compare(src.Folder,baseline.Directory,true,token)).Matched,"原快照与隔离还原存在非预期变化。");
            Step("试开单独分支并检查二次打开");
            var branch=Directory.CreateDirectory(Path.Combine(stage,"branch")).FullName;
            var file=Path.Combine(branch,Main);
            foreach(var f in baseline.Files){
                token.ThrowIfCancellationRequested();
                var copy=Path.Combine(ShelfFiles.Folder(branch),f.Name);
                File.Copy(Path.Combine(baseline.Directory,f.Name),copy,false);
                Require(MediaEngine.Hash(copy)==f.Sha256,"试开副本与还原基线不符。");
            }
            for(int i=0;i<2;i++){
                token.ThrowIfCancellationRequested();
                using var store=new Store(file,false);
                if(Store.InstalledVersion is string installed)
                    Require(store.ActivateRelease(installed)==(i==0&&Upgrade(p.Version,p.Target)),"试升标记未保持幂等。");
                if(i==1)store.FreezeTrial();
            }
            Step("固化试开分支并校验停机状态");
            var trial=OfflineBackup.CreateCore(file,stage,8*1024*1024,true);
            foreach(var f in baseline.Files){
                var copy=Path.Combine(ShelfFiles.Folder(branch),f.Name);
                MediaEngine.RejectLinks(copy);
                File.Delete(copy);
            }
            Directory.Delete(branch,false);
            Receipt record;
            using(var left=new BackupCompare.Pinned(baseline.Directory,"还原基线",token))
            using(var right=new BackupCompare.Pinned(trial.Directory,"试开分支",token)){
                record=new(p.Revision,p.Version,p.Target,Path.GetFileName(left.Folder),left.Revision,
                    Path.GetFileName(right.Folder),right.Revision,p.Tables,p.NeedsReview);
            }
            var bytes=JsonSerializer.SerializeToUtf8Bytes(record);
            var final=Path.Combine(root,Seal(bytes));
            using(var output=new FileStream(Path.Combine(stage,Proof),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                output.Write(bytes);output.Flush(true);
            }
            Step("独立复核两套快照及升级差异");
            DrillResult result;
            using(var proof=File.OpenRead(Path.Combine(stage,Proof))){
                Require(proof.Length==bytes.Length&&SHA256.HashData(proof).SequenceEqual(SHA256.HashData(bytes)),"发布前演练凭据已变化。");
                result=Validate(stage,record,token);
            }
            src.Check();
            token.ThrowIfCancellationRequested();
            Directory.Move(stage,final);
            return result with{Directory=final,Baseline=Path.Combine(final,record.Baseline),Trial=Path.Combine(final,record.Trial)};
        },token);

    static DrillResult Validate(string directory,Receipt r,CancellationToken token){
        Require(Regex.IsMatch(r.Source??"", @"\A[A-F0-9]{64}\z")&&
            Regex.IsMatch(r.Baseline??"", @"\Abaseline\z|\Aisolated-[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z")&&
            Regex.IsMatch(r.Trial??"", @"\Atrial\z|\Asnapshot-[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z"),"演练记录格式异常。");
        using var left=new BackupCompare.Pinned(Path.Combine(directory,r.Baseline!),"还原基线",token);
        using var right=new BackupCompare.Pinned(Path.Combine(directory,r.Trial!),"试开分支",token);
        Require(left.Revision==r.Before&&right.Revision==r.After,"演练快照与凭据不符。");
        var a=left.Snapshot.Files;var b=right.Snapshot.Files;
        Require(a.Sum(f=>f.Tables.Count)==r.Tables&&a.Length==b.Length,"业务表数量或双库配对不符。");
        using var before=Open(left.Folder);
        using var after=Open(right.Folder);
        var upgrade=Upgrade(r.Version,r.Target);
        Require(Marker(before,a[0])==r.Version&&Marker(after,b[0])==(upgrade?r.Target:r.Version),"版本标记不符。");
        Require(a[0].Intent=="stopped"&&b[0].Intent=="stopped"&&a[0].Generation>0&&
            b[0].Generation==checked(a[0].Generation+(upgrade?1:0)),"未满足停机代次要求。");
        using var q=before.CreateCommand();
        q.CommandText="SELECT 1 FROM jobs WHERE state='ready' LIMIT 1";
        Require(q.ExecuteScalar()==null,"还原基线保留可运行任务。");
        BackupCompare.CheckTrial(before,after,a[0],b[0],upgrade,token);
        if(a.Length==2){
            using var l=Open(left.Folder,a[1].Name);
            using var h=Open(right.Folder,b[1].Name);
            BackupCompare.CheckTrial(l,h,a[1],b[1],false,token);
        }
        left.Check();right.Check();
        token.ThrowIfCancellationRequested();
        return new(directory,left.Folder,right.Folder,r.Source!,r.Target,a[0].Generation,b[0].Generation,r.Tables,r.Review);
    }
    static Receipt ReadReceipt(string dir){
        var file=Path.Combine(dir,Proof);
        MediaEngine.RejectLinks(file);
        using var input=File.OpenRead(file);
        Require(input.Length is >0 and <4096,"演练凭据大小异常。");
        var bytes=new byte[input.Length];
        input.ReadExactly(bytes);
        Require(Seal(bytes)==Path.GetFileName(dir),"演练凭据与目录标识不匹配。");
        return JsonSerializer.Deserialize<Receipt>(bytes)??throw new InvalidDataException("演练凭据损坏。");
    }
    public static Task<DrillResult> Verify(string directory,CancellationToken token=default)=>Task.Run(()=>{
        directory=Completed(directory);
        return Validate(directory,ReadReceipt(directory),token);
    },token);
    public static string[] List(string root){
        var results=new List<string>();
        foreach(var dir in Directory.EnumerateDirectories(Completed(root),"drill-*")){
            if(!Regex.IsMatch(Path.GetFileName(dir),@"\Adrill-[A-F0-9]{32}\z"))continue;
            try{
                var r=ReadReceipt(ShelfFiles.Folder(dir));
                bool Present(string leaf){
                    if(leaf==null||!Regex.IsMatch(leaf,@"\A(baseline|trial)\z|\A(isolated|snapshot)-[0-9]{8}-[0-9]{6}-[a-f0-9]{32}\z"))return false;
                    var sub=ShelfFiles.Folder(Path.Combine(dir,leaf));
                    return File.Exists(Path.Combine(sub,"snapshot.json"))&&File.Exists(Path.Combine(sub,Main));
                }
                if(Present(r.Baseline)&&Present(r.Trial))results.Add(dir);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException){}
        }
        return results.OrderByDescending(Directory.GetCreationTimeUtc).ToArray();
    }
}
