using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    sealed class ReceiptPreviewOffline:HttpMessageHandler {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            Requests++;
            throw new InvalidOperationException("禁止联网");
        }
    }
    static void ReceiptStartupCheck(){
        if(RuntimePaths.TestDirectory==null)throw new InvalidOperationException("必须使用隔离测试库");
        using var store=new Store(RuntimePaths.Database);
        var before=store.Control();
        _=store.NativePosts(9531);
        using var writer=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=RuntimePaths.Database,Pooling=false}.ToString());
        writer.Open();
        Sql(writer,"""
            WITH RECURSIVE s(n) AS (SELECT 1 UNION ALL SELECT n+1 FROM s WHERE n<210)
            INSERT INTO native_posts
            SELECT 9531,71,n,'作品第'||n||'话','fixture-'||n,n,'BV'||printf('%010d',n),'已受理','2026-12-01T00:00:00Z' FROM s;
            INSERT INTO native_posts VALUES(9532,72,1,'另一账号','fixture-1',0,'','提交待核','2026-12-01T00:00:00Z');
            """);
        using var offline=new ReceiptPreviewOffline();
        using var active=new NativeCreator(offline,offline);
        var workspace=new CreatorWorkspace();
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(CreatorWorkspace);
        T Field<T>(string name)=>(T)type.GetField(name,access)!.GetValue(workspace)!;
        object? Invoke(string name,params object[] args)=>type.GetMethod(name,access)!.Invoke(workspace,args);
        type.GetField("client",access)!.SetValue(workspace,active);
        void Login(long uid)=>typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(active,new NativeIdentity(uid,"隔离账号"));
        Task Load()=>(Task)Invoke("ShowLocalJournalAsync",active,active.Account!,CancellationToken.None)!;
        static void Drain(Task task){
            if(!task.IsCompleted){
                var frame=new DispatcherFrame();
                var dispatcher=Dispatcher.CurrentDispatcher;
                void Finish()=>dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>frame.Continue=false));
                using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var timeout=deadline.Token.Register(Finish);
                task.GetAwaiter().OnCompleted(Finish);
                Dispatcher.PushFrame(frame);
                if(!task.IsCompleted)throw new TimeoutException("本机回执预览未结束");
            }
            task.GetAwaiter().GetResult();
        }
        CreatorReply Status()=>workspace.HandleCommand("status");
        int? MonitorCount(){
            string raw=Status().Line();
            if(!CreatorCommandClient.TryValidateReply(raw))throw new InvalidDataException("响应不兼容桌面协议");
            using var line=JsonDocument.Parse(raw);
            return CreatorMcpServer.StatusReceiptCount(line.RootElement);
        }
        CreatorWorkflowStageSnapshot Stage()=>Status().Workflow!.Stages.Single(x=>x.Stage=="receipt");
        var journal=Field<DataGrid>("journal");
        var timer=Field<DispatcherTimer>("timer");
        var interval=timer.Interval;
        try{
            Login(9531);
            var gate=Status().Workflow!.Gate;
            Check(Status().Receipts==0&&MonitorCount()==null&&Stage().State=="unavailable",
                "尚未读取时桌面管道保留整数兼容，监控显示未知");
            Check(!CreatorCommandClient.TryValidateReply(Status().Line().Replace("\"receipts\":0","\"receipts\":null")),
                "原管道校验仍拒绝 null 计数");
            Drain(Load());
            var status=Status();
            using var line=JsonDocument.Parse(status.Line());
            Check(status.Receipts==210&&MonitorCount()==210&&line.RootElement.GetProperty("receipts").GetInt32()==210&&
                Stage().State=="localOnly"&&Stage().Message.Contains("待同步")&&journal.Items.Count==210&&
                journal.Items.Cast<NativeReceiptView>().All(row=>row.Online=="等待回查")&&
                Field<Button>("receiptLink").Content.ToString()!.Contains("210")&&
                Field<WrapPanel>("directoryLinks").Visibility==Visibility.Visible&&
                !Field<Button>("journalLocate").IsEnabled,"平台目录未同步时显示 210 条本机回执，不推断入集或审核");
            Check(status.Workflow!.Gate==gate&&!timer.IsEnabled&&timer.Interval==interval&&store.Control()==before&&offline.Requests==0,
                "本机预览不改变门控、定时、运行意图，不请求平台");
            Login(9532);
            Check(MonitorCount()==null&&Status().Receipts==0,"换账号前一份缓存立即失效");
            Drain(Load());
            Check(Status().Receipts==1&&journal.Items.Count==1&&journal.Items[0] is NativeReceiptView{Title:"另一账号",Online:"未确认受理"},
                "只读新账号的待核回执，不重发、不串号");
            Login(9532);
            Check(MonitorCount()==null,"同 UID 新登录也不借用上一会话回执");
            Login(9533);
            Drain(Load());
            Check(Status().Receipts==0&&MonitorCount()==0&&journal.Items.Count==0&&Stage().State=="localOnly","核实空账号才显示零条");
            Login(9531);
            var stale=Load();
            Invoke("ClearJournal");
            Drain(stale);
            Check(MonitorCount()==null&&journal.Items.Count==0&&Field<int>("receiptCount")==0,
                "清空后延迟读取不得复活旧账号记录");
            var superseded=Load();
            Invoke("BindJournal",9531L,Array.Empty<NativeReceiptView>(),0);
            Drain(superseded);
            Check(Status().Receipts==0&&journal.Items.Count==0,"正式回执更新优先于较早的本机预览");
            Invoke("ClearJournal");
            string hold=RuntimePaths.Database+".write-hold";
            File.WriteAllText(hold,"fixture");
            try{
                Drain(Load());
                Check(MonitorCount()==null&&Stage().State=="unavailable"&&!timer.IsEnabled&&offline.Requests==0,
                    "存储保护时数量未知，不影响自动操作授权或主动联网");
            }finally{File.Delete(hold);}
        }finally{
            workspace.EndSession();
            Sql(writer,"DELETE FROM native_posts WHERE uid IN (9531,9532)");
        }
    }
}
