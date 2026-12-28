using Xuji.Core;

internal static class MemberProbeChecks {
    internal static void Run(Store db,Action<CreatorDirectory> report,Action<bool,string> check){
        const long uid=99;
        const string generic="退回仅自见 · 稿件中发现问题。";
        var session=new object();
        var oldCalendar=db.BangumiEntries();
        void Set(string id,int subject,string name,long collection){
            db.UpsertLibraryShow(id,name,name,[],collection.ToString());
            db.BindBangumi(id,subject);
            foreach(string cap in new[]{"tracking","download","upload"})db.SetPermission(id,cap,true);
        }
        const string shortName="魔法★探险家",longName="转生为成人游戏魔法探险家",other="测试少女的恋爱药。";
        db.SaveBangumiCalendar([..oldCalendar,new(802,shortName,shortName,6,2026),new(803,other,other,1,2026)]);
        Set("novel",802,shortName,82);Set("potion",803,other,83);
        DirectoryVideo V(int aid,string title,int state=0,string reason="开放浏览")=>new(aid,$"BV{aid:D10}",title,state,reason);
        var group=new DirectorySeason(82,$"全13集【{longName}】【简中字幕】周六更新",0,5,[81,82,83,84,90],true);
        var extra=new DirectorySeason(83,$"全12集【{other}】【简中字幕】周一更新",0,3,[91,92,97],true);
        var returned=V(83,$"{longName} 第3话",-2,generic);
        var limited=V(90,$"第10话『{longName}』【简中字幕】",0,"稿件流量受影响 · 稿件中发现问题。");
        var locked=V(97,$"第7话『{other[..^1]}』【中文字幕】",-4,"已锁定 · 稿件中发现问题。");
        var data=new CreatorDirectory(DateTimeOffset.UtcNow,
            [V(81,shortName+" 第一集"),V(82,longName+" 第2话"),returned,V(84,longName+" 第4话"),limited,
            V(91,$"第1话『{other[..^1]}』【中文字幕】"),V(92,$"第2话『{other[..^1]}』【中文字幕】"),locked],[group,extra],1);
        NativeRepairItem[] Build(CreatorDirectory d)=>NativeRepairPlan.Build(db,uid,d);
        check(Build(data).All(r=>!r.CanInspect),"同名历史成员仍需旧目录公开证据");
        report(data with{Captured=data.Captured.AddDays(-1),Videos=data.Videos.Select(v=>v with{State=0,Reason="开放浏览"}).ToArray()});
        var plans=Build(data);
        check(plans.Length==3&&plans.All(x=>x is {CanInspect:true,MemberProbe:true,Ready:false}),"同合集旧名、末尾句号和通用退回只进入定点检查");
        check(!NativeAlias.For(db,"82").Contains(longName),"历史旧名不写入全局别名");
        var duplicate=data with{Videos=[..data.Videos,V(109,$"第10话【{shortName}】")]};
        check(!Build(duplicate).Single(x=>x.Original.Aid==90).CanInspect,"同集新旧名并存不能按旧稿修订");
        var wrongSeason=data with{Seasons=[group with{Title=$"【{longName} 第二季】"},extra]};
        check(!Build(wrongSeason).Single(x=>x.Original.Aid==83).CanInspect,"异季名不能借历史旧名确认");
        var orphan=data with{Seasons=[group with{Count=4,Members=[81,82,84,90]},extra]};
        check(!Build(orphan).Single(x=>x.Original.Aid==83).CanInspect,"旧名退回稿脱离合集后不单独认领");
        var singleWitness=data with{Videos=data.Videos.Select(v=>v.Aid==92?v with{State=-30}:v).ToArray()};
        check(!Build(singleWitness).Single(x=>x.Original.Aid==97).CanInspect,"缺失句号的旧名至少要有两集独立公开证据");
        db.IndexPublished(session,uid,data);db.IndexRepairPlan(session,uid,data,plans);
        try{
            check(db.HistoricalInspectionTargets(uid,data).Length==3&&db.HistoricalRepairTargets(uid,data).Length==0,
                "核验清单与可执行修订清单分离");
            var rejected=plans.Single(x=>x.Original==returned);
            var restricted=plans.Single(x=>x.Original==limited);
            check(db.DisplayRepair(restricted) is {Ready:false,Blocked.Length:>0}&&restricted.Blocked=="",
                "显示待核原因，原始核对索引保持不变");
            var detail=new NativeCreator.EditInspection("EligibleForAttempt","edit_allowed",-2,true,true,true,true,true,
                true,true,true,true,true,true,11);
            check(db.SaveHistoricalInspection(rejected,data,detail)&&db.HistoricalRepairTargets(uid,data).Length==0,
                "单凭可编辑标志不能放行缺少原创分区详情的旧稿");
            detail=detail with{ConfirmedEditCategory=27};
            check(db.SaveHistoricalInspection(rejected,data,detail)&&db.HistoricalRepairTargets(uid,data) is
                [{Episode:3,Traffic:null,Ready:true} edited]&&edited.InspectionKeys().Review.Action==NativeReview.Repair,
                "旧名通用退回经本人单稿核验只可走原稿短版");
            detail=detail with{State=0};
            check(db.SaveHistoricalInspection(restricted,data,detail)&&db.HistoricalRepairTargets(uid,data).Length==1,
                "限流稿未确认原始时长不出片");
            detail=detail with{ConfirmedTrafficSeconds=1240};
            check(db.SaveHistoricalInspection(restricted,data,detail)&&db.HistoricalRepairTargets(uid,data)
                .Single(x=>x.Episode==10) is {Traffic.BeforeCid:11,Traffic.OriginalSeconds:1240} promoted&&
                promoted.InspectionKeys().Review.Restricted,"流量原稿单独保留原 CID 和公开时长");
            check(db.DisplayRepair(restricted) is {Ready:true,Reason:var why}&&why.Contains("第一档加长")&&!restricted.Ready,
                "定点核验通过后在备片页显示准确档位，未修改原始索引");
            check(db.SaveHistoricalInspection(restricted,data,detail with{Decision="NeedsAttention",ReasonCode="rights_complaint"})&&
                db.HistoricalRepairTargets(uid,data).Length==1&&db.HistoricalEvidence(restricted)?.Prohibited==true,
                "新的权利投诉立即撤回修订资格");
            check(db.DisplayRepair(restricted) is {Ready:false,Blocked:var hold}&&hold.Contains("权利投诉"),
                "显示具体版权限制而不再笼统提示待核");
        }finally{Store.ClearPublished(session);}
    }
}
