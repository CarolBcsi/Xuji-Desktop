using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class DeskMediaTests {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string link,string existing,IntPtr attrs);

    // Guard tests only. Header bytes are not a film; the real codec/Worker
    // round-trip and output proof are checked separately in DeskMediaWorkflow.
    public static async Task Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"desk-pin-"+Guid.NewGuid().ToString("N"))).FullName;
        var catalog=Path.Combine(folder,"queue.db");
        var root=Path.Combine(folder,"offline-intake",Guid.NewGuid().ToString("N"));
        var input=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"input")).FullName,"source.mp4");
        var output=Path.Combine(Directory.CreateDirectory(Path.Combine(root,"render")).FullName,"result.mp4");
        var original=Path.Combine(folder,"not-present.mp4");
        var tail=Path.Combine(folder,"tail-not-present.mp4");
        using var db=new Store(catalog);
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        db.Intakes();db.RenderJobs();db.ReviewBlocks();
        var control=db.Control();
        var events=db.Events().Count;
        var bytes=new byte[128];
        "ftypisom"u8.CopyTo(bytes.AsSpan(4));
        bytes[3]=24;
        File.WriteAllBytes(input,bytes);
        var hash=MediaEngine.Hash(input);
        var arrival=new ArrivalTicket(new("FSDM","Demo",2,4,"新增",DateTimeOffset.UnixEpoch),"","",0,0,0);
        using var data=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=catalog,Pooling=false}.ToString());
        data.Open();
        void Sql(string sql,params object[] values){
            using var statement=data.CreateCommand();
            statement.CommandText=sql;
            for(var i=0;i<values.Length;i++)statement.Parameters.AddWithValue("$"+i,values[i]);
            statement.ExecuteNonQuery();
        }
        Sql("""
            CREATE TABLE IF NOT EXISTS arrival_guard(intake INTEGER PRIMARY KEY,ticket TEXT NOT NULL);
            INSERT INTO arrival_guard VALUES(9,$0);
            INSERT INTO local_intake(id,site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen,render_id)
            VALUES(9,'FSDM','Demo',2,4,$1,$2,$3,$4,'encoder',$5,$6,128,0,'ready',0,7);
            INSERT INTO render_jobs(id,show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
            VALUES(7,'Demo',$3,$2,$4,'encoder','probe',$5,$6,'queued',0);
            """,JsonSerializer.Serialize(arrival),original,tail,input,output,hash,new string('A',64));

        Task<DeskClip> Preview(bool rendered=false)=>db.VerifyDeskClip("Demo",2,4,9,rendered);
        void Test(bool result,string message)=>check(result,"工作台预览 · "+message);
        async Task<bool> Blocked(bool rendered=false){
            try{using var clip=await Preview(rendered);return false;}
            catch(Exception ex)when(ex is InvalidDataException or InvalidOperationException or FileNotFoundException){return true;}
        }
        using(var clip=await Preview()){
            Test(clip.File==input&&clip.Bytes==128&&clip.Sha256==hash&&clip.IntakeId==9&&!clip.Rendered&&!File.Exists(original),
                "渲染排队时仍可核验受管副本，无需打开原件或尾段");
            using var player=File.OpenRead(clip.File);
            Test(player.Length==128,"播放器可共享只读句柄");
        }
        using(var clip=await Preview()){
            bool locked=false;
            try{using var writer=File.Open(input,FileMode.Open,FileAccess.Write,FileShare.Read);}
            catch(IOException){locked=true;}
            Test(locked,"等待播放确认期间阻止替换");
        }
        using(var writer=File.Open(input,FileMode.Open,FileAccess.Write,FileShare.Read))
            Test(writer.CanWrite,"关闭预览后释放句柄");
        bool cancelled=false;
        try{using var ignored=await db.VerifyDeskClip("Demo",2,4,9,false,new CancellationToken(true));}
        catch(OperationCanceledException){cancelled=true;}
        Test(cancelled,"已取消的核验不交付文件");
        File.WriteAllBytes(output,bytes);
        Test(await Blocked(true),"只有成片路径和文件不代表渲染完成");
        Sql("UPDATE local_intake SET state='copying'");
        Test(await Blocked(),"复制中不开放预览");
        Sql("UPDATE local_intake SET state='ready',local_file=$0;UPDATE render_jobs SET source=$0",output);
        Test(await Blocked(),"即使两条任务同步改道，也不允许成片冒充接收副本");
        Sql("UPDATE local_intake SET local_file=$0;UPDATE render_jobs SET source=$0,tail_hash='other'",input);
        Test(await Blocked(),"渲染尾段指纹串线阻断");
        Sql("UPDATE render_jobs SET tail_hash=$0;UPDATE arrival_guard SET ticket=$1",new string('A',64),
            JsonSerializer.Serialize(arrival with{Gap=arrival.Gap with{Episode=3}}));
        Test(await Blocked(),"首次收件凭证与当前集号不符阻断");
        Sql("UPDATE arrival_guard SET ticket=$0",JsonSerializer.Serialize(arrival));
        File.WriteAllBytes(input,bytes[..^1]);
        Test(await Blocked(),"截断文件不得播放");
        bytes[4]=0;File.WriteAllBytes(input,bytes);
        Sql("UPDATE local_intake SET digest=$0;UPDATE render_jobs SET source_hash=$0",MediaEngine.Hash(input));
        Test(await Blocked(),"即使指纹一致，缺 MP4 标识仍阻断");
        bytes[4]=(byte)'f';File.WriteAllBytes(input,bytes);
        Sql("UPDATE local_intake SET digest=$0;UPDATE render_jobs SET source_hash=$0",hash);
        using(var clip=await Preview())Test(clip.Sha256==hash,"修复夹具后重新校验，不复用失败结果");
        if(!CreateHardLink(Path.Combine(folder,"second-name.fixture"),input,IntPtr.Zero))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        Test(await Blocked(),"同内容硬链接拒绝交给播放器");
        Test(db.Control()==control&&db.Events().Count==events&&db.Deliveries().Count==0&&db.Submissions().Count==0,
            "预览与阻断均不启动队列或产生交付");
    }
}
