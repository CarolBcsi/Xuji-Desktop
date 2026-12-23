using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool CreateHardLink(string path,string existing,IntPtr unused);
    sealed class Offline:HttpMessageHandler {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;throw new InvalidOperationException("禁止联网");
        }
    }
    [STAThread] static void Main(){
        var dir=Directory.CreateTempSubdirectory("Xuji-TrialReceipts-").FullName;
        RuntimePaths.TestDirectory=dir;
        Console.WriteLine(dir);
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var root=Path.Combine(dir,"SeasonTrials");
        var user=new NativeIdentity(701,"模拟账号");
        NativePost Row(int ep,long uid=701)=>new(uid,812,ep,"隔离样本 · "+ep,new string((char)('A'+ep),64),
            900+ep,"BV1xx000000"+ep,"已受理",DateTimeOffset.UtcNow);
        var a=Row(1);var b=Row(2);var pending=Row(3) with{Aid=0,Bvid="",Stage="传输中"};
        DirectoryVideo Video(NativePost post,int state)=>new(post.Aid,post.Bvid,post.Title,state,"状态说明");
        var catalog=new CreatorDirectory(DateTimeOffset.UtcNow,[Video(a,0),Video(b,-30)],
            [new(812,"隔离合集",0,1,[a.Aid],true)],1);
        NativeReceiptView[] Read()=>SeasonTrialReceipts.Read(user.Uid,catalog);
        Check(Read().Length==0&&!Directory.Exists(root),"缺目录不创建");
        string FileFor(string name)=>Path.Combine(Directory.CreateDirectory(Path.Combine(root,name)).FullName,"offline.db");
        var trial=FileFor("BGM638081");
        static void Seed(Store db,NativePost post){
            var draft=post with{Aid=0,Bvid="",Stage="传输中"};
            db.ClaimPost(draft);
            db.AdvancePost(draft,post.Stage,post.Aid,post.Bvid);
        }
        using(var db=new Store(trial)){
            Seed(db,a);Seed(db,b);db.ClaimPost(pending);Seed(db,Row(4,777));
        }
        SqliteConnection.ClearAllPools();
        Check(Read().Length==3&&Read().All(v=>v.Title.StartsWith("『单番实测』")&&v.Message.Contains("BGM638081 · 只读")),"只取本账号并显示来源");
        Check(Read().Single(v=>v.Aid==a.Aid).Online=="已公开 · 已入集"&&Read().Single(v=>v.Aid==b.Aid).Online=="审核中","按当次目录核对入集和审核状态");
        Check(Read().Single(v=>v.Aid==0).Online=="未确认受理","不推断无 AID 的回执已受理");
        Check(SeasonTrialReceipts.Read(0,catalog).Length==0&&SeasonTrialReceipts.Read(777,catalog).Single().Aid==904,"账号隔离");
        Check(SeasonTrialReceipts.Read(701,null).Where(v=>v.Aid>0).All(v=>v.Online=="等待回查"),"无目录不推断线上结果");
        foreach(var changed in new[]{Video(a,0) with{Title="不同"},Video(a,0) with{Bvid="BVother"},Video(a,0) with{Aid=123}}){
            var row=SeasonTrialReceipts.Read(701,catalog with{Videos=[changed]}).Single(v=>v.Aid==901);
            Check(row.Online=="身份待核"&&!row.Message.Contains("状态说明"),"标题、BV 或 AID 冲突保留待核");
        }
        var collision=SeasonTrialReceipts.Read(701,catalog with{Videos=[Video(a,0),Video(a,-2)]});
        Check(collision.Single(v=>v.Aid==901).Online=="身份待核","重复身份不推断成功");
        Check(SeasonTrialReceipts.Read(701,catalog with{Seasons=[]}).Single(v=>v.Aid==901).Online=="已公开 · 待核入集","公开不等于入集");
        foreach(string name in new[]{"BGM0","BGM0123","bgm1","BGM123b","BGM１２","BGM-2","BGM2147483648","tmp/BGM3","MediaChecks"})
            File.Copy(trial,FileFor(name));
        File.WriteAllText(FileFor("BGM15"),new string('!',200));
        File.Copy(trial,FileFor("BGM16"));File.WriteAllText(FileFor("BGM16")+"-wal","closed?");
        Check(Read().Length==3,"忽略非规范路径、损坏库和 WAL 未收束的库");
        var original=Path.Combine(dir,"origin.db");File.Copy(trial,original);
        Check(CreateHardLink(FileFor("BGM17"),original,IntPtr.Zero)&&Read().Length==3,"拒绝硬链接");
        var trap=FileFor("BGM21");
        using(var sql=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=trap,Pooling=false}.ToString())){
            sql.Open();using var cmd=sql.CreateCommand();
            cmd.CommandText="CREATE VIEW native_posts AS SELECT 701 uid,812 season,1 ep,'伪造' title,901 aid,'BV1' bvid,'已受理' stage,'2026-01-01T00:00:00.0000000+00:00' updated";
            cmd.ExecuteNonQuery();
        }
        Check(Read().Length==3,"拒绝以视图冒充回执表");
        using(var writer=File.Open(trial,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
            Check(Read().Length==0,"不读写入中的试验库");
        var bytes=File.ReadAllBytes(trial);
        var written=File.GetLastWriteTimeUtc(trial);
        var before=Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order().ToArray();
        using(var db=new Store(RuntimePaths.Database)){Check(db.NativePosts(701).Length==0,"正式模拟库初始无回执");}
        var transport=new Offline();
        using var client=new NativeCreator(transport,transport);
        typeof(NativeCreator).GetProperty("Account")!.SetValue(client,user);
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,catalog);
        var panel=new CreatorWorkspace();
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        FieldInfo Field(string name)=>typeof(CreatorWorkspace).GetField(name,flags)!;
        T Get<T>(string field)=>(T)Field(field).GetValue(panel)!;
        void Refresh()=>typeof(CreatorWorkspace).GetMethod("UpdateJournal",flags)!.Invoke(panel,null);
        Field("client").SetValue(panel,client);
        Refresh();
        var grid=Get<DataGrid>("journal");
        var timer=Get<DispatcherTimer>("timer");
        Check(grid.IsReadOnly&&grid.Items.Count==3&&Get<int>("receiptCount")==0&&timer.Interval.TotalMinutes==30,
            "单番实测可见、不可改，不计入正式回执，不加速计时器");
        var normal=Row(5);
        using(var db=new Store(RuntimePaths.Database)){
            Check(db.NativePosts(701).Length==0,"不把实测写入正式模拟库");Seed(db,normal);
        }
        Refresh();
        Check(grid.Items.Count==4&&Get<int>("receiptCount")==1&&timer.Interval.TotalMinutes==5&&
            ((NativeReceiptView)grid.Items[0]).Title==normal.Title,"正式回执仍单独驱动回查");
        Check(!panel.IsLoaded&&!timer.IsEnabled&&transport.Calls==0,"未加载业务面板、启动定时或发起请求");
        Check(bytes.SequenceEqual(File.ReadAllBytes(trial))&&written==File.GetLastWriteTimeUtc(trial)&&
            before.SequenceEqual(Directory.GetFiles(root,"*",SearchOption.AllDirectories).Order()),"原试验库逐字节不变，无新增文件");
        app.Shutdown();
    }
    static void Check(bool ok,string message){
        if(!ok)throw new InvalidOperationException(message);
        Console.WriteLine("PASS "+message);
    }
}
