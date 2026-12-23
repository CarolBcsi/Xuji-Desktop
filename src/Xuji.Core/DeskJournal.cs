namespace Xuji.Core;

public sealed record DeskJournalRow(string Stage,string State,string Detail);

public sealed partial class Store {
    // A single local snapshot. ReadHome also rolls back schema creation by legacy readers.
    // No file validation or dispatch here: a historical entry is not authority to retry.
    public DeskJournalRow[] DeskJournal(string show,int season,int episode){
        ArgumentException.ThrowIfNullOrWhiteSpace(show);
        if(season is <1 or >9999)throw new ArgumentOutOfRangeException(nameof(season));
        if(episode<1)throw new ArgumentOutOfRangeException(nameof(episode));
        var rows=new List<DeskJournalRow>();
        bool Same(string id,int s,int e)=>id==show&&s==season&&e==episode;
        bool Match(SubmissionRow x)=>Same(x.Show,x.Season,x.Episode);
        void Add(string stage,string state,string detail)=>rows.Add(new(stage,state,detail));
        static string Stamp(DateTimeOffset t)=>t.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        static string RouteLabel(SourceRoute route){
            // Never echo imported labels, paths, source links or arbitrary profile names.
            string name=route.Source switch{
                "FSDM"=>"原站 FSDM","AniCh"=>"AniCh 备选",
                _=>AnimeFlowProfiles.KnownNames.FirstOrDefault(n=>FlowId(n)==route.Source)??"自定义来源"
            };
            return route.Original>0?$"{name} · 源第 {route.Original} 集":name;
        }
        static string State(string state)=>state switch{
            "queued"=>"已排队","copying"=>"接收中","ready"=>"已接收","retry"=>"等待重试",
            "running"=>"渲染中","completed"=>"已完成","cancelled"=>"已取消",
            "intent"=>"已记意图","unknown"=>"结果未知","accepted"=>"已受理","throttled"=>"额度限制",
            "rejected"=>"已拒绝","retry_ready"=>"已允许重试",
            "等待" or "退避" or "复检" or "已交接" or "已失效" or "已关闭" or "已取消" or "已撤销" or
            "传输中" or "已传完" or "校验失败" or "已中断" or "传输异常" or "回读一致" or "成片证据不符" or "已确认" or "需人工核实" or
            "待补源" or "待回查" or "需重新预览" or "已归档" or "待复核"=>state,
            _=>"待核实"
        };
        ReadHome(()=>{
            if(ReadWatch(show,season,episode) is {} watch)
                Add("日历下载","已下载",$"{RouteLabel(watch.Route)} · Bangumi #{watch.Subject} · {watch.Size} 字节 · {Stamp(watch.Gap.FirstSeen)}");
            var rule=Subscription(show,season);
            if(rule.Mode!="全季")
                Add("分集订阅",rule.Includes(episode)?"已订阅":"仅观察",rule.Label+" · 限新收件，不代表已获授权");
            if(Shows().Any(x=>x.Id==show)&&!IsShowRemoved(show)&&MigrationTable("source_page")){
                int rank=0;
                foreach(var route in SourceOptions(show,season).Where(x=>x.Episode==episode))
                    Add("当前来源",++rank==1?"首选":"候补",$"{rank}. {RouteLabel(route)} · {route.Kind}");
            }
            if(MigrationTable("discovery_gap"))
                foreach(var g in ReadGaps().Where(x=>Same(x.Id,x.Season,x.Episode)))
                    Add("缺集记录",g.Kind is "新增" or "缺口"?g.Kind:"待核实",$"首次发现 {Stamp(g.FirstSeen)} · 非执行许可");
            foreach(var item in Inbox().Where(x=>Same(x.Gap.Id,x.Gap.Season,x.Gap.Episode))){
                var route=ReadRoute(item.Id,false);
                var label=route==null?"独立收件":Same(route.Show,route.Season,route.Episode)?RouteLabel(route):"来源待核实";
                Add("收件",State(item.Status),$"#{item.Id} · {label} · {item.Action}"+
                    (item.IntakeId>0?$" → 接收 #{item.IntakeId}":item.Due>0?$" · 下次检查 {item.Next}":""));
            }
            foreach(var m in MirrorJobs().Where(x=>Same(x.Offer.Gap.Id,x.Offer.Gap.Season,x.Offer.Gap.Episode))){
                var r=m.Offer.Route;
                string origin=Same(r.Show,r.Season,r.Episode)?RouteLabel(r):"来源待核实";
                Add("镜像",State(m.State),$"#{m.Id} · {origin} · {m.Received}/{m.Offer.Bytes} 字节 · 失败 {m.Failures} 次"+
                    (m.IntakeId>0?$" → 接收 #{m.IntakeId}":m.Retry is {} retry?$" · 重试 {Stamp(retry)}":""));
            }
            var renderIds=new SortedSet<long>();
            foreach(var j in Intakes().Where(x=>Same(x.Show,x.Season,x.Episode))){
                if(ReadRoute(j.Id,true) is {} r)
                    Add("来源交接",Same(r.Show,r.Season,r.Episode)?"已留凭据":"待核实",
                        Same(r.Show,r.Season,r.Episode)?$"{RouteLabel(r)} → 接收 #{j.Id}":"来源与接收身份不一致");
                Add("接收",State(j.State),$"#{j.Id} · {j.Size} 字节 · 续传 {j.Resumed} 字节 · 失败 {j.Failures} 次"+
                    (j.State=="retry"?$" · 重试 {Stamp(j.Due)}":"")+(j.RenderId>0?$" → 渲染 #{j.RenderId}":""));
                if(j.RenderId>0)renderIds.Add(j.RenderId);
            }
            var receipts=Submissions().Where(Match).ToArray();
            var pending=PendingReceipts().Where(x=>Same(x.Show,x.Season,x.Episode)).ToDictionary(x=>x.Attempt);
            // Deliveries() checks live intake paths when deciding eligibility. Read only the stored result instead.
            using var query=Cmd("SELECT render_id,digest,result FROM sample_delivery WHERE show_id=$0 AND season=$1 AND episode=$2",
                show,season,episode);
            Delivery? delivery=null;
            using(var reader=query.ExecuteReader())if(reader.Read()){
                var renderId=reader.GetInt64(0);
                renderIds.Add(renderId);
                var hash=reader.GetString(1);
                var receipt=receipts.SingleOrDefault(x=>x.Account==SampleAccount&&x.Version==hash);
                var result=reader.GetString(2);
                string state=result switch{
                    "回读一致" when receipt?.State!="accepted"=>"待核实",
                    "" when receipt==null=>"已绑定",
                    "" when receipt.State=="accepted"=>"待回读",
                    ""=>State(receipt.State),
                    _=>State(result)
                };
                delivery=new(renderId,show,season,episode,hash,state,receipt?.Attempt??"",receipt?.Aid??0);
            }
            if(renderIds.Count>0){
                var jobs=RenderJobs().Where(x=>x.Show==show).ToDictionary(x=>x.Id);
                foreach(long id in renderIds){
                    if(!jobs.TryGetValue(id,out var j)){Add("渲染","待核实",$"#{id} · 缺少匹配的渲染记录");continue;}
                    Add("渲染",State(j.State),$"#{id} · 运行代次 {j.Generation}"+
                        (j.State=="completed"?" · 预览前仍须复验文件":""));
                }
            }
            if(delivery!=null){
                foreach(var t in Transfers().Where(x=>x.RenderId==delivery.RenderId))
                    Add("模拟传输",State(t.State),$"渲染 #{t.RenderId} · {t.Bytes}/{t.Total} 字节 · {t.Percent:0.##}%");
                Add("模拟投递",delivery.State,$"渲染 #{delivery.RenderId} · 本机记录，不代表线上公开");
            }
            var lookups=new Dictionary<string,int>();
            using(var count=Cmd("""
                SELECT s.attempt,count(*) FROM offline_submissions s JOIN events e ON e.detail=s.attempt
                WHERE s.show_id=$0 AND s.season=$1 AND s.episode=$2 AND e.kind='SUBMISSION_LOOKUP'
                GROUP BY s.attempt
                """,show,season,episode))
            using(var r=count.ExecuteReader())
                while(r.Read())lookups.Add(r.GetString(0),r.GetInt32(1));
            int number=0;
            foreach(var s in receipts){
                string key=$"尝试 {++number}"+(delivery?.Attempt==s.Attempt?$" · 渲染 #{delivery.RenderId}":"");
                Add("模拟回执",State(s.State),key+(s.State=="accepted"?$" · 受理号 {s.Aid} · 仍须核对审核状态":""));
                if(lookups.TryGetValue(s.Attempt,out int reads))
                    Add("模拟回查历史","已发起",$"{key} · 只读查证 {reads} 次，发起查询不代表已受理");
                if(pending.TryGetValue(s.Attempt,out var p))
                    Add("模拟回查",p.Kind,$"{key} · {p.Detail} · 失败 {p.Failures} 次 · {p.Next}");
            }
            foreach(var h in ReviewHistory().Where(x=>Match(x.Evidence.Receipt))){
                var verdict=h.Evidence.State switch{0=>"公开记录",-4=>"锁定",-2 or -50=>"未通过",_=>"在审或未知"};
                Add("模拟审核",h.Archived?"已归档":verdict,$"记录 #{h.Id} · 受理号 {h.Evidence.Receipt.Aid} · {verdict}"+
                    (h.Evidence.Terminal?" · 终局":""));
            }
            foreach(var v in RevisionRows().Where(x=>Match(x.Target.Old)))
                Add("模拟修订",State(v.State),$"#{v.Id} · 原受理号 {v.Target.Old.Aid}");
            if(IsReviewBlocked(show,season,episode))Add("审核限制","已剔除","请在审核中心核实，不自动重投。");
        });
        return rows.ToArray();
    }
}
