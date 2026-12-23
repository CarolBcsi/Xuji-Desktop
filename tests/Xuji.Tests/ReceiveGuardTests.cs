using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ReceiveGuardTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        const string a="WeekA40",b="WeekB40";
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var db=s.Db;
        void Test(bool ok,string label)=>check(ok,"周收件防护 · "+label);
        static bool Clean(Store target)=>target.Inbox().Count==0&&target.WeekIntakeHistory().Length==0&&
            !target.Events().Any(e=>e.Kind is "WEEK_INBOX" or "INBOX_ARMED");
        static bool Denied(Action action){
            try{action();return false;}catch(InvalidOperationException){return true;}
        }
        void Reject(WeekEnrollment preview,string[] grants,string label)=>
            Test(Denied(()=>db.EnrollWeek(preview,grants))&&Clean(db),label);

        var p=s.Preview();
        var first=p.Items.Single(i=>i.Row.Show==a);
        var other=p.Items.Single(i=>i.Row.Show==b);
        var fake=other.Row with{CanBind=true,Provider=first.Row.Provider};
        Test(Denied(()=>db.PreviewWeekEnrollment(p.Board,[first.Row,fake],s.Folder,s.Tail))&&Clean(db),
            "预检拒绝冒用另一番的来源和绑定资格");
        Reject(p with{Items=[first,other with{Row=fake}]},[b],"伪造预检明细不能骗取模拟投稿");
        Reject(p with{Items=[first,first]},[],"一集重复两次不写入等待队列");
        Reject(p with{Items=[first]},[],"确认前缩减分集但沿用整批指纹被拒");
        Reject(p with{Items=[first with{Present=true},other]},[],"自行改写到件标志不能用于登记");
        Reject(p,[a,b],"夹带未授权番时已授权番也不登记");
        Reject(p,[a,a],"同番重复授权不能通过确认");
        var onlyB=db.PreviewWeekEnrollment(p.Board,[other.Row],s.Folder,s.Tail);
        Reject(onlyB,[a],"具备权限但不在本次选择中的番也不可绑定");

        // Keep every row and generation identical; only the physical store differs.
        var copy=Path.Combine(Path.GetDirectoryName(s.Database)!,"foreign.db");
        using(var src=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=s.Database,Pooling=false}.ToString()))
        using(var dst=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=copy,Pooling=false}.ToString())){
            src.Open();dst.Open();src.BackupDatabase(dst);
        }
        using(var foreign=new Store(copy)){
            var projection=foreign.ReadWeekReceiving(p.Board.Sheet,p.Board.Selected);
            Test(projection.Rows.SequenceEqual(p.Board.Rows)&&projection.Stamp!=p.Board.Stamp&&
                Denied(()=>foreign.EnrollWeek(p,[a]))&&Clean(foreign)&&Clean(db),
                "同代同内容的数据库副本不得复用原库预检");
        }
        var tail=File.ReadAllBytes(s.Tail);
        var changed=tail.ToArray();
        changed[^1]^=1;
        File.WriteAllBytes(s.Tail,changed);
        Reject(p,[a],"尾段等长替换仍按内容指纹拒绝整批");
        File.WriteAllBytes(s.Tail,tail);
        var file=Path.Combine(s.Folder,other.Row.FileName);
        File.WriteAllBytes(file,tail);
        Reject(p,[a],"确认前第二番到件要求重做预检");
        var seen=s.Preview();
        File.Move(file,file+".hold");
        Reject(seen,[a],"已见文件在确认前移走不登记任何一番");

        static bool Cancelled(Action action,CancellationToken token){
            try{action();return false;}catch(OperationCanceledException e){return e.CancellationToken==token;}
        }
        var cancelled=new CancellationToken(true);
        Test(Cancelled(()=>db.PreviewWeekEnrollment(p.Board,[first.Row],s.Folder,s.Tail,cancelled),cancelled)&&
            Cancelled(()=>db.EnrollWeek(p,[a],cancelled),cancelled)&&Clean(db),
            "预检与登记都传回取消信号且无写入");

        using var peer=new Store(s.Database);
        p=s.Preview();
        peer.SetPermission(a,"upload",false);
        peer.SetPermission(a,"upload",true);
        Reject(p,[a],"另一连接撤销再授予上传权限后旧确认失效");
        p=s.Preview();
        peer.SetScopePaused("show",b,true);
        peer.SetScopePaused("show",b,false);
        Reject(p,[a],"单番暂停又恢复不能沿用原预检");
        p=s.Preview();
        peer.ConfigureEncoder(null);
        peer.ConfigureEncoder(ffmpeg);
        Reject(p,[a],"取消工具设置又选回同一路径后须重新预检");
        p=s.Preview();
        peer.Stop();
        Reject(p,[a],"停机后拒绝待确认的整批收件");
        peer.StartDrill();
        Reject(p,[a],"离线运行重开后原代次不能登记");
        p=s.Preview();
        var prior=db.Dispatch();
        peer.Stop();
        peer.SetDispatch(prior with{Mode=WorkMode.Prepare});
        peer.StartDrill();
        var prepare=s.Preview();
        Test(prepare.Items.Length==2&&prepare.Items.All(i=>!i.Row.CanBind)&&
            Denied(()=>db.EnrollWeek(prepare,[a]))&&Clean(db),"仅准备模式不继承原来的投递授权");
        peer.Stop();
        peer.SetDispatch(prior);
        peer.StartDrill();
        Reject(p,[a],"切回自动模式也不能重放切换前的确认");
        var fresh=s.Preview();
        Test(db.EnrollWeek(fresh,[a]).Length==2&&peer.WeekIntakeHistory().Single() is {Pending:2,Bound:1}&&
            peer.Inbox().Count==2,"全部拒绝后重新预检仍可一次登记两番且只绑定星港");
    }
}
