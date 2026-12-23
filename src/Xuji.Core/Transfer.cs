using System.Diagnostics;
using System.Security.Cryptography;
namespace Xuji.Core;

public sealed record TransferProgress(long RenderId,string State,long Bytes,long Total,long Speed,long Reused,DateTimeOffset Updated) {
    public double Percent=>Total<=0?0:Bytes==Total&&State=="已传完"?100:Math.Min(99.99,Math.Floor(10000d*Bytes/Total)/100);
    public long? EtaSeconds=>State=="已传完"?0:Speed>0&&State=="传输中"?(long)Math.Ceiling((Total-Bytes)/(double)Speed):null;
    public string LocalTime=>Updated.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
}
public sealed partial class Store {
    void InitTransfers()=>Exec("""
        CREATE TABLE IF NOT EXISTS sample_transfer(
            render_id INTEGER PRIMARY KEY,state TEXT NOT NULL,bytes INTEGER NOT NULL,total INTEGER NOT NULL,
            speed INTEGER NOT NULL,reused INTEGER NOT NULL,updated INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS sample_transfer_options(id INTEGER PRIMARY KEY CHECK(id=1),hold INTEGER NOT NULL);
        """);
    public List<TransferProgress> Transfers(){
        InitTransfers();
        var rows=new List<TransferProgress>();
        using var c=Cmd("SELECT render_id,state,bytes,total,speed,reused,updated FROM sample_transfer ORDER BY updated DESC");
        using var r=c.ExecuteReader();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),
            r.GetInt64(5),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6))));
        return rows;
    }
    public void RecoverInterruptedTransfers(){
        InitTransfers();
        Exec("UPDATE sample_transfer SET state='已中断',speed=0 WHERE state='传输中'");
    }
    public bool IsTransferOnly(){
        InitTransfers();
        using var c=Cmd("SELECT hold FROM sample_transfer_options WHERE id=1");
        return Convert.ToInt64(c.ExecuteScalar())==1;
    }
    public void SetTransferOnly(bool hold)=>Atomic(()=>{
        InitTransfers();
        Exec("INSERT OR REPLACE INTO sample_transfer_options VALUES(1,$0)",hold);
        Event("SAMPLE_HOLD",hold?"暂缓新提交，允许传输":"允许模拟提交");
        return true;
    });

    // Independent fixture stores receipt hashes, never raw video or a second copy.
    // Confirmed chunks can be reused only after comparing their actual bytes again.
    bool ReceiveBlock(string digest,long offset,ReadOnlySpan<byte> bytes){
        var hash=Convert.ToHexString(SHA256.HashData(bytes));
        using var c=Cmd("INSERT OR IGNORE INTO fixture_blocks VALUES($0,$1,$2,$3)",digest,offset,bytes.Length,hash);
        return c.ExecuteNonQuery()==0;
    }
    async Task<bool> TransferSample(Delivery d,FileStream stream,long generation,CancellationToken ct){
        var epoch=ReviewEpoch(d.Show,d.Season,d.Episode);
        var duration=TimeSpan.FromSeconds(60);
        var lease=TryAcquireLease("transfer:"+SampleAccount,Guid.NewGuid().ToString("N"),DateTimeOffset.UtcNow,duration);
        if(lease==null)throw new OperationCanceledException();
        long total=stream.Length,done=0,reused=0,last=0;
        var clock=Stopwatch.StartNew();
        long heartbeat=0,saved=0;
        void Report(string state){
            var speed=state=="传输中"?(long)(done/Math.Max(.001,clock.Elapsed.TotalSeconds)):0;
            Atomic(()=>{
                if(Control()!=("simulation",generation))return false;
                if(epoch!=ReviewEpoch(d.Show,d.Season,d.Episode)||IsReviewBlocked(d.Show,d.Season,d.Episode)){
                    state="审核剔除";speed=0;
                }
                Exec("INSERT OR REPLACE INTO sample_transfer VALUES($0,$1,$2,$3,$4,$5,$6)",d.RenderId,state,done,total,speed,reused,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                return true;
            });
            saved=clock.ElapsedMilliseconds;last=done;
        }
        void Guard(){
            ct.ThrowIfCancellationRequested();
            var p=Shows().SingleOrDefault(x=>x.Id==d.Show);
            if(lease.Generation!=generation||Control().Generation!=generation||!CanRunScope("upload",d.Show)||
               epoch!=ReviewEpoch(d.Show,d.Season,d.Episode)||IsReviewBlocked(d.Show,d.Season,d.Episode)||
               p is not {Tracking:true,Download:true,Upload:true}||QuotaFor(SampleAccount)!=null)
                throw new OperationCanceledException();
            if(clock.ElapsedMilliseconds-heartbeat>=10000){
                if(!RenewLease(lease,DateTimeOffset.UtcNow,duration))throw new OperationCanceledException();
                heartbeat=clock.ElapsedMilliseconds;
            }
        }
        try{
            InitTransfers();
            Guard();
            using var target=new Store(db.DataSource+".simulated-platform.db");
            target.Exec("""
              CREATE TABLE IF NOT EXISTS fixture_blocks(
                digest TEXT NOT NULL,offset_bytes INTEGER NOT NULL,length INTEGER NOT NULL,sha TEXT NOT NULL,
                PRIMARY KEY(digest,offset_bytes,length,sha))
              """);
            Report("传输中");
            using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[(int)Math.Min(4*1024*1024,total)];
            while(done<total){
                Guard();
                int n=(int)Math.Min(buffer.Length,total-done);
                await stream.ReadExactlyAsync(buffer.AsMemory(0,n),ct);
                Guard();
                sha.AppendData(buffer,0,n);
                if(target.ReceiveBlock(d.Hash,done,buffer.AsSpan(0,n)))reused+=n;
                done+=n;
                if(clock.ElapsedMilliseconds-saved>=250||done-last>=64L*1024*1024)Report("传输中");
            }
            Guard();
            if(total==0||Convert.ToHexString(sha.GetHashAndReset())!=d.Hash){
                Report("校验失败");return false;
            }
            Report("已传完");
            Event("SAMPLE_TRANSFERRED",$"{d.RenderId} bytes={done} reused={reused}");
            return true;
        }catch(OperationCanceledException){Report("已中断");throw;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException){
            Report("传输异常");throw;
        }finally{ReleaseLease(lease);}
    }
}
