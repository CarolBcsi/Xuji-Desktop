using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;
public sealed record MirrorOffer(SourceRoute Route,DiscoveryEpisode Gap,long Generation,string File,string Tail,
    string Digest,string TailDigest,long Bytes,ArrivalTicket Ticket){
    [System.Text.Json.Serialization.JsonInclude]
    public string? FullRevision{get;internal init;}
    public long Review {get;init;}
    public long PermissionRevision {get;init;}
    public long UploadRevision {get;init;}
}
public sealed record MirrorJob(long Id,MirrorOffer Offer,bool Bind,string State,string Note,long Received,long Resumed,
    int Failures,DateTimeOffset? Retry,long IntakeId);

public sealed partial class Store {
    void InitMirrors()=>Exec("""
        CREATE TABLE IF NOT EXISTS mirror_access(show_id TEXT PRIMARY KEY,revision INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS mirror_queue(
            id INTEGER PRIMARY KEY,show_id TEXT,season INTEGER,episode INTEGER,generation INTEGER,
            offer TEXT NOT NULL,bind INTEGER NOT NULL,state TEXT NOT NULL,note TEXT NOT NULL,
            received INTEGER DEFAULT 0,resumed INTEGER DEFAULT 0,failures INTEGER DEFAULT 0,
            due INTEGER DEFAULT 0,intake INTEGER DEFAULT 0,owner TEXT DEFAULT '');
        CREATE UNIQUE INDEX IF NOT EXISTS mirror_pending ON mirror_queue(show_id,season,episode,generation)
            WHERE state IN ('等待','传输中','退避');
        """);
    long MirrorRevision(string show){
        using var q=Cmd("SELECT revision FROM mirror_access WHERE show_id=$0",show);
        return q.ExecuteScalar() is long n?n:0;
    }
    long MirrorUploadRevision(string show){
        if(!MigrationTable("mirror_upload_access"))return 0;
        using var q=Cmd("SELECT revision FROM mirror_upload_access WHERE show_id=$0",show);
        return q.ExecuteScalar() is long n?n:0;
    }
    void RevokeMirrors(string show,bool uploadOnly=false){
        if(!MigrationTable("mirror_queue"))return;
        if(uploadOnly){
            Exec("CREATE TABLE IF NOT EXISTS mirror_upload_access(show_id TEXT PRIMARY KEY,revision INTEGER NOT NULL)");
            Exec("INSERT INTO mirror_upload_access VALUES($0,1) ON CONFLICT(show_id) DO UPDATE SET revision=revision+1",show);
        }else Exec("INSERT INTO mirror_access VALUES($0,1) ON CONFLICT(show_id) DO UPDATE SET revision=revision+1",show);
        Exec("""
            UPDATE mirror_queue SET state='已失效',owner='',due=0,note='权限已撤销，请重新核准。'
            WHERE show_id=$0 AND ($1=0 OR bind=1) AND state IN ('等待','传输中','退避')
            """,show,uploadOnly);
    }
    bool MirrorPending(string show,int season,int episode,long? except=null){
        if(!MigrationTable("mirror_queue"))return false;
        using var q=Cmd("""
            SELECT 1 FROM mirror_queue WHERE show_id=$0 AND season=$1 AND episode=$2 AND generation=$3
              AND state IN ('等待','传输中','退避') AND id<>$4
            """,show,season,episode,Control().Generation,except??0);
        return q.ExecuteScalar()!=null;
    }
    public MirrorJob[] MirrorJobs()=>ReadMirrors(null);
    MirrorJob[] ReadMirrors(long? id,bool activeOnly=false){
        if(!MigrationTable("mirror_queue"))return [];
        var gen=Control().Generation;
        using var q=id.HasValue?Cmd("SELECT * FROM mirror_queue WHERE id=$0",id.Value):activeOnly?
            Cmd("SELECT * FROM mirror_queue WHERE generation=$0 AND state IN ('等待','传输中','退避') ORDER BY id",gen):
            Cmd("SELECT * FROM mirror_queue ORDER BY id DESC");
        using var r=q.ExecuteReader();
        var rows=new List<MirrorJob>();
        while(r.Read()){
            var state=r.GetString(7);
            var stale=gen!=r.GetInt64(4)&&state is "等待" or "传输中" or "退避";
            var offer=JsonSerializer.Deserialize<MirrorOffer>(r.GetString(5))??throw new InvalidDataException("镜像记录损坏。");
            rows.Add(new(r.GetInt64(0),offer,r.GetBoolean(6),stale?"已失效":state,stale?"已停止，请重新核准。":r.GetString(8),
                r.GetInt64(9),r.GetInt64(10),r.GetInt32(11),
                stale||r.GetInt64(12)==0?null:DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(12)),r.GetInt64(13)));
        }
        return rows.ToArray();
    }
    Uri MirrorUri(SourceRoute route){
        if(!route.Attachment||!ValidOrigin(route,route.Show,route.Season,route.Episode))
            throw new InvalidOperationException("当前选集缺少有效附件，或来源已变化。");
        var item=FeedObservations().Single(x=>x.Source==route.Source&&x.Show==route.Show&&x.Season==route.Season&&x.Episode==route.Episode);
        if(!FeedMonitor.IsDirectMp4(item.Mp4))throw new InvalidOperationException("不是可核对的 MP4 附件。");
        return new(item.Mp4);
    }
    DiscoveryEpisode MirrorGap(SourceRoute route){
        var rows=CurrentGaps(DateTimeOffset.UtcNow).Where(g=>g.Id==route.Show&&g.Season==route.Season&&g.Episode==route.Episode).ToArray();
        if(rows.Length!=1)throw new InvalidOperationException("需有唯一可信的缺集记录，并开启离线接收。");
        return rows[0];
    }
    Uri CheckMirror(MirrorOffer offer,bool bind,long? own=null){
        var g=offer.Gap;
        var r=offer.Route;
        if(Control()!=("simulation",offer.Generation)||!CanRunScope("preparation",r.Show)||
            offer.Review!=ReviewEpoch(g.Id,g.Season,g.Episode)||offer.PermissionRevision!=MirrorRevision(g.Id)||
            g!=MirrorGap(r)||offer.Ticket!=CheckArrival(g)||!ArrivalFresh(offer.Ticket))
            throw new InvalidOperationException("代次、档案、缺集或准备权限已变化。");
        if(offer.FullRevision is {} revision&&(bind||FullRevision(g.Id)!=revision||!FullCompletion(g.Id)||IsShowRemoved(g.Id)))
            throw new InvalidOperationException("整部补全范围已撤销或变更。");
        if(bind&&(offer.UploadRevision!=MirrorUploadRevision(r.Show)||!Dispatch().Upload||!CanRunScope("upload",r.Show)||!Shows().Any(x=>x.Id==r.Show&&x.Upload)))
            throw new InvalidOperationException("该番未允许模拟投稿，或投稿暂停。");
        if(MirrorPending(r.Show,r.Season,r.Episode,own)||
           Inbox().Any(x=>x.Status is "等待" or "复检"&&x.Gap.Id==g.Id&&x.Gap.Season==g.Season&&x.Gap.Episode==g.Episode)||
           Intakes().Any(x=>x.Show==g.Id&&x.Season==g.Season&&x.Episode==g.Episode))
            throw new InvalidOperationException("同集已在传输、投递或处理队列中。");
        return MirrorUri(r);
    }
    static async Task<string> MirrorHash(FileStream stream,CancellationToken token,Action? guard=null){
        if(guard==null)return Convert.ToHexString(await SHA256.HashDataAsync(stream,token).ConfigureAwait(false));
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer=new byte[262144];
        long last=0;
        while(true){
            if(Environment.TickCount64-last>=750){guard();last=Environment.TickCount64;}
            int n=await stream.ReadAsync(buffer,token).ConfigureAwait(false);
            if(n==0)return Convert.ToHexString(digest.GetHashAndReset());
            digest.AppendData(buffer,0,n);
        }
    }
    static void CheckPair(string file,string tail){
        if(string.Equals(file,tail,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("正片和尾段不能是同一文件。");
    }
    public Task<MirrorOffer> PreviewMirror(SourceRoute route,string file,string tail,CancellationToken token=default)=>
        PreviewMirrorCore(route,file,tail,token,null);
    async Task<MirrorOffer> PreviewMirrorCore(SourceRoute route,string file,string tail,CancellationToken token,string? pinnedTail){
        token.ThrowIfCancellationRequested();
        InitMirrors();
        var rev=MirrorRevision(route.Show);
        var uploadRev=MirrorUploadRevision(route.Show);
        var review=ReviewEpoch(route.Show,route.Season,route.Episode);
        var gap=MirrorGap(route);var ticket=CheckArrival(gap);
        MirrorUri(route);
        if(ConfiguredEncoder() is not {} encoder||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置 FFmpeg 及 ffprobe。");
        file=CheckedShelfFile(file);tail=CheckedShelfFile(tail);CheckPair(file,tail);
        MediaEngine.ValidateOutput(file,tail,Path.Combine(Path.GetDirectoryName(db.DataSource)!,"offline-intake",Guid.NewGuid().ToString("N"),"source.mp4"));
        using var a=File.OpenRead(file);using var b=File.OpenRead(tail);
        if(a.Length is <=0 or >MaxFeedBytes||!AutoTailSettings.AllowedSize(b))throw new InvalidDataException("文件为空或超过限制（正片及自动拼接片尾 16 GiB，普通片尾 1 GiB）。");
        await MediaEngine.CheckSourceIdentity(file,token);
        var offer=new MirrorOffer(route,gap,ticket.Generation,file,tail,await MirrorHash(a,token),pinnedTail??await MirrorHash(b,token),a.Length,ticket){Review=review,PermissionRevision=rev,UploadRevision=uploadRev};
        CheckMirror(offer,false);
        return offer;
    }
    public long QueueMirror(MirrorOffer offer,bool bind){
        if(offer.Route.BatchPolicy!=null||offer.FullRevision!=null)throw new InvalidOperationException("批量预检不能拆成单项入队。");
        InitMirrors();
        return Atomic(()=>InsertMirror(offer,bind));
    }
    long InsertMirror(MirrorOffer offer,bool bind){
        CheckPair(CheckedShelfFile(offer.File),CheckedShelfFile(offer.Tail));
        if(offer.Bytes is <=0 or >MaxFeedBytes||offer.Digest.Length!=64||offer.TailDigest.Length!=64||
            !offer.Digest.All(Uri.IsHexDigit)||!offer.TailDigest.All(Uri.IsHexDigit))
            throw new InvalidDataException("镜像预检凭据不完整。");
            CheckMirror(offer,bind);
            var g=offer.Gap;
            Exec("""
                INSERT INTO mirror_queue(show_id,season,episode,generation,offer,bind,state,note)
                VALUES($0,$1,$2,$3,$4,$5,'等待','等待离线 Worker 核验镜像')
                """,g.Id,g.Season,g.Episode,offer.Generation,JsonSerializer.Serialize(offer),bind);
            using var q=Cmd("SELECT last_insert_rowid()");var id=(long)q.ExecuteScalar()!;
            Event("MIRROR_QUEUE",$"#{id} · {offer.Route.Source} / {g.Id} S{g.Season}E{g.Episode} · 模拟绑定={bind}");
            return id;
    }
    public bool CancelMirror(long id){
        if(!MigrationTable("mirror_queue"))return false;
        return Atomic(()=>{
            using var q=Cmd("""
                UPDATE mirror_queue SET state='已撤销',note='已撤销，保留本机断点。',due=0,owner=''
                WHERE id=$0 AND generation=$1 AND state IN ('等待','传输中','退避')
                """,id,Control().Generation);
            if(q.ExecuteNonQuery()!=1)return false;
            Event("MIRROR_CANCEL","#"+id);return true;
        });
    }
    public bool RetryMirror(long id,long generation)=>Atomic(()=>{
        if(Control()!=("simulation",generation)||ReadMirrors(id).SingleOrDefault() is not {State:"退避"} job)return false;
        CheckMirror(job.Offer,job.Bind,id);
        Exec("UPDATE mirror_queue SET state='等待',note='已请求重新核验。',due=0 WHERE id=$0",id);
        Event("MIRROR_RETRY","#"+id);return true;
    });
    // Only invoked after the worker has obtained its single-instance lease.
    public void RecoverMirrors(long generation){
        if(!MigrationTable("mirror_queue"))return;
        Atomic(()=>{
            if(Control().Generation!=generation)return false;
            Exec("UPDATE mirror_queue SET state='已失效',note='请重新核准。',due=0,owner='' WHERE generation<>$0 AND state IN ('等待','退避','传输中')",generation);
            Exec("UPDATE mirror_queue SET state='等待',note='进程已重启，将复验原件及断点。',owner='' WHERE state='传输中' AND generation=$0",generation);
            return true;
        });
    }
    sealed class InlineMirrorProgress(Action<long> report):IProgress<long>{
        public void Report(long bytes)=>report(bytes);
    }
    public async Task<bool> ProcessMirror(CancellationToken token,long generation){
        token.ThrowIfCancellationRequested();
        if(!MigrationTable("mirror_queue"))return false;
        using var q=Cmd("""
            SELECT 1 FROM mirror_queue WHERE generation=$0 AND state IN ('等待','退避') AND due<=$1 LIMIT 1
            """,generation,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if(q.ExecuteScalar()==null)return false;
        var owner=Guid.NewGuid().ToString("N");
        var job=Atomic<MirrorJob?>(()=>{
            var selection=Dispatch();
            if(Control()!=("simulation",generation)||!selection.Receive)return null;
            var next=InOrder(MirrorPlan(selection,DateTimeOffset.UtcNow).Where(x=>x.Reason=="可领取"),selection.Priority).FirstOrDefault();
            if(next==null)return null;
            long id=next.TaskId;
            var row=ReadMirrors(id).Single();
            Exec("UPDATE mirror_queue SET state='传输中',owner=$0,due=0,note='正在核验本机镜像及尾段。' WHERE id=$1",owner,id);
            return row;
        });
        if(job==null)return false;
        var offer=job.Offer;
        var g=offer.Gap;
        void ConfirmOwner(){
            token.ThrowIfCancellationRequested();
            using var cmd=Cmd("SELECT 1 FROM mirror_queue WHERE id=$0 AND owner=$1 AND state='传输中'",job.Id,owner);
            if(cmd.ExecuteScalar()==null)throw new InvalidOperationException("任务已撤销或被接管。");
        }
        void Confirm(){ConfirmOwner();CheckMirror(offer,job.Bind,job.Id);}
        try{
            var uri=CheckMirror(offer,job.Bind,job.Id);
            var encoder=ConfiguredEncoder();
            if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请先配置 FFmpeg。");
            var tools=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
            var file=CheckedShelfFile(offer.File);var tail=CheckedShelfFile(offer.Tail);
            CheckPair(file,tail);
            using var input=File.OpenRead(file);using var ending=File.OpenRead(tail);
        if(input.Length!=offer.Bytes||!AutoTailSettings.AllowedSize(ending)||
               await MirrorHash(input,token,Confirm)!=offer.Digest||await MirrorHash(ending,token,Confirm)!=offer.TailDigest)
                throw new InvalidDataException("正片或尾段已变化。");
            await MediaEngine.CheckSourceIdentity(file,token);
            Confirm();
            long last=0;
            var progress=new InlineMirrorProgress(n=>{
                if(Environment.TickCount64-last<500&&n<offer.Bytes)return;
                last=Environment.TickCount64;
                Exec("UPDATE mirror_queue SET received=$0,note='本机传输 · 完成后复验指纹和轨道。' WHERE id=$1 AND owner=$2",n,job.Id,owner);
            });
            var request=new FeedDownloadRequest(g.Id,g.Season,g.Episode,uri,true,generation,offer.Digest,offer.Bytes);
            var result=await DownloadFeedCore(request,new MirrorTransport(uri,file,offer.Digest,offer.Bytes),
                tools.Probe,token,progress,offer,Confirm);
            Confirm();
            using var verified=File.OpenRead(CheckedShelfFile(result.Path));
            if(verified.Length!=offer.Bytes||await MirrorHash(verified,token,Confirm)!=offer.Digest)
                throw new InvalidDataException("交接前指纹不符。");
            await MediaEngine.CheckSourceIdentity(result.Path,token);
            Confirm();
            CommitIntake(g,result.Path,tail,job.Bind,generation,offer.Digest,offer.TailDigest,ticket:offer.Ticket,mirror:job.Id,beforeInsert:Confirm,onInsert:intake=>{
                ConfirmOwner();
                MirrorUri(offer.Route);
                InitRouteProof();
                Exec("INSERT INTO shelf_receipt(inbox,route,intake) VALUES($0,$1,$2)",-intake,JsonSerializer.Serialize(offer.Route),intake);
                Exec("""
                    UPDATE mirror_queue SET state='已交接',intake=$0,received=$1,resumed=$2,note='指纹及轨道已核验，后续见接收记录。',owner=''
                    WHERE id=$3 AND owner=$4
                    """,intake,result.Bytes,result.Resumed,job.Id,owner);
                Event("MIRROR_HANDOFF",$"#{job.Id} → #{intake} · {result.Bytes} 字节 · 复用 {result.Resumed}");
            });
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or ArgumentException or OperationCanceledException or TimeoutException or JsonException or HttpRequestException or FormatException or KeyNotFoundException or OverflowException
            or Microsoft.Data.Sqlite.SqliteException or System.ComponentModel.Win32Exception or NotSupportedException){
            var interrupted=e is OperationCanceledException&&token.IsCancellationRequested;
            var paused=e is InvalidOperationException&&MirrorPaused(job,Pauses(),FeedPauses());
            var failed=job.Failures+(interrupted||paused?0:1);
            var again=failed<=4&&e is IOException or TimeoutException or OperationCanceledException or Microsoft.Data.Sqlite.SqliteException;
            var stale=Control()!=("simulation",generation);
            var state=stale?"已失效":interrupted||paused?"等待":again?"退避":"待复核";
            var due=state=="退避"?DateTimeOffset.UtcNow.AddSeconds(30<<(failed-1)).ToUnixTimeMilliseconds():0;
            var note=state switch{
                "等待"=>paused?"已暂停，恢复后将复验断点。":"进程中断，将复验断点。","已失效"=>"运行代次已结束，请重新核准。",
                "退避"=>"本机文件、磁盘或探测暂不可用，稍后重试。",
                _ when e is InvalidDataException or JsonException=>"文件、断点或媒体格式校验失败，保留现场，请复核。",
                _ when e is InvalidOperationException=>"来源、缺集、权限或接收条件已变化，请重新核准。",
                _=>"无法继续传输，请检查文件、空间和媒体工具。"
            };
            Exec("""
                UPDATE mirror_queue SET state=$0,note=$1,failures=$2,due=$3,owner=''
                WHERE id=$4 AND owner=$5 AND state='传输中'
                """,state,note,failed,due,job.Id,owner);
            if(interrupted)throw;
        }
        return true;
    }
}
