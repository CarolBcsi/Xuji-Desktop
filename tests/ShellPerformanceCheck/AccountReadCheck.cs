using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    sealed class AccountReadOffline : HttpMessageHandler {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Requests++;
            throw new InvalidOperationException("只允许读取隔离库");
        }
    }
    static void AccountReadCheck(Store store,SqliteConnection writer){
        const BindingFlags scope=BindingFlags.Instance|BindingFlags.NonPublic;
        var before=store.Control();
        using var remote=new AccountReadOffline();
        using var account=new NativeCreator(remote,remote);
        var workspace=new CreatorWorkspace();
        typeof(CreatorWorkspace).GetField("client",scope)!.SetValue(workspace,account);
        void Login(long uid)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!
            .SetValue(account,new NativeIdentity(uid,"本机测试"));
        Login(992);
        var group=new DirectorySeason(39,"测试合集",0,1,[101],true);
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[new(101,"BV0000000101","测试稿",0,"")],[group],1);
        typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(account,directory);
        var member=new CreatorControlRequest("list_creator_collection_members",
            JsonSerializer.SerializeToElement(new{collection_id=39,offset=0,limit=20}));
        var receipt=new CreatorControlRequest("list_creator_receipts",JsonSerializer.SerializeToElement(new{offset=0,limit=20}));
        CreatorReply Members()=>workspace.HandleMcpCollectionMembersControl(member)!;
        JsonElement Details(CreatorReply reply){
            if(!reply.Ok)throw new InvalidOperationException(reply.Message);
            return JsonSerializer.SerializeToElement(reply.Snapshot);
        }
        int Episode()=>Details(Members()).GetProperty("items")[0].GetProperty("episode").GetInt32();
        object? Reader()=>typeof(CreatorWorkspace).GetField("accountReader",scope)!.GetValue(workspace);
        var timer=typeof(CreatorWorkspace).GetField("releaseAccountReader",scope)!;
        try{
            _=store.NativePosts(992);
            _=store.NativeReviews(992);
            Sql(writer,"INSERT INTO native_posts VALUES(992,39,1,'测试稿','synthetic',101,'BV0000000101','已受理','2026-12-01T00:00:00Z')");
            Check(Episode()==1,"监控首次按本机回执识别集号");
            var batch=Measure("account-members-12",()=>{
                for(int i=0;i<12;i++)if(!Members().Ok)throw new InvalidOperationException("连续读取失败");
            });
            Check(batch.Read<2*1024*1024,"12 次连续查询不再反复扫描 14 MiB 库");
            var clock=(DispatcherTimer)timer.GetValue(workspace)!;
            Check(clock.IsEnabled&&clock.Interval==TimeSpan.FromSeconds(5),"连续查询结束后设置 5 秒闲置释放");
            for(int round=0;round<3;round++){
                var active=Reader();
                for(int i=0;i<200;++i)
                    if(!Members().Ok)throw new InvalidOperationException("连续分页不能丢失当前读取");
                Check(ReferenceEquals(Reader(),active)&&clock.IsEnabled,"连续 200 页后仍只使用同一读取连接");
                // Use the real dispatcher's timer with a shorter test interval.
                var frame=new DispatcherFrame();
                var deadline=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
                void Finish(object? sender,EventArgs args)=>frame.Continue=false;
                clock.Tick+=Finish;
                deadline.Tick+=Finish;
                try{
                    deadline.Start();
                    clock.Interval=TimeSpan.FromMilliseconds(5);
                    Dispatcher.PushFrame(frame);
                }finally{
                    deadline.Stop();deadline.Tick-=Finish;clock.Tick-=Finish;
                    clock.Interval=TimeSpan.FromSeconds(5);
                }
                Check(!clock.IsEnabled&&Reader()==null,"闲置到期主动释放连接，无需下一次请求");
                Check(Episode()==1&&!ReferenceEquals(Reader(),active),"下一轮重新打开并完整核验");
            }
            var original=Reader();
            Check(original!=null,"只读连接在连续查看时短时复用");
            Sql(writer,"UPDATE native_posts SET ep=2 WHERE uid=992");
            Check(Episode()==2,"另一连接更新回执后下一次查询立即反映");
            Sql(writer,"BEGIN IMMEDIATE;UPDATE native_posts SET ep=3 WHERE uid=992");
            try{Check(Episode()==2,"后台写入未提交时不会读到半份结果");}
            finally{Sql(writer,"ROLLBACK");}
            Sql(writer,"UPDATE native_posts SET updated='invalid' WHERE uid=992");
            Check(workspace.HandleMcpAccountControl(receipt)!.State=="unavailable"&&Reader()==null,
                "异常回执使本页失效并关闭读取连接");
            Sql(writer,"UPDATE native_posts SET updated='2026-12-01T00:00:00Z' WHERE uid=992");
            Check(Episode()==2&&!ReferenceEquals(original,Reader()),"错误修复后重建连接，不沿用损坏数据");
            var hold=RuntimePaths.Database+".write-hold";
            File.WriteAllText(hold,"fixture");
            try{Check(Members().State=="unavailable","连续查询发现保护标记，立即拒绝读取");}
            finally{File.Delete(hold);}
            Check(Episode()==2,"保护解除后重新校验并恢复");
            var prior=Reader();
            Login(993);
            Check(Details(workspace.HandleMcpAccountControl(receipt)!).GetProperty("total").GetInt32()==0&&
                !ReferenceEquals(prior,Reader()),
                "切换测试账号没有上一账号回执");
            Login(992);
            Sql(writer,"DELETE FROM native_posts WHERE uid=992");
            Check(Details(workspace.HandleMcpAccountControl(receipt)!).GetProperty("total").GetInt32()==0,
                "删除后的回执不复用上一页结果");
            Check(before==store.Control()&&remote.Requests==0,"监控读取未联网，也未更改运行代次");
        }finally{workspace.EndSession();}
        Check(Reader()==null&&timer.GetValue(workspace) is System.Windows.Threading.DispatcherTimer{IsEnabled:false},
            "关窗立即释放查询连接并停止回收计时");
    }
}
