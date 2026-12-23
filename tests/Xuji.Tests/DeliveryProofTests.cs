using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class DeliveryProofTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"delivery-proof-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(root,"queue.db");
        var input=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var source=Path.Combine(input,"source.fixture");
        var tail=Path.Combine(input,"tail.fixture");
        var output=Path.Combine(root,"output.fixture");
        File.WriteAllText(source,"source");File.WriteAllText(tail,"tail");
        using var store=new Store(database);
        var show=store.EnsureMediaFixture();
        store.SetPermission(show,"upload",true);store.StartDrill();
        var id=store.EnqueueRender(show,source,tail,output,source,tail);
        var job=store.ClaimRender()!;
        File.WriteAllText(output,"synthetic output");
        var hash=MediaEngine.Hash(output);
        var media=new MediaInfo(1,2,2,true,"synthetic");
        store.FinishRender(job,new RenderEvidence(output,job.SourceHash,job.TailHash,hash,media),"");
        using var fixture=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
        fixture.Open();
        void Change(string sql,string value){
            using var cmd=fixture.CreateCommand();cmd.CommandText=sql;
            cmd.Parameters.AddWithValue("$value",value);cmd.ExecuteNonQuery();
        }
        void Evidence(string json)=>Change("UPDATE render_jobs SET evidence=$value",json);
        string Legacy(string? digest,string? path=null,string? first=null,string? end=null)=>JsonSerializer.Serialize(
            new{Output=path??output,SourceHash=first??job.SourceHash,TailHash=end??job.TailHash,OutputHash=digest,Media=media});
        bool Rejected(){
            try{store.BindDelivery(id,1,2);return false;}
            catch(InvalidOperationException){return store.Deliveries().Count==0;}
        }
        foreach(var (name,evidence) in new (string,string)[]{
            ("invalid JSON","{"),("empty evidence","{}"),("null hash",Legacy(null)),
            ("non-hex digest",Legacy(new string('Z',64))),("wrong digest",Legacy(new string('0',64))),
            ("wrong path",Legacy(hash,source)),("source mismatch",Legacy(hash,first:job.TailHash)),
            ("tail mismatch",Legacy(hash,end:job.SourceHash)),("missing media",JsonSerializer.Serialize(new{Output=output,job.SourceHash,job.TailHash,OutputHash=hash}))
        }){
            Evidence(evidence);
            check(Rejected(),"delivery proof rejects "+name);
        }
        Evidence(Legacy(hash));
        File.Move(source,source+".archived");File.Move(tail,tail+".archived");
        store.BindDelivery(id,1,2);
        check(store.Deliveries().Single().Hash==hash,"delivery proof legacy evidence works without original inputs");
        var platform=new MemoryPlatform();
        void Process()=>store.ProcessDelivery(platform,default).GetAwaiter().GetResult();
        void Reset()=>Change("UPDATE sample_delivery SET result=$value","");
        Change("UPDATE sample_delivery SET episode=$value","3");
        Process();
        check(store.Transfers().Count==0&&platform.SubmitCalls==0&&store.Deliveries().Single().State.StartsWith("需核实"),"delivery proof episode changed before transfer");
        Change("UPDATE sample_delivery SET episode=$value","2");Reset();
        Change("UPDATE render_jobs SET source=$value",source+".other");
        Process();
        check(store.Transfers().Count==0&&platform.SubmitCalls==0&&store.Deliveries().Single().State.StartsWith("需核实"),"delivery proof source changed before transfer");
        Change("UPDATE render_jobs SET source=$value",source);Reset();
        Evidence(Legacy(null));Process();
        check(store.Transfers().Count==0&&platform.SubmitCalls==0&&store.Deliveries().Single().State.StartsWith("需核实"),"delivery proof missing digest before transfer");
        Evidence(Legacy(hash));Reset();
        File.AppendAllText(output,"changed");Process();
        check(store.Transfers().Single() is {State:"校验失败",Bytes:0}&&platform.SubmitCalls==0&&!File.Exists(database+".simulated-platform.db"),
            "delivery proof modified output blocked before first block");
        File.WriteAllText(output,"synthetic output");Reset();
        Process();
        check(store.Deliveries().Single().State=="回读一致"&&platform.SubmitCalls==1,"delivery proof legacy evidence permits verified transfer");
        Reset();Evidence("{");File.Move(output,output+".archived");
        Process();
        check(store.Deliveries().Single().State=="回读一致"&&platform.SubmitCalls==1,"delivery proof accepted receipt rechecked without media or duplicate submission");
    }
}
