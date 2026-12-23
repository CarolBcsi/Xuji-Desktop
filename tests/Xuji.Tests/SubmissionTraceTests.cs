using Xuji.Core;
static class SubmissionTraceTests {
    sealed class Clock:TimeProvider {
        public DateTimeOffset Now=DateTimeOffset.UtcNow.AddMinutes(1);
        public override DateTimeOffset GetUtcNow()=>Now;
    }
    sealed class Remote(Clock clock):ISubmissionAdapter {
        public Action? OnSubmit;
        public int Sent,Reads;
        public OfflineReceipt[] Matches=[];
        public Task<OfflineReceipt> Submit(string account,string attempt,CancellationToken cancellation){
            Sent++;
            var receipt=new OfflineReceipt(account,attempt,0,200+Sent,"BV"+(200+Sent).ToString("D10"),clock.Now);
            Matches=[receipt];
            OnSubmit?.Invoke();
            return Task.FromResult(receipt);
        }
        public Task<OfflineReceipt[]> Find(string account,string attempt,CancellationToken cancellation){
            Reads++;
            return Task.FromResult(Matches);
        }
    }
    internal static async Task Run(string temp,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"06-35.03 本机提交轨迹 "+label);
        var file=Path.Combine(temp,Guid.NewGuid().ToString("N")+".db");
        using var db=new Store(file);
        using var other=new Store(file);
        var show=db.EnsureMediaFixture();
        db.SetPermission(show,"upload",true);db.StartDrill();
        var clock=new Clock();var backend=new Remote(clock);
        var coordinator=new SubmissionCoordinator(db,backend,clock);
        Task<SubmissionRow> Run(int ep)=>coordinator.Execute("abc",show,1,ep,"v",db.Control().Generation);
        var one=await Run(1);
        var exact=other.SubmissionTrace(one);
        Test(one.State=="accepted"&&exact.Steps.Select(s=>s.Stage).SequenceEqual(["已记意图","准备提交","收到响应","模拟受理"]),"跨连接先落意图、提交检查、响应、受理分开");
        Test(await Run(1)==one&&db.SubmissionTrace(one).Steps.SequenceEqual(exact.Steps)&&backend.Sent==1,"重复已受理不追加伪证据");
        bool crossed=false;
        try{db.SubmissionTrace(one with{Episode=3});}catch(InvalidOperationException){crossed=true;}
        Test(crossed,"轨迹拒绝切换集号");
        LeaseToken? reclaimed=null;
        backend.OnSubmit=()=>{
            clock.Now=clock.Now.AddMinutes(6);
            reclaimed=other.TryAcquireLease("offline-upload:abc","takeover",clock.Now,TimeSpan.FromMinutes(2));
        };
        var late=await Run(2);
        Test(late.State=="unknown"&&reclaimed!=null&&db.SubmissionTrace(late).Steps.All(x=>x.Stage!="收到响应"),
            "租约被接管，迟到结果不能落受理或覆盖新租约");
        Test(other.ReleaseLease(reclaimed!),"旧持有者退场未误释放新租约");
        var receipt=backend.Matches.Single();
        backend.Matches=[receipt,receipt];
        Test((await Run(2)).State=="unknown"&&db.SubmissionTrace(late).Steps.Last().Stage=="多条命中","重复命中保持未知");
        backend.Matches=[];
        Test((await Run(2)).State=="unknown"&&db.SubmissionTrace(late).Steps.Last().Stage=="未命中","查询无结果不得视为拒绝");
        backend.Matches=[receipt];
        Test((await Run(2)).State=="accepted"&&backend.Reads==3&&backend.Sent==2&&other.SubmissionTrace(late).Steps.Count(x=>x.Stage=="准备提交")==1,"唯一命中原位补账不重复发送");
        backend.OnSubmit=()=>{throw new TimeoutException();};
        var lost=await Run(3);
        Test(lost.State=="unknown"&&db.SubmissionTrace(lost).Steps.Last().Stage=="结果未知","发送超时不虚构回执");
        db.Stop();
        Test(other.SubmissionTrace(lost).Next.Contains("只能回查")&&db.Control().Intent=="stopped","停机查看不启动查证");
    }
}