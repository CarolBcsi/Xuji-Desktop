using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class HandoffTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"08-47.04 "+name);
        var path=Path.Combine(temp,"handoff-"+Guid.NewGuid()+".db");
        using var s=new Store(path);
        void Sql(string text){
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path}.ToString());db.Open();
            using var q=db.CreateCommand();q.CommandText=text;q.ExecuteNonQuery();
        }
        bool Denied(ContinuityPage page){
            try{s.ConfirmContinuityPage(page);return false;}catch(InvalidOperationException){return true;}
        }
        Test(s.HandoffHistory().Count==0&&Denied(s.ContinuityHandoff()),"空库不创建虚假交接");
        s.StartDrill();
        var gen=s.Control().Generation;
        var now=new DateTimeOffset(2026,12,15,23,59,40,TimeSpan.FromHours(8));
        ContinuityReport At(int offset){
            var t=now.AddSeconds(offset);s.SampleContinuity(t,gen);return s.Continuity(t);
        }
        Test(At(0).LastBusiness.StartsWith("暂无"),"仅启动不能冒充业务成功");
        var first=s.ContinuityHandoff();
        Test(first.Events.Count==1&&first.Samples.Count==1,"首日事件与样本同页");
        Sql("""
          INSERT INTO events(at,kind,detail) VALUES('2026-12-16T00:00:01+08:00','INTAKE_READY','fixture');
          INSERT INTO events(at,kind,detail) VALUES('2026-12-16T00:00:02+08:00','CATALOG_HOLD','fixture');
          CREATE TABLE local_inbox(state TEXT);
          INSERT INTO local_inbox VALUES('待核实');
          """);
        var bad=At(45);
        Test(bad.Latest?.Fault=="CATALOG_HOLD"&&bad.Unresolved.Contains("到件待核")&&bad.FirstError!=null,"跨日识别目录失败与到件待核");
        Test(bad.LastBusiness.Contains("INTAKE_READY"),"首错前最后业务成功可追溯");
        s.ConfirmContinuityPage(first);
        Test(Denied(first),"确认只推进已查看的范围，拒绝重复确认");
        using var other=new Store(path);
        var next=other.ContinuityHandoff(1);
        Test(next.After==first.Through&&next.SampleAfter==1&&next.More&&next.Samples.Count==0,"连接重开保留双游标，不跳读未展示事件");
        other.ConfirmContinuityPage(next);
        var fault=other.ContinuityHandoff();
        Test(fault.Samples.Count==1&&fault.Events.Single().Kind=="CATALOG_HOLD","下一页补齐跨日事件与样本");
        Test(Denied(fault with{Samples=[fault.Samples.Single() with{Fault=""}]}),"拒绝隐藏已展示故障");
        other.ConfirmContinuityPage(fault);
        Sql("UPDATE local_inbox SET state='已取消'");
        var good=At(90);
        Test(good.Recovered==now.AddSeconds(90).ToUnixTimeMilliseconds()&&good.CleanMilliseconds==0,"未决解除后重新计时");
        var sampleOnly=s.ContinuityHandoff();
        Test(sampleOnly.Events.Count==0&&sampleOnly.Samples.Count==1,"无新增业务事件也可交接样本");
        s.ConfirmContinuityPage(sampleOnly);
        Test(Denied(sampleOnly)&&other.HandoffHistory().Count==4,"独立采样交接页并发确认不覆盖");
        var last=other.HandoffHistory(size:1).Single();
        Test(last.Summary.Contains("恢复")&&last.Summary.Contains("下一步")&&last.Digest.Length==64,"交接摘要及原始页指纹持久化");
        Test(other.HandoffHistory(last.Id,2).All(x=>x.Id<last.Id),"历史向前翻页不重叠");
        Test(At(135).CleanMilliseconds==45000,"正常采样延续新窗口");
        var pending=s.ContinuityHandoff();
        Sql("DELETE FROM continuity_sample WHERE id=2");
        Test(Denied(pending)&&other.ContinuityHandoff().Gap,"样本被截断后旧页不可确认，明确提示缺失");
        Test(At(180).CleanMilliseconds==0,"历史改写不拼接时长");
        var reread=s.ContinuityHandoff();
        Test(reread.After==0&&reread.SampleAfter==0,"证据改写后从头复核");
        s.ConfirmContinuityPage(reread);
        Test(s.ContinuityHandoff().Samples.Count==0,"重核后不会反复回卷");
        ContinuitySample Sample(int n,string code,string fault="")=>new(n,n*45000L,1,"host",code,1,1,fault,"",0);
        var report=ContinuityRules.Inspect([Sample(1,"old","failed"),Sample(2,"new")],90000,true,1,1);
        Test(report.Recovered==null&&report.LastCodeChange==90000&&report.CleanMilliseconds==0,"代码切换不能冒充故障恢复");
        var clean=Path.Combine(temp,"collector-"+Guid.NewGuid()+".db");
        using var collect=new Store(clean);collect.StartDrill();
        using var stop=new CancellationTokenSource();
        var sampler=Task.Run(()=>ContinuitySampler.Run(clean,stop.Token));
        try{
            Test(SpinWait.SpinUntil(()=>collect.Continuity(DateTimeOffset.UtcNow).Count==1,5000),"独立采样不依赖审核或渲染循环");
            collect.Stop();
        }finally{stop.Cancel();sampler.GetAwaiter().GetResult();}
        Test(collect.Continuity(DateTimeOffset.UtcNow) is {Count:1,CleanMilliseconds:0,ProductionAccepted:false},"取消退出不追加成功或冒充实盘");
    }
}
