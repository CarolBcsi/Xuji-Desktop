using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed record CapturePosition(string Collection,string SiteId,int Season,int Episode,long Aid,string Bvid,
    string State,int? Current,int? Proposed){
    public string Action=>Proposed==null?"不参与排序":Current==null?"公开未入集":Current==Proposed?"顺序一致":"位置不符";
    public string Part=>$"S{Season} · 第 {Episode} 集";
}
public sealed record CaptureView(CaptureSession Session,CaptureAssessment Assessment,CapturePosition[] Rows,int Blocked){
    public CaptureDelta[] Changes{get;init;}=[];
    public string Comparison{get;init;}="";
    public string Stamp=>$"{Session.Id}:{Session.Revision}:{Blocked}";
}
public sealed record FileCaptureResult(CaptureView View,int Passed,string[] Failures);
public sealed partial class Store {
    void InitCaptureFaults()=>Exec("""
        CREATE TABLE IF NOT EXISTS capture_unread(batch TEXT NOT NULL,stamp TEXT NOT NULL,PRIMARY KEY(batch,stamp))
        """);
    static bool SameCapture(CaptureSession? latest,CaptureSession expected)=>
        latest!=null&&latest.Id==expected.Id&&latest.Account==expected.Account&&latest.Revision==expected.Revision;
    // Mark all selected pages before import. A process interruption or a bad replacement must
    // not turn the last good revision into a fresh "complete" result. Store no source paths.
    public FileCaptureResult ImportCaptureFiles(CaptureSession expected,IReadOnlyList<string> files,bool collections,bool replace,CancellationToken token=default)
        =>WithCollectionPage(expected.Account,()=>ImportCaptureFilesCore(expected,files,collections,replace,token));
    FileCaptureResult ImportCaptureFilesCore(CaptureSession expected,IReadOnlyList<string> files,bool collections,bool replace,CancellationToken token){
        if(files.Count is <1 or >200)throw new ArgumentException("每次可选 1 至 200 个同类型文件。");
        token.ThrowIfCancellationRequested();
        var paths=files.ToArray();
        string Stamp(string path)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (collections?"collection:":"page:")+Path.GetFullPath(path).ToUpperInvariant())));
        var keys=paths.Select(Stamp).ToArray();
        if(keys.Distinct().Count()!=keys.Length)throw new ArgumentException("一次不能重复选择同一份文件。");
        var current=CurrentCapture(expected.Account);
        if(!SameCapture(current,expected))throw new InvalidOperationException("采集轮次已变化，请先重新载入。");
        InitCaptureFaults();
        Atomic(()=>{
            foreach(string key in keys)Exec("INSERT OR IGNORE INTO capture_unread VALUES($0,$1)",expected.Id,key);
            return true;
        });
        var errors=new List<string>();
        for(int i=0;i<paths.Length;i++){
            token.ThrowIfCancellationRequested();
            try{
                current=collections?SaveCaptureCollection(current!,CaptureImport.ReadCollection(paths[i]),replace)
                                   :SaveCapturePage(current!,CaptureImport.ReadPage(paths[i]),replace);
                Exec("DELETE FROM capture_unread WHERE batch=$0 AND stamp=$1",expected.Id,keys[i]);
            }catch(Exception e)when(e is IOException or InvalidOperationException or ArgumentException or
                UnauthorizedAccessException or NotSupportedException or InvalidDataException or FormatException){
                string error=e is InvalidDataException or InvalidOperationException?e.Message:"无法读取本机文件";
                errors.Add($"第 {i+1} 份：{error}");
            }
        }
        return new(CaptureOverview(expected.Account),paths.Length-errors.Count,errors.ToArray());
    }
    public CaptureView CaptureOverview(string account){
        InitCaptureFaults();
        var session=CurrentCapture(account)??throw new InvalidOperationException("该 UID 没有采集轮次，请先建立。");
        var check=ArchiveCapture.Evaluate(account,session.CollectionCount,session.Pages,session.Collections,DateTimeOffset.UtcNow);
        using var query=Cmd("SELECT COUNT(*) FROM capture_unread WHERE batch=$0",session.Id);
        var unread=Convert.ToInt32(query.ExecuteScalar());
        if(unread!=0)check=check with{Complete=false,Manifest=null,Message=$"仍有 {unread} 份未成功。修正后从相同路径重读，或另开轮次。"};
        var rows=check.Complete?Positions(check.Manifest!):[];
        var (changes,note)=check.Complete?CaptureChanges(session,rows):(Array.Empty<CaptureDelta>(),"");
        var view=new CaptureView(session,check,rows,unread){Changes=changes,Comparison=note};
        if(CaptureStamp(account)!=view.Stamp)throw new InvalidOperationException("采集期间已更新，请刷新。");
        return view;
    }
    static CapturePosition[] Positions(string manifest){
        using var doc=JsonDocument.Parse(manifest);
        var root=doc.RootElement;
        var current=new Dictionary<long,int>();
        foreach(var c in root.GetProperty("collections").EnumerateArray()){
            int p=0;
            foreach(var aid in c.GetProperty("members").EnumerateArray())current.Add(aid.GetInt64(),++p);
        }
        var ordered=root.GetProperty("archives").EnumerateArray()
            .GroupBy(x=>x.GetProperty("collection").GetString()!).OrderBy(x=>x.Key,StringComparer.Ordinal);
        var rows=new List<CapturePosition>();
        foreach(var group in ordered){
            int next=0;
            foreach(var item in group.OrderBy(x=>x.GetProperty("episode").GetInt32())){
                long aid=item.GetProperty("aid").GetInt64();
                string state=item.GetProperty("state").GetString() switch{
                    "public"=>"公开","review"=>"在审","-60"=>"转码中","-6" or "1" or "2"=>"处理中",
                    "-2"=>"退回","-50"=>"仅自见","-4"=>"锁定",_=>"待核实"};
                rows.Add(new(group.Key,item.GetProperty("siteId").GetString()!,item.GetProperty("season").GetInt32(),
                    item.GetProperty("episode").GetInt32(),aid,item.GetProperty("bvid").GetString()!,state,
                    current.TryGetValue(aid,out int pos)?pos:null,state=="公开"?++next:null));
            }
        }
        return rows.ToArray();
    }
    string CurrentManifest(string account,CaptureSession? expected=null){
        var view=CaptureOverview(account);
        if(expected!=null&&!SameCapture(view.Session,expected))throw new InvalidOperationException("本轮数据已变化，请重新核对。");
        if(!view.Assessment.Complete||view.Assessment.Manifest==null)throw new InvalidOperationException(view.Assessment.Message);
        return view.Assessment.Manifest;
    }
    public ArchiveGateReport CheckCapturedDraft(string account,string siteId,string collection,int season,int episode){
        var view=CaptureOverview(account);
        if(!view.Assessment.Complete)throw new InvalidOperationException(view.Assessment.Message);
        using var doc=JsonDocument.Parse(view.Assessment.Manifest!);
        var gate=ArchiveReconcile.CheckDraftDocument(doc.RootElement,account,siteId,collection,season,episode,DateTimeOffset.UtcNow);
        if(CaptureStamp(account)!=view.Stamp)throw new InvalidOperationException("轮次已改变，请重新核对。");
        if(view.Changes.Any(x=>x.Manual&&x.SiteId==siteId&&x.Season==season&&x.Episode==episode))
            return gate with{Verdict="跨轮待核实",Reason="与上轮相比稿件缺失或双 ID、季集、合集归属冲突。不能视为已删除，不得重投。"};
        return gate;
    }
    public ArchiveReport CompareCaptured(ArchiveLedger ledger,string account){
        using var doc=JsonDocument.Parse(CurrentManifest(account));
        return ArchiveReconcile.CompareDocument(ledger,doc.RootElement,account,DateTimeOffset.UtcNow);
    }
    public void ExportCapture(CaptureSession expected,string destination){
        if(!Path.IsPathFullyQualified(destination)||destination.StartsWith('\\')||destination.AsSpan(2).Contains(':')||
            !string.Equals(Path.GetExtension(destination),".json",StringComparison.OrdinalIgnoreCase)||
            new DriveInfo(Path.GetPathRoot(destination)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("请在本机固定磁盘选择新的 JSON 文件。");
        MediaEngine.RejectLinks(destination);
        if(File.Exists(destination)||Directory.Exists(destination))throw new InvalidDataException("不覆盖文件，请另选名称。");
        var json=CurrentManifest(expected.Account,expected);
        var temp=Path.Combine(Path.GetDirectoryName(destination)!,"xuji-"+Guid.NewGuid().ToString("N")+".partial");
        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            output.Write(Encoding.UTF8.GetBytes(json));output.Flush(true);
        }
        if(CurrentManifest(expected.Account,expected)!=json)throw new InvalidOperationException("核对结果变化，已中止导出。");
        File.Move(temp,destination,false);
    }
}
