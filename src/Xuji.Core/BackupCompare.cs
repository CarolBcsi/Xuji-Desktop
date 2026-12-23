using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public enum BackupChange { Same, Expected, Added, Missing, Count, Content }
public sealed record BackupDifference(string Database,string Table,long? Left,long? Right,BackupChange Change) {
    public string Description=>Change switch{
        BackupChange.Same=>"一致",BackupChange.Expected=>"隔离预期变化",
        BackupChange.Added=>"新增表",BackupChange.Missing=>"缺表",
        BackupChange.Count=>"数量变化",_=>"同数内容或列变化"
    };
    public string Before=>Left?.ToString(CultureInfo.InvariantCulture)??"缺表";
    public string After=>Right?.ToString(CultureInfo.InvariantCulture)??"缺表";
}

public sealed class BackupComparison {
    internal string Revision {get;}
    public bool IsRestore {get;}
    public string Pairing {get;}
    public string Control {get;}
    public bool Matched {get;}
    public IReadOnlyList<BackupDifference> Tables {get;}
    internal BackupComparison(string revision,bool restore,string pairing,string control,bool structure,List<BackupDifference> rows){
        Revision=revision;IsRestore=restore;Pairing=pairing;Control=control;
        Tables=rows.AsReadOnly();
        Matched=structure&&rows.All(x=>x.Change is BackupChange.Same or BackupChange.Expected);
    }
    public string Report(){
        var b=new StringBuilder(IsRestore?"隔离还原核对":"双快照核对").AppendLine(Matched?" · 一致":" · 有差异");
        b.AppendLine(Pairing).AppendLine(Control).AppendLine("两侧清单与各自数据库已核验。只比较表列和记录，不包含媒体或线上数据。");
        b.AppendLine("资料库\t业务表\t左侧\t右侧\t结论");
        foreach(var row in Tables)b.AppendLine($"{row.Database}\t{row.Table}\t{row.Before}\t{row.After}\t{row.Description}");
        return b.ToString();
    }
}

public static class BackupCompare {
    const string Main="offline.db",Aux=Main+".simulated-platform.db";
    static string Local(string path){
        if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':'))
            throw new IOException("仅支持本机绝对路径。");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable)||
           full.Split(Path.DirectorySeparatorChar).Any(s=>s.EndsWith('.')||s.EndsWith(' ')||
               System.Text.RegularExpressions.Regex.IsMatch(s,@"^[^ .]{1,6}~[0-9]+(\.[^.]{1,3})?$")))
            throw new IOException("请选择本机磁盘上的完整目录。");
        MediaEngine.RejectLinks(full);
        return full;
    }
    // Keep both manifests and all component files non-writable until the report is built.
    // A read-only SQLite open may still create WAL sidecars. Reject WAL headers before SQLite opens.
    internal sealed class Pinned : IDisposable {
        readonly List<FileStream> pins=[];
        internal string Folder {get;}
        internal BackupResult Snapshot {get;}
        internal string Revision {get;}
        internal Pinned(string path,string side,CancellationToken token){
            Folder=Local(path);
            if(Folder.EndsWith(".partial",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException(side+"尚未完成。");
            try{
                token.ThrowIfCancellationRequested();
                var manifest=Pin("snapshot.json");
                if(manifest.Length is <=0 or >1048576)throw new InvalidDataException(side+"清单大小异常。");
                Revision=Convert.ToHexString(SHA256.HashData(manifest));
                manifest.Position=0;
                var declaration=JsonSerializer.Deserialize<BackupResult>(manifest);
                if(declaration?.Files is not {Length:1 or 2} files||files[0]?.Name!=Main||
                   files.Length==2&&files[1]?.Name!=Aux)throw new InvalidDataException(side+"清单结构不完整。");
                Check();
                var platform=File.Exists(Path.Combine(Folder,Aux));
                if(platform!=(files.Length==2))throw new InvalidDataException(side+
                    (platform?"存在清单外的模拟平台库。":"缺少清单声明的模拟平台库。"));
                Span<byte> header=stackalloc byte[20];
                foreach(var name in new[]{Main,Aux}){
                    token.ThrowIfCancellationRequested();
                    if(name==Aux&&!platform)continue;
                    var db=Pin(name);
                    db.ReadExactly(header);
                    if(!header[..16].SequenceEqual("SQLite format 3\0"u8)||header[18]!=1||header[19]!=1)
                        throw new InvalidDataException(side+"不是固化的 SQLite 快照，拒绝活动库和 WAL 格式。");
                }
                token.ThrowIfCancellationRequested();
                Snapshot=OfflineBackup.Verify(Folder);
                Check();
                token.ThrowIfCancellationRequested();
            }catch(JsonException e){
                Dispose();throw new InvalidDataException(side+"备份清单格式无效。",e);
            }catch(FileNotFoundException e){
                Dispose();
                throw new InvalidDataException(side+"缺少"+(Path.GetFileName(e.FileName)==Aux?"清单声明的模拟平台库。":"清单或主库。"),e);
            }catch{Dispose();throw;}
        }
        FileStream Pin(string name){
            var handle=File.OpenRead(Local(Path.Combine(Folder,name)));
            pins.Add(handle);return handle;
        }
        internal void Check(){
            Local(Folder);
            foreach(var name in new[]{Main,Aux}){
                var path=Local(Path.Combine(Folder,name));
                if(Directory.Exists(path)||new FileInfo(path).LinkTarget!=null)throw new InvalidDataException("快照组件不能是目录或链接。");
                foreach(var ext in new[]{"-wal","-shm","-journal"}){
                    var sidecar=path+ext;
                    if(File.Exists(sidecar)||Directory.Exists(sidecar)||new FileInfo(sidecar).LinkTarget!=null)
                        throw new InvalidDataException("快照有活动日志或异常旁路文件，请重新创建备份。");
                }
            }
            if(Snapshot!=null&&(Snapshot.Files.Length!=pins.Count-1||
                File.Exists(Path.Combine(Folder,Aux))!=(Snapshot.Files.Length==2)))
                throw new InvalidDataException("核对期间模拟库配对发生变化。");
        }
        public void Dispose(){foreach(var f in pins)f.Dispose();}
    }

    sealed record Digest(long Count,string Actual,string Expected);
    static byte[] RowHash(object[] values){
        using var buffer=new MemoryStream();
        using var writer=new BinaryWriter(buffer,Encoding.UTF8,true);
        foreach(var value in values)switch(value){
            case DBNull:writer.Write((byte)0);break;
            case long n:writer.Write((byte)1);writer.Write(n);break;
            case double n:writer.Write((byte)2);writer.Write(n);break;
            case string text:writer.Write((byte)3);writer.Write(text);break;
            case byte[] blob:writer.Write((byte)4);writer.Write(blob.Length);writer.Write(blob);break;
            default:throw new InvalidDataException("存在不支持的字段类型。");
        }
        return SHA256.HashData(buffer.GetBuffer().AsSpan(0,checked((int)buffer.Length)));
    }
    static string Aggregate(byte[] schema,List<byte[]> rows,CancellationToken token){
        // Multiset, not XOR: duplicates remain significant and rowids/page order do not.
        rows.Sort((a,b)=>a.AsSpan().SequenceCompareTo(b));
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(schema);
        foreach(var item in rows){token.ThrowIfCancellationRequested();hash.AppendData(item);}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    static Digest Table(SqliteConnection db,string table,bool restore,CancellationToken token,bool release=false,long? maxEvent=null){
        using var command=db.CreateCommand();
        command.CommandText="SELECT * FROM main.\""+table.Replace("\"","\"\"")+"\"";
        if(table=="events"&&maxEvent.HasValue){
            command.CommandText+=" ORDER BY id LIMIT $rows";
            command.Parameters.AddWithValue("$rows",maxEvent.Value);
        }
        using var rows=command.ExecuteReader();
        var columns=Enumerable.Range(0,rows.FieldCount).Select(rows.GetName).ToArray();
        var schema=RowHash(columns);
        var actual=new List<byte[]>();
        List<byte[]>? expected=(restore&&table is "control" or "jobs")||(release&&table=="offline_submissions")?[]:null;
        var values=new object[rows.FieldCount];
        while(rows.Read()){
            token.ThrowIfCancellationRequested();
            rows.GetValues(values);
            actual.Add(RowHash(values));
            if(expected==null)continue;
            int Field(string column)=>Array.IndexOf(columns,column) is var i&&i>=0?i:throw new InvalidDataException("任务控制列缺失。");
            if(table=="control"){
                values[Field("intent")]="stopped";
                var ix=Field("generation");
                values[ix]=checked((long)values[ix]+1);
            }else if(table=="offline_submissions"){
                if(values[Field("state")] is "intent")values[Field("state")]="unknown";
            }else if(values[Field("state")] is "ready")values[Field("state")]="paused";
            expected.Add(RowHash(values));
        }
        var digest=Aggregate(schema,actual,token);
        return new(actual.Count,digest,expected==null?digest:Aggregate(schema,expected,token));
    }
    // Compare the old event prefix, not just its length. The activation transaction
    // appends release events, fences pending intents and invalidates the generation.
    internal static void CheckTrial(SqliteConnection before,SqliteConnection after,BackupFile baseline,BackupFile trial,bool upgrade,CancellationToken token){
        var expected=baseline.Tables.Keys.ToHashSet(StringComparer.Ordinal);
        if(upgrade)expected.Add("installed_version");
        if(!expected.SetEquals(trial.Tables.Keys))throw new InvalidDataException("试开分支表结构变化。");
        foreach(var (name,count) in baseline.Tables){
            if(upgrade&&name=="installed_version")continue;
            var old=Table(before,name,upgrade,token,upgrade);
            var current=Table(after,name,false,token,false,upgrade&&name=="events"?count:null);
            if(old.Expected!=current.Actual)throw new InvalidDataException("试开分支业务记录变化。");
        }
        if(!upgrade)return;
        using var q=before.CreateCommand();
        q.CommandText="SELECT count(*) FROM offline_submissions WHERE state='intent'";
        var pending=baseline.Tables.ContainsKey("offline_submissions")?(long)q.ExecuteScalar()!:0;
        using var events=after.CreateCommand();
        events.CommandText="SELECT kind FROM events ORDER BY id LIMIT -1 OFFSET $count";
        events.Parameters.AddWithValue("$count",baseline.Tables["events"]);
        using var reader=events.ExecuteReader();
        if((pending>0&&(!reader.Read()||reader.GetString(0)!="STOP_PENDING"))||
            !reader.Read()||reader.GetString(0)!="RELEASE_STOP"||reader.Read())
            throw new InvalidDataException("试升停机凭据不符。");
    }
    static Dictionary<string,Digest> Read(Pinned set,BackupFile file,bool restore,CancellationToken token){
        token.ThrowIfCancellationRequested();
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Local(Path.Combine(set.Folder,file.Name)),Mode=SqliteOpenMode.ReadOnly,
            Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=2
        }.ToString());
        db.Open();
        using var interrupt=token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var begin=db.CreateCommand();
        begin.CommandText="PRAGMA trusted_schema=OFF;PRAGMA query_only=ON;BEGIN;";
        begin.ExecuteNonQuery();
        var result=new Dictionary<string,Digest>(StringComparer.Ordinal);
        try{
            foreach(var (table,count) in file.Tables){
                token.ThrowIfCancellationRequested();
                var digest=Table(db,table,restore,token);
                if(digest.Count!=count)throw new InvalidDataException("核对期间记录数变化。");
                result.Add(table,digest);
            }
        }catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        return result;
    }
    static string Label(string name,ref int anonymous)=>name switch{
        "control"=>"运行控制","jobs"=>"演练任务","shows"=>"番剧库","events"=>"事件",
        "imports"=>"导入批次","import_reports"=>"导入报告","fixture_receipts"=>"模拟回执",
        "render_jobs"=>"渲染任务","offline_submissions"=>"离线投稿","render_completion"=>"出片凭据",
        "sample_delivery"=>"样例交付","continuity_sample"=>"连续性采样",
        _=>"其他表 "+(++anonymous).ToString("D3",CultureInfo.InvariantCulture)
    };

    public static Task<BackupComparison> Compare(string first,string second,bool restore=false,CancellationToken token=default)=>
        Task.Run(()=>Process(first,second,restore,token,null,null),token);
    public static Task Export(string first,string second,BackupComparison prior,string output,CancellationToken token=default)=>
        Task.Run(()=>Process(first,second,prior.IsRestore,token,prior,output),token);

    static BackupComparison Process(string first,string second,bool restore,CancellationToken token,BackupComparison? prior,string? output){
        using var left=new Pinned(first,"左侧",token);
        using var right=new Pinned(second,"右侧",token);
        if(left.Folder.Equals(right.Folder,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("请选择两个不同的快照目录。");
        var a=left.Snapshot.Files;var b=right.Snapshot.Files;
        var paired=a.Length==b.Length;
        var pairing=paired?a.Length==2?"两侧均含主库和模拟平台库":"两侧均仅有主库，未备份模拟平台库":
            (a.Length==1?"左侧":"右侧")+"缺少模拟平台库，不能认定两侧一致";
        if(restore&&paired&&a.Length==2&&a[1].Sha256!=b[1].Sha256){
            paired=false;pairing+="；隔离模拟库文件已变更";
        }
        var state=$"主库：{(a[0].Intent=="stopped"?"停止":"演练")} / 代次 {a[0].Generation} → {(b[0].Intent=="stopped"?"停止":"演练")} / 代次 {b[0].Generation}";
        bool fenced=!restore||b[0].Intent=="stopped"&&a[0].Generation<long.MaxValue&&b[0].Generation==a[0].Generation+1;
        if(restore)state+=fenced?"；已停止且代次递增 1":"；不符合隔离停机代次要求";
        var changes=new List<BackupDifference>();
        for(int i=0;i<Math.Max(a.Length,b.Length);i++){
            var l=i<a.Length?Read(left,a[i],restore&&i==0,token):[];
            var r=i<b.Length?Read(right,b[i],false,token):[];
            int anonymous=0;
            foreach(var name in l.Keys.Union(r.Keys,StringComparer.Ordinal).Order(StringComparer.Ordinal)){
                var before=l.GetValueOrDefault(name);var after=r.GetValueOrDefault(name);
                var kind=before==null?BackupChange.Added:after==null?BackupChange.Missing:
                    before.Count!=after.Count?BackupChange.Count:
                    before.Expected!=after.Actual?BackupChange.Content:
                    before.Actual!=after.Actual?BackupChange.Expected:BackupChange.Same;
                changes.Add(new(i==0?"主库":"模拟平台",Label(name,ref anonymous),before?.Count,after?.Count,kind));
            }
        }
        left.Check();right.Check();token.ThrowIfCancellationRequested();
        var result=new BackupComparison(left.Revision+right.Revision,restore,pairing,state,fenced&&paired,changes);
        if(prior!=null){
            if(prior.Revision!=result.Revision||prior.Report()!=result.Report())throw new InvalidOperationException("快照已变化，请重新核对后导出。");
            var path=Local(output!);
            if(!Path.GetExtension(path).Equals(".txt",StringComparison.OrdinalIgnoreCase)||new FileInfo(path).LinkTarget!=null||
                new[]{left,right}.Any(x=>path.StartsWith(x.Folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("报告只能另存为快照目录之外的新文本文件。");
            var bytes=Encoding.UTF8.GetBytes(result.Report());
            token.ThrowIfCancellationRequested();
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            file.Write(bytes);file.Flush(true);
        }
        return result;
    }
}
