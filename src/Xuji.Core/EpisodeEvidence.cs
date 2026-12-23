using System.Text.Json;

namespace Xuji.Core;

public sealed record EpisodeEvidence(SiteDetail Detail,string Status,DateTimeOffset? LastGood,bool Bound,
    int[] Requested,int[] Occupied);

public sealed partial class Store {
    // Projection only. DiscoveryQueue opens BEGIN IMMEDIATE; instead use its same
    // predicates inside one read savepoint, including when called from ReadHome.
    public EpisodeEvidence ReadEpisodeEvidence(string site,string id,int season,DateTimeOffset now){
        if(!StableId(site)||!StableId(id)||season is <1 or >9999||now==default)
            throw new InvalidOperationException("缺少明确的站点、番剧或季度身份。");
        Exec("SAVEPOINT episode_evidence_read");
        try{
            InitDiscovery();
            SiteDetail trusted;
            DateTimeOffset at;
            using(var query=Cmd("""
                SELECT observed,trusted,good_at FROM discovery WHERE site=$0 AND id=$1 AND season=$2
                """,site,id,season))
            using(var data=query.ExecuteReader()){
                if(!data.Read()||data.IsDBNull(1)||data.IsDBNull(2))
                    throw new InvalidOperationException("该站点和番季尚无可信详情，请先补齐详情快照。");
                var observed=JsonSerializer.Deserialize<SiteDetail>(data.GetString(0));
                var history=JsonSerializer.Deserialize<SiteDetail>(data.GetString(1));
                if(observed==null||observed.Id!=id||observed.Season!=season||
                    history==null||history.Id!=id||history.Season!=season||history.Status!="ok"||!ValidEpisodes(history))
                    throw new InvalidOperationException("详情与所选番季身份或集号不符。");
                trusted=history;
                at=DateTimeOffset.FromUnixTimeMilliseconds(data.GetInt64(2));
            }
            var row=Discoveries(now).SingleOrDefault(x=>x.Site==site&&x.Id==id&&x.Season==season);
            if(row==null||row.LastGood!=at)throw new InvalidOperationException("未能核实此番季的采集记录。");

            var all=Intakes();
            var scoped=all.Where(x=>x.Site==site&&x.Show==id&&x.Season==season).ToArray();
            var occupied=scoped.Select(x=>x.Episode).ToHashSet();
            occupied.UnionWith(Inbox().Where(x=>x.Status is "等待" or "复检"&&
                x.Gap.Site==site&&x.Gap.Id==id&&x.Gap.Season==season).Select(x=>x.Gap.Episode));
            occupied.UnionWith(MirrorJobs().Where(x=>x.State is "等待" or "退避" or "传输中"&&
                x.Offer.Gap.Id==id&&x.Offer.Gap.Season==season).Select(x=>x.Offer.Gap.Episode));
            var local=trusted.Local.ToHashSet();
            var rendered=trusted.Rendered.ToHashSet();
            var links=all.Where(x=>x.RenderId>0).ToLookup(x=>x.RenderId);
            var completed=RenderJobs().Where(x=>x.Show==id&&x.State=="completed").ToDictionary(x=>x.Id);
            foreach(var intake in scoped.Where(x=>x.State=="ready")){
                local.Add(intake.Episode);
                if(links[intake.RenderId].Count()==1&&completed.TryGetValue(intake.RenderId,out var job)&&
                    job.Source==intake.Local&&job.Output==intake.Output&&job.Tail==intake.Tail&&
                    job.SourceHash==intake.Digest&&job.TailHash==intake.TailHash)
                    rendered.Add(intake.Episode);
            }
            // sample_delivery has no site field. Only the uniquely confirmed
            // catalog binding may claim it, and intake provenance takes priority.
            if(row.Bound){
                InitDeliveries();
                using var query=Cmd("SELECT render_id,episode FROM sample_delivery WHERE show_id=$0 AND season=$1",id,season);
                using var data=query.ExecuteReader();
                while(data.Read()){
                    long render=data.GetInt64(0);int episode=data.GetInt32(1);
                    var origins=links[render];
                    if(origins.Any(x=>x.Site!=site||x.Show!=id||x.Season!=season||x.Episode!=episode))
                        throw new InvalidOperationException("成片绑定与接收来源冲突，需人工复核。");
                    occupied.Add(episode);
                    if(completed.ContainsKey(render)&&!origins.Any())rendered.Add(episode);
                }
            }
            if(occupied.Any(e=>e is <1 or >99999))throw new InvalidOperationException("任务记录含无效集号。");
            var detail=trusted with{Local=local.Order().ToArray(),Rendered=rendered.Order().ToArray()};
            int[] requested=[];
            if(row.Status=="可信"&&row.Eligible>0&&row.Bound&&Control().Intent=="simulation"&&Dispatch().Receive){
                var available=trusted.Episodes.Except(local).Except(rendered).Except(trusted.Published)
                    .Except(trusted.Review).Except(occupied).ToHashSet();
                var blocked=IneligibleEpisodes();
                var rule=ReceptionRule(id,season);
                requested=ReadGaps().Where(x=>x.Site==site&&x.Id==id&&x.Season==season&&
                    rule.Includes(x.Episode)&&available.Contains(x.Episode)&&!blocked.Contains((id,season,x.Episode)))
                    .Select(x=>x.Episode).Distinct().Order().ToArray();
            }
            return new(detail,row.Status,row.LastGood,row.Bound,requested,occupied.Order().ToArray());
        }catch(JsonException){throw new InvalidOperationException("详情快照损坏，无法显示集号。");}
        finally{Exec("ROLLBACK TO episode_evidence_read; RELEASE episode_evidence_read");}
    }
}
