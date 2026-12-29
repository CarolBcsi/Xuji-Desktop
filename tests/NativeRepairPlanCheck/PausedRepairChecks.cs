using Xuji.Core;

static class PausedRepairChecks {
    internal static void Run(string root,string name,long uid,CreatorDirectory current,NativeRepairItem original,
        NativeCreator.EditInspection detail,Action<bool,string> check){
        using var db=new Store(Path.Combine(root,"paused-repairs.db"));
        db.UpsertLibraryShow("test",name,name,[],"71");
        db.SaveBangumiCalendar([new(101,name,name,3,2026)]);
        db.BindBangumi("test",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("test",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        NativeAutoSlot Grant(long owner,bool full=true)=>NativeAutoSlot.Arm(db,owner,null,true,DateTimeOffset.UtcNow,full);
        var active=Grant(uid);
        var solo=Grant(uid,false);
        var other=Grant(uid+1);
        db.SetScopePaused("upload","",true);
        NativeRepairItem Plan(NativeAutoSlot? grant)=>NativeRepairPlan.BuildForWorkflow(db,uid,current,grant)
            .Single(x=>x.Original.Aid==original.Original.Aid);
        var item=Plan(active);
        check(item==original&&item.Ready&&!Plan(solo).Ready&&!Plan(other).Ready&&!Plan(null).Ready,
            "仅暂停投稿时当前账号完整流程可核对历史公开证据，单次授权及其他账号不能借用");
        object session=new();
        db.IndexPublished(session,uid,current);
        db.IndexRepairPlan(session,uid,current,[item]);
        try{
            check(db.HistoricalForPreparation(uid,current,active,inspect:true).SequenceEqual([item])&&
                db.HistoricalForPreparation(uid,current,active,inspect:false).SequenceEqual([item])&&
                db.HistoricalForPreparation(uid,current with{},active,inspect:true).Length==0&&
                db.HistoricalRepairTargets(uid,current).Length==0&&db.HistoricalInspectionTargets(uid,current).Length==0,
                "暂停期间只允许同一账号同一目录的补档备片和定点回查，人工或投稿接口仍阻断");
            check(!db.SaveHistoricalInspection(item,current,detail)&&
                !db.SaveWorkflowInspection(item,current,detail,other,default)&&
                !db.SaveWorkflowInspection(item,current,detail,solo,default)&&
                !db.SaveWorkflowInspection(item,current,detail with{OwnerConfirmed=false},active,default)&&
                db.HistoricalEvidence(item)==null,"权限未核实、跨账号及非连续授权不能写入历史结论");
            db.SetScopePaused("preparation","",true);
            check(!Plan(active).Ready&&!db.SaveWorkflowInspection(item,current,detail,active,default),
                "暂停准备后当前检查结果不能保存");
            db.SetScopePaused("preparation","",false);
            check(db.SaveWorkflowInspection(item,current,detail,active,default)&&
                db.HistoricalEvidence(item) is {Prohibited:true}&&db.ManualUploadPaused()&&
                !active.SameScope(db,uid,DateTimeOffset.UtcNow)&&db.NativePosts(uid).Length==0,
                "仅登记原稿权利限制，不恢复新投稿、不新增稿件回执");
            db.Stop();
            check(!Plan(active).Ready&&!db.SaveWorkflowInspection(item,current,detail,active,default),
                "停止全部后旧授权不再回查或保存结论");
        }finally{Store.ClearPublished(session);}
    }
}
