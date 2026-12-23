namespace Xuji.Core;
public sealed record CaptureDelta(string SiteId,int Season,int Episode,long Aid,string Bvid,string Kind,bool Manual){
    public string Target=>$"{SiteId} · S{Season} 第 {Episode} 集";
    public string Action=>Manual?"转人工，不得补投":Kind=="移出合集"?"原稿仍在，非删除":"仅对照";
}
public sealed partial class Store {
    public string CaptureStamp(string account){
        if(!ArchiveCapture.Id(account))return "";
        using(var schema=Cmd("SELECT count(*) FROM sqlite_master WHERE type='table' AND name IN ('capture_rounds','capture_unread')"))
            if(Convert.ToInt32(schema.ExecuteScalar())!=2)return "";
        using var stmt=Cmd("""
            SELECT id||':'||revision||':'||(SELECT COUNT(*) FROM capture_unread WHERE batch=id)
            FROM capture_rounds WHERE account=$0 ORDER BY seq DESC LIMIT 1
            """,account);
        return stmt.ExecuteScalar() as string??"";
    }
    (CaptureDelta[],string) CaptureChanges(CaptureSession session,CapturePosition[] rows){
        var prior=ReadCapture(session.Account,1);
        if(prior==null)return ([], "无上轮记录。");
        using var cmd=Cmd("SELECT count(*) FROM capture_unread WHERE batch=$0",prior.Id);
        if(Convert.ToInt32(cmd.ExecuteScalar())!=0)return ([], "上轮有未读文件，不能对照。");
        var times=prior.Pages.Select(p=>p.Captured).Concat(prior.Collections.Select(c=>c.Captured)).ToArray();
        if(times.Length==0||times.Max()>session.Pages.Select(p=>p.Captured).Concat(session.Collections.Select(c=>c.Captured)).Min())
            return ([], "上轮缺少时间或与本轮交叠，不能对照。");
        // History can explain a difference, but never supply missing members to the current manifest.
        var oldCheck=ArchiveCapture.Evaluate(session.Account,prior.CollectionCount,prior.Pages,prior.Collections,times.Max());
        if(!oldCheck.Complete)return ([], "上轮不完整，不能对照。");
        var old=Positions(oldCheck.Manifest!);
        var diff=new HashSet<CaptureDelta>();
        static (string,int,int) Key(CapturePosition v)=>(v.SiteId,v.Season,v.Episode);
        void Add(CapturePosition v,string kind,bool manual=false)=>diff.Add(new(v.SiteId,v.Season,v.Episode,v.Aid,v.Bvid,kind,manual));
        var aids=rows.ToDictionary(v=>v.Aid);
        var bvids=rows.ToDictionary(v=>v.Bvid);
        var episodes=rows.ToDictionary(Key);
        var seen=new HashSet<long>();
        foreach(var v in old){
            var matches=new[]{aids.GetValueOrDefault(v.Aid),bvids.GetValueOrDefault(v.Bvid),episodes.GetValueOrDefault(Key(v))}
                .OfType<CapturePosition>().Distinct().ToArray();
            foreach(var m in matches)seen.Add(m.Aid);
            if(matches.Length==0){Add(v,"稿件缺失",true);continue;}
            var cur=matches[0];
            if(matches.Length!=1||cur.Aid!=v.Aid||cur.Bvid!=v.Bvid||Key(cur)!=Key(v)||cur.Collection!=v.Collection){
                Add(v,"身份冲突",true);
                foreach(var m in matches)Add(m,"身份冲突",true);
                continue;
            }
            if(cur.Current!=v.Current)Add(cur,cur.Current==null?"移出合集":v.Current==null?"加入合集":"顺序变化");
            if(cur.State!=v.State)Add(cur,"状态变化");
        }
        foreach(var v in rows)if(!seen.Contains(v.Aid))Add(v,"新增稿件");
        return (diff.OrderByDescending(x=>x.Manual).ThenBy(x=>x.SiteId).ThenBy(x=>x.Episode).ToArray(),
            $"与上轮对照：{diff.Count} 条变化，{diff.Count(x=>x.Manual)} 条需人工核实。缺失不代表删除。");
    }
}