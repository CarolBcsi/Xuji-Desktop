using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record Correction(ReviewEvent Entry,long Generation,string Field){
    public SubmissionRow Old=>Entry.Evidence.Receipt;
    public string Episode=>$"{Old.Show} · S{Old.Season} 第{Old.Episode}集";
    public string Reason=>Entry.Evidence.Reason;
    public string OldId=>Old.Bvid;
    public string Material=>Entry.Evidence.SourceReady?"需选择并验片":"缺源，先申请补源";
}
public sealed record RevisionInput(Correction Target,string File,string Value);
public sealed record RevisionProof(Correction Target,string File,string Value,string Digest,string Version,string Encoder,string CoverDigest=""){
    public string Recipe=>"离线修订 · "+Target.Field;
    public string Label=>$"{Target.Episode} · {Target.OldId} · {Target.Field}：{Value} · {Path.GetFileName(File)} · {Digest[..12]}";
}
public sealed record RevisionRow(long Id,Correction Target,RevisionProof? Proof,string State,string Attempt,string Bvid,string Note){
    public string Label=>$"#{Id} {Target.Episode} · {State} · {Target.OldId} → {(Bvid==""?"—":Bvid)} · {Note}";
}
public sealed partial class Store {
    void InitRevisions()=>Exec("""
        CREATE TABLE IF NOT EXISTS revision_queue(
          id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
          predecessor TEXT NOT NULL,target TEXT NOT NULL,proof TEXT,version TEXT UNIQUE,
          state TEXT NOT NULL,attempt TEXT NOT NULL DEFAULT '',bvid TEXT NOT NULL DEFAULT '',note TEXT NOT NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS one_revision ON revision_queue(predecessor)
          WHERE state NOT IN ('已取消','已撤销','需重新预览');
        """);
    public List<RevisionRow> RevisionRows(){
        var rows=new List<RevisionRow>();
        if(!MigrationTable("revision_queue"))return rows;
        using var c=Cmd("SELECT id,target,proof,state,attempt,bvid,note FROM revision_queue ORDER BY id");
        using var r=c.ExecuteReader();
        while(r.Read())rows.Add(new(r.GetInt64(0),JsonSerializer.Deserialize<Correction>(r.GetString(1))!,
            r.IsDBNull(2)?null:JsonSerializer.Deserialize<RevisionProof>(r.GetString(2)),r.GetString(3),r.GetString(4),r.GetString(5),r.GetString(6)));
        return rows;
    }
    partial void RetireRevisionWork(string show,int season,int episode){
        if(!MigrationTable("revision_queue"))return;
        Exec("""
          UPDATE revision_queue SET state='已撤销',note='已剔除；若有未决尝试仅回账'
          WHERE show_id=$0 AND ($1=0 OR (season=$1 AND episode=$2)) AND state IN ('待补源','已确认')
          """,show,season,episode);
    }
    static string CorrectionField(string reason){
        var fields=new List<string>();
        if(reason.Contains("标题"))fields.Add("标题");
        if(Regex.IsMatch(reason,"简介|描述"))fields.Add("简介");
        if(reason.Contains("标签"))fields.Add("标签");
        if(reason.Contains("分区"))fields.Add("分区");
        if(Regex.IsMatch(reason,"字幕|音画|音轨|画质|黑屏|无声|音量|画面模糊"))fields.Add("修正成片");
        if(reason.Contains("封面"))fields.Add("封面");
        return fields.Count==1?fields[0]:"";
    }
    bool RevisionEligible(ReviewEvent entry,string? ownVersion=null){
        var e=entry.Evidence;var old=e.Receipt;
        if(entry.Archived||old.Account!=SampleAccount||!Rejected(e)||CorrectionField(e.Reason)==""||
           IsShowRemoved(old.Show)||IsReviewBlocked(old.Show,old.Season,old.Episode)||MigrationExcluded(old.Show)||
           !Shows().Any(x=>x.Id==old.Show&&x.Tracking&&x.Download&&x.Upload))return false;
        if(ReviewReceipts().LastOrDefault(x=>ReviewPolicy.SameEpisode(old,x))!=old)return false;
        if(Submissions().Any(x=>ReviewPolicy.SameEpisode(old,x)&&x.State!="accepted"&&
            !(x.Version==ownVersion&&x.State is "retry_ready" or "intent")))return false;
        var history=ReviewHistory().Where(x=>!x.Archived&&ReviewPolicy.SameEpisode(old,x.Evidence.Receipt)).ToArray();
        if(history.LastOrDefault(x=>x.Evidence.Receipt==old)!=entry||history.Any(x=>x.Id>entry.Id))return false;
        var latest=history.GroupBy(x=>x.Evidence.Receipt.Attempt).Select(g=>g.Last().Evidence).ToList();
        return latest.All(Rejected)&&Decide(e with{SourceReady=true},latest,true).Candidate;
    }
    public List<Correction> CorrectionCandidates(string filter){
        List<Correction> list=[];
        ReadHome(()=>{
            var g=Control().Generation;
            var queued=RevisionRows().Where(x=>x.State is not ("待补源" or "已取消" or "已撤销" or "需重新预览")).Select(x=>x.Target.Old.Attempt).ToHashSet();
            foreach(var entry in ReviewHistory().Where(x=>!x.Archived).Reverse().DistinctBy(x=>x.Evidence.Receipt.Attempt))
                if(entry.Evidence.Reason.Contains(filter.Trim(),StringComparison.OrdinalIgnoreCase)&&!queued.Contains(entry.Evidence.Receipt.Attempt)&&RevisionEligible(entry))
                    list.Add(new(entry,g,CorrectionField(entry.Evidence.Reason)));
        });
        return list.OrderBy(x=>x.Old.Show,StringComparer.Ordinal).ThenBy(x=>x.Old.Season).ThenBy(x=>x.Old.Episode).ToList();
    }
    void ValidateTarget(Correction target){
        if(Control()!=("stopped",target.Generation)||Dispatch().Mode!=WorkMode.Auto||
           target.Field!=CorrectionField(target.Reason)||!RevisionEligible(target.Entry))
            throw new InvalidOperationException("请选择正常自动并全部停止，重新核对最新回执、三项权限与原因。");
    }
    public int RequestRevisionSources(IReadOnlyList<Correction> selected,bool authorized)=>Atomic(()=>{
        if(!authorized||selected.Count is <1 or >50)throw new InvalidOperationException("须确认本次补源范围。");
        InitRevisions();
        int added=0;
        foreach(var target in selected){
            ValidateTarget(target);
            if(target.Entry.Evidence.SourceReady)throw new InvalidOperationException("已有素材证据，不重复申请。");
            var old=target.Old;
            var current=RevisionRows().SingleOrDefault(x=>x.Target.Old.Attempt==old.Attempt&&x.State is not ("已撤销" or "已取消" or "需重新预览"));
            if(current!=null){
                if(current.State=="待补源"&&current.Target.Entry==target.Entry)continue;
                throw new InvalidOperationException("已有其他申请，请核实。");
            }
            Exec("INSERT INTO revision_queue(show_id,season,episode,predecessor,target,state,note) VALUES($0,$1,$2,$3,$4,'待补源','等待手动接收授权成片，不下载、不渲染')",
                old.Show,old.Season,old.Episode,old.Attempt,JsonSerializer.Serialize(target));
            Event("REVISION_SOURCE_REQUEST",target.Episode+" "+old.Attempt);added++;
        }
        return added;
    });
    public void CancelRevision(RevisionRow snapshot)=>Atomic(()=>{
        if(Control().Intent!="stopped"||snapshot.State is not ("已确认" or "待补源")||
           !RevisionRows().Contains(snapshot)||snapshot.Proof!=null&&Submissions().Any(x=>x.Version==snapshot.Proof.Version))
            throw new InvalidOperationException("请停止后刷新。仅可取消尚未提交的补源或修订单。");
        Exec("UPDATE revision_queue SET state='已取消',version=NULL,note='人工取消，保留原件' WHERE id=$0",snapshot.Id);
        Event("REVISION_CANCEL",snapshot.Id.ToString());return true;
    });
    public async Task<RevisionProof> InspectRevision(RevisionInput input,CancellationToken token=default){
        var t=input.Target;ValidateTarget(t);
        var value=input.Value.Trim();
        if(value.Length is <1 or >200||value.Any(char.IsControl)||value==t.Reason||
            t.Field=="标题"&&value.Length>80||t.Field=="分区"&&(!int.TryParse(value,out var zone)||zone<=0))
            throw new InvalidDataException("请输入修正后的字段值，或说明成片已修正的内容；标题最多 80 字，分区用正整数。");
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置本机 FFmpeg。");
        var cover=t.Field=="封面"?await PostCover.Verify(value,encoder,token):"";
        if(!Path.IsPathFullyQualified(input.File))throw new InvalidDataException("请选择本机成片完整路径。");
        var file=Path.GetFullPath(input.File);IntakePath(file);
        var suffix=Regex.Match(Path.GetFileName(file),@"(?:^|[ _-])S(\d+)(?:E| 第)(\d+)(?:集)?(?: \[(?:显式长版|历史补档短版|历史补档较长|历史补档最长)\])?\.mp4$",RegexOptions.IgnoreCase);
        if(!suffix.Success||!int.TryParse(suffix.Groups[1].Value,out var season)||season!=t.Old.Season||
           !int.TryParse(suffix.Groups[2].Value,out var episode)||episode!=t.Old.Episode)
            throw new InvalidDataException("请选择季集匹配的本机成片，例如 番名 S1 第02集.mp4。");
        await MediaEngine.CheckSourceIdentity(file,token);
        using var stream=File.OpenRead(file);
        var info=await new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe")).Probe(file,token);
        if(info is not {VideoCodec:"h264",PixelFormat:"yuv420p",AudioCodec:"aac",Audio:true})throw new InvalidDataException("需要 H.264 8-bit 4:2:0 和 AAC 音轨。");
        var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,token));
        if(t.Field=="修正成片"&&(digest==t.Old.Version||RevisionRows().Any(x=>x.Proof?.Version==t.Old.Version&&x.Proof?.Digest==digest)))
            throw new InvalidOperationException("音画修正必须选择实际修改后的成片。");
        var prior=RevisionRows().FirstOrDefault(x=>x.Proof?.Version==t.Old.Version)?.Proof;
        if(t.Field!="修正成片"){
            var expected=prior?.Digest??t.Old.Version;
            if(expected.Length==64&&expected.All(Uri.IsHexDigit)&&!string.Equals(expected,digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("仅修改字段时必须选择原稿对应的成片，不能更换视频内容。");
            if(prior?.Target.Field==t.Field&&(t.Field=="封面"?prior.CoverDigest==cover:prior.Value==value))
                throw new InvalidDataException("修正内容与上一稿相同。");
        }
        var version=RevisionVersion(t,value,digest,cover);
        ValidateTarget(t);
        return new(t,file,value,digest,version,encoder,cover);
    }
    internal static string RevisionVersion(Correction t,string value,string digest,string cover)=>
        "rev1-"+Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{t.Old.Attempt,t.Field,value=t.Field=="封面"?cover:value,digest})));
    public async Task<int> ConfirmRevisions(IReadOnlyList<RevisionProof> selected,bool authorized,CancellationToken token=default){
        var rows=selected.ToArray();
        if(!authorized||rows.Length is <1 or >50||rows.DistinctBy(x=>x.Target.Old.Attempt).Count()!=rows.Length||
           rows.DistinctBy(x=>x.File,StringComparer.OrdinalIgnoreCase).Count()!=rows.Length)
            throw new InvalidOperationException("只允许确认 1–50 项独立修订，请勿重复选择回执或成片。");
        foreach(var p in rows)
            if(await InspectRevision(new(p.Target,p.File,p.Value),token)!=p)throw new InvalidOperationException("预览后文件或工具已变化，请重新检查。");
        return Atomic(()=>{
            InitRevisions();
            foreach(var p in rows){
                token.ThrowIfCancellationRequested();ValidateTarget(p.Target);
                var r=p.Target.Old;
                if(Submissions().Any(x=>x.Version==p.Version))throw new InvalidOperationException("该版本已有提交记录。");
                var existing=RevisionRows().SingleOrDefault(x=>x.Target.Old.Attempt==r.Attempt&&x.State is not ("已撤销" or "已取消" or "需重新预览"));
                if(existing==null&&p.Target.Entry.Evidence.SourceReady)
                    Exec("INSERT INTO revision_queue(show_id,season,episode,predecessor,target,proof,version,state,note) VALUES($0,$1,$2,$3,$4,$5,$6,'已确认','等待手动启动')",
                        r.Show,r.Season,r.Episode,r.Attempt,JsonSerializer.Serialize(p.Target),JsonSerializer.Serialize(p),p.Version);
                else if(existing is {State:"待补源"}&&existing.Target.Entry==p.Target.Entry)
                    Exec("UPDATE revision_queue SET state='已确认',target=$0,proof=$1,version=$2,note='补源到件已核对' WHERE id=$3",
                        JsonSerializer.Serialize(p.Target),JsonSerializer.Serialize(p),p.Version,existing.Id);
                else throw new InvalidOperationException("缺源请先申请补源；已确认或变化的任务不得重复登记。");
                Event("REVISION_CONFIRMED",r.Attempt+" "+p.Version);
            }
            return rows.Length;
        });
    }
}
