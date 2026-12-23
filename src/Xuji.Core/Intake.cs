namespace Xuji.Core;
public sealed record IntakeJob(long Id,string Site,string Show,int Season,int Episode,string Source,string Tail,
    string Local,string Output,string Encoder,string Digest,string TailHash,long Size,bool Bind,string State,
    DateTimeOffset FirstSeen,DateTimeOffset Due,int Failures,string Error,long Resumed,long RenderId){
    public string First=>FirstSeen.ToLocalTime().ToString("MM-dd HH:mm:ss");
    public string Retry=>State=="retry"?Due.ToLocalTime().ToString("MM-dd HH:mm:ss"):"—";
}
public sealed partial class Store {
    void InitIntakes()=>Exec("""
      CREATE TABLE IF NOT EXISTS local_intake(
       id INTEGER PRIMARY KEY,site TEXT NOT NULL,show_id TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
       source TEXT NOT NULL,tail TEXT NOT NULL,local_file TEXT NOT NULL,output TEXT NOT NULL,encoder TEXT NOT NULL,
       digest TEXT NOT NULL,tail_hash TEXT NOT NULL,size INTEGER NOT NULL,bind INTEGER NOT NULL,state TEXT NOT NULL,
       first_seen INTEGER NOT NULL,due INTEGER NOT NULL DEFAULT 0,failures INTEGER NOT NULL DEFAULT 0,
       error TEXT NOT NULL DEFAULT '',resumed INTEGER NOT NULL DEFAULT 0,render_id INTEGER NOT NULL DEFAULT 0,
       UNIQUE(site,show_id,season,episode))
      """);
    public List<IntakeJob> Intakes(){
        InitIntakes();
        var rows=new List<IntakeJob>();
        using var cmd=Cmd("SELECT * FROM local_intake ORDER BY id");
        using var r=cmd.ExecuteReader();
        while(r.Read())rows.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),
            r.GetString(5),r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetString(10),r.GetString(11),
            r.GetInt64(12),r.GetBoolean(13),r.GetString(14),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(15)),
            DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(16)),r.GetInt32(17),r.GetString(18),r.GetInt64(19),r.GetInt64(20)));
        return rows;
    }
    static void IntakePath(string file){
        if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\")||Path.GetExtension(file).ToLowerInvariant()!=".mp4"||
           new DriveInfo(Path.GetPathRoot(file)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidDataException("仅限本机 MP4 文件");
        MediaEngine.RejectLinks(file);
    }
    bool GapStillOpen(string site,string show,int season,int episode,bool uploading=false,DiscoveryEpisode? receipt=null){
        if(IsReviewBlocked(show,season,episode))return false;
        if(receipt?.Kind==WatchKind)return !uploading&&WatchGapOpen(receipt);
        var row=Discoveries(DateTimeOffset.UtcNow,uploading).SingleOrDefault(x=>x.Site==site&&x.Id==show&&x.Season==season);
        if(row?.Status!="可信")return false;
        using var gap=Cmd("SELECT 1 FROM discovery_gap WHERE site=$0 AND id=$1 AND season=$2 AND episode=$3",site,show,season,episode);
        if(gap.ExecuteScalar()==null)return false;
        return !IntakeSubmissionGuards().Any(x=>x.Account==SampleAccount&&x.Show==show&&x.Season==season&&x.Episode==episode&&
            x.State is "accepted" or "intent" or "unknown");
    }
    public long AddIntake(DiscoveryEpisode item,string source,string tail,bool bind,long? expected=null,ArrivalTicket? ticket=null)=>
        CommitIntake(item,source,tail,bind,expected,ticket:ticket??CheckArrival(item));
    long CommitIntake(DiscoveryEpisode item,string source,string tail,bool bind,long? expected,
        string? pinnedSource=null,string? pinnedTail=null,Action<long>? onInsert=null,ArrivalTicket? ticket=null,long? watch=null,long? mirror=null,Action? beforeInsert=null,bool network=false){
        source=Path.GetFullPath(source);tail=Path.GetFullPath(tail);
        IntakePath(source);IntakePath(tail);
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))throw new InvalidOperationException("请在环境与路径指定 FFmpeg");
        var size=new FileInfo(source).Length;
        if(size==0)throw new InvalidDataException("不接收空文件");
        var hash=pinnedSource??MediaEngine.Hash(source);var ending=pinnedTail??MediaEngine.Hash(tail);
        // PollInbox checks a pinned source asynchronously, while its read handle is held.
        if(pinnedSource==null)MediaEngine.CheckSourceIdentity(source).GetAwaiter().GetResult();
        InitIntakes();InitArrivalGuards();
        return Atomic(()=>{
            if(!Dispatch().Receive)throw new InvalidOperationException("当前模式不接收新素材");
            if(expected.HasValue&&Control().Generation!=expected)throw new InvalidOperationException("停机代次已变化");
            if(MirrorPending(item.Id,item.Season,item.Episode,mirror))throw new InvalidOperationException("该集已有附件传输，请先撤销。");
            beforeInsert?.Invoke();
            var confirmed=CheckArrival(item,watch.HasValue?ticket?.Account??"":"");
            if(ticket!=null&&confirmed!=ticket)throw new InvalidOperationException("到件时档案、身份或代次已变化，请重新核实。");
            if(Inbox().Any(x=>x.Status is "等待" or "复检"&&x.Id!=watch&&x.Gap.Id==item.Id&&x.Gap.Season==item.Season&&x.Gap.Episode==item.Episode))
                throw new InvalidOperationException("本集已有收件等待，不可从其他入口重复接收。");
            var old=Intakes().SingleOrDefault(x=>x.Show==item.Id&&x.Season==item.Season&&x.Episode==item.Episode);
            if(old!=null){
                if(ArrivalHold(old) is {} hold)throw new InvalidOperationException(hold);
                if(old.Site!=item.Site||old.Digest!=hash||old.TailHash!=ending||old.Bind!=bind)throw new InvalidOperationException("已有不同版本的同集任务");
                return old.Id;
            }
            if(Deliveries().Any(x=>x.Show==item.Id&&x.Season==item.Season&&x.Episode==item.Episode))
                throw new InvalidOperationException("本集已有成片绑定");
            if(!GapStillOpen(item.Site,item.Id,item.Season,item.Episode,receipt:item)||!KnownArrivalGap(item))
                throw new InvalidOperationException("缺集证据已变、已有回执、未授权或队列停止");
            var plan=PlanIntake(item,source,hash,size);
            var owner=network&&plan==null?ShelfShow(item.Id,item.Season):null;
            var (local,output)=plan!=null?(plan.Download==null?plan.Local:source,plan.Output(item.Episode)):
                IntakePaths.Create(Path.GetDirectoryName(db.DataSource)!,item.Id,item.Season,item.Episode,
                    owner==null?null:string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local);
            if(local!=source)MediaEngine.ValidateOutput(source,tail,local);
            MediaEngine.ValidateOutput(source,tail,output);
            if(plan!=null&&(Intakes().Any(x=>string.Equals(x.Output,output,StringComparison.OrdinalIgnoreCase))||
                RenderJobs().Any(x=>string.Equals(x.Output,output,StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("同名成片已有接收或渲染任务，禁止重复排队。");
            Exec("""
              INSERT INTO local_intake(site,show_id,season,episode,source,tail,local_file,output,encoder,digest,tail_hash,size,bind,state,first_seen)
              VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,'queued',$13)
              """,item.Site,item.Id,item.Season,item.Episode,source,tail,local,output,encoder,hash,ending,size,bind,item.FirstSeen.ToUnixTimeMilliseconds());
            using var c=Cmd("SELECT last_insert_rowid()");var id=(long)c.ExecuteScalar()!;
            Exec("INSERT INTO arrival_guard VALUES($0,$1)",id,System.Text.Json.JsonSerializer.Serialize(confirmed));
            if(plan!=null)FreezeIntake(id,item,plan);
            onInsert?.Invoke(id);
            Event("INTAKE_QUEUED",id+" "+item.Id+" S"+item.Season+"E"+item.Episode);
            return id;
        });
    }
    public void RetryIntake(long id){
        var failed=Intakes().SingleOrDefault(x=>x.Id==id&&x.State is "retry" or "review");
        if(failed!=null){
            if(ArrivalHold(failed) is {} hold)throw new InvalidOperationException(hold);
            IntakePath(failed.Source);
            MediaEngine.CheckSourceIdentity(failed.Source).GetAwaiter().GetResult();
        }
        InitIntakes();Atomic(()=>{
            if(failed==null||!Intakes().Contains(failed)||IsReviewBlocked(failed.Show,failed.Season,failed.Episode))
                throw new InvalidOperationException("审核已剔除或接收状态已变化，请重新核对。");
            using var c=Cmd("UPDATE local_intake SET state='queued',due=0 WHERE id=$0 AND state IN ('retry','review')",id);
            if(c.ExecuteNonQuery()!=1)throw new InvalidOperationException("仅失败或待人工核对的接收任务可以重试");
            Event("INTAKE_RETRY",id.ToString());return true;
        });
    }
    public void RecoverIntakes(){
        InitIntakes();
        Exec("UPDATE local_intake SET state='queued',error='进程中断，待核对断点' WHERE state='copying'");
    }
    bool IntakeCurrent(IntakeJob j)=>ArrivalHold(j)==null&&GapStillOpen(j.Site,j.Show,j.Season,j.Episode,receipt:ReadArrival(j.Id)?.Gap);
    bool AllowIntakeSubmission(long id){
        var j=Intakes().SingleOrDefault(x=>x.RenderId==id);
        return j==null||ArrivalHold(j)==null&&GapStillOpen(j.Site,j.Show,j.Season,j.Episode,true);
    }
    bool AllowIntakeRender(long renderId,string show){
        if(!Shows().Any(s=>s.Id==show&&s.Tracking&&s.Download))return false;
        var item=Intakes().SingleOrDefault(x=>x.RenderId==renderId);
        return item==null||IntakeCurrent(item);
    }
    public void BindReadyIntakes(long? expectedGeneration=null){
        if(expectedGeneration is {} g&&Control()!=("simulation",g))return;
        if(!Dispatch().Upload)return;
        var pending=Intakes().Where(x=>x.State=="ready"&&x.Bind).ToArray();
        if(pending.Length==0)return;
        var jobs=RenderJobs().ToDictionary(x=>x.Id);
        var bound=Deliveries().Select(x=>x.RenderId).ToHashSet();
        foreach(var item in pending){
            if(bound.Contains(item.RenderId)||!jobs.TryGetValue(item.RenderId,out var job)||job.State!="completed"||
                !AllowIntakeSubmission(item.RenderId)||!CanRunScope("upload",item.Show)||!Shows().Single(x=>x.Id==item.Show).Upload)continue;
            try{BindDelivery(job.Id,item.Season,item.Episode,expectedGeneration);}
            catch(OperationCanceledException)when(expectedGeneration!=null){return;}
            catch(InvalidOperationException){Exec("UPDATE local_intake SET bind=0,error='绑定冲突，待人工核对' WHERE id=$0 AND ($1=-1 OR EXISTS(SELECT 1 FROM control WHERE intent='simulation' AND generation=$1))",item.Id,expectedGeneration??-1);}
        }
    }
    public async Task<bool> ProcessIntake(CancellationToken ct,long? expectedGeneration=null){
        if(ct.IsCancellationRequested||expectedGeneration is {} g&&Control()!=("simulation",g))return false;
        var now=DateTimeOffset.UtcNow;
        var selection=Dispatch();
        if(!selection.Receive||!Intakes().Any(t=>t.State is "queued" or "retry"))return false;
        var planned=InOrder(IntakePlan(selection,now).Where(x=>x.Reason=="可领取"),selection.Priority).FirstOrDefault();
        if(planned==null)return false;
        var j=Intakes().Single(x=>x.Id==planned.TaskId);
        var ttl=TimeSpan.FromMinutes(2);
        var lease=TryAcquireLease("intake:"+j.Id,Guid.NewGuid().ToString("N"),now,ttl);
        if(lease==null)return false;
        // Originals are read-only. Never create, promote or resume a file beside them.
        var part=j.Local==j.Source?null:j.Local+".part";
        var claimed=j with{State="copying"};
        long resumed=0;
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(!Intakes().Contains(claimed)||Control().Generation!=lease.Generation||!Dispatch().Receive||!IntakeCurrent(j))throw new OperationCanceledException();
        }
        try{
            if(expectedGeneration is {} required&&lease.Generation!=required)return false;
            using var claim=Cmd("UPDATE local_intake SET state='copying' WHERE id=$0 AND state IN ('queued','retry') AND EXISTS(SELECT 1 FROM control WHERE intent='simulation' AND generation=$1)",j.Id,lease.Generation);
            if(claim.ExecuteNonQuery()!=1)return false;
            Guard();
            if(IntakeRoot(j)==null)
                throw new InvalidDataException("接收目录与番剧或季集不符。");
            IntakePath(j.Source);IntakePath(j.Tail);IntakePath(j.Local);
            if(part!=null)MediaEngine.RejectLinks(part);
            await MediaEngine.CheckSourceIdentity(j.Source,ct);
            Guard();
            using var src=new FileStream(j.Source,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(src.Length!=j.Size||MediaEngine.Hash(j.Tail)!=j.TailHash)throw new InvalidDataException("源或尾段已变化");
            void Heartbeat(){
                Guard();
                if(!RenewLease(lease,DateTimeOffset.UtcNow,ttl))throw new OperationCanceledException();
            }
            if(part==null){
                if(!SingleLocalMedia(src)||await MirrorHash(src,ct,Heartbeat)!=j.Digest||!SingleLocalMedia(src))
                    throw new InvalidDataException("下载原片指纹或文件身份已变化，停止交接。");
            }else if(!File.Exists(j.Local)){
                Directory.CreateDirectory(Path.GetDirectoryName(j.Local)!);
                MediaEngine.RejectLinks(part);
                using var dest=new FileStream(part,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                if(!SingleLocalMedia(dest))throw new InvalidDataException("收件断点不是独立的本机文件，停止写入。");
                resumed=dest.Length;
                if(resumed>src.Length)throw new InvalidDataException("断点长度异常");
                var a=new byte[1024*1024];var b=new byte[a.Length];
                var beat=System.Diagnostics.Stopwatch.StartNew();
                using var cache=OpenIntakeCache(j,lease.Generation);
                while(src.Position<src.Length){
                    var offset=src.Position;
                    int n=(int)Math.Min(a.Length,src.Length-offset);
                    await src.ReadExactlyAsync(a.AsMemory(0,n),ct);
                    var payload=cache?.Stage(offset,a,n,ct)??a;
                    var kept=(int)Math.Clamp(resumed-offset,0,n);
                    if(kept>0){
                        await dest.ReadExactlyAsync(b.AsMemory(0,kept),ct);
                        if(!payload.AsSpan(0,kept).SequenceEqual(b.AsSpan(0,kept)))throw new InvalidDataException("已有分片与原始内容不符");
                    }
                    if(kept<n)await dest.WriteAsync(payload.AsMemory(kept,n-kept),ct);
                    if(beat.ElapsedMilliseconds>=500){
                        Heartbeat();
                        beat.Restart();
                    }
                }
                dest.Flush(true);
            }
            Guard();
            var candidate=part==null||File.Exists(j.Local)?j.Local:part;
            if(part!=null&&MediaEngine.Hash(candidate)!=j.Digest)throw new InvalidDataException("完整指纹不符，保留临时件");
            Guard();
            var probe=Path.Combine(Path.GetDirectoryName(j.Encoder)!,"ffprobe.exe");
            var tools=new MediaEngine(j.Encoder,probe);
            using var probeTimeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            probeTimeout.CancelAfter(TimeSpan.FromSeconds(45));
            MediaInfo media,tail;
            try{
                media=await tools.Probe(candidate,probeTimeout.Token);
                Guard();
                tail=await tools.Probe(j.Tail,probeTimeout.Token);
            }catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new IOException("媒体检查超时");}

            if(!media.Audio||!tail.Audio||media.Width<2||media.Height<2)throw new InvalidDataException("媒体轨道缺失");
            await MediaEngine.CheckSourceIdentity(j.Source,ct);
            Heartbeat();
            if(part!=null&&candidate==part)Atomic(()=>{Guard();File.Move(part,j.Local,false);return true;});
            MediaEngine.ValidateOutput(j.Local,j.Tail,j.Output);
            InitRenderQueue();
            Atomic(()=>{
                Guard();
                if(IntakeRoot(j)==null)throw new InvalidDataException("接收目录归属已变化，停止交接。");
                Exec("""
                  INSERT INTO render_jobs(show_id,source,tail,output,ffmpeg,ffprobe,source_hash,tail_hash,state,generation)
                  VALUES($0,$1,$2,$3,$4,$5,$6,$7,'queued',0)
                  """,j.Show,j.Local,j.Tail,j.Output,j.Encoder,probe,j.Digest,j.TailHash);
                using var last=Cmd("SELECT last_insert_rowid()");var renderId=(long)last.ExecuteScalar()!;
                FreezeRenderPreferences(renderId,GetRenderPreferences());
                Exec("UPDATE local_intake SET state='ready',render_id=$0,resumed=$1,error='' WHERE id=$2",renderId,resumed,j.Id);
                if(part!=null)CompleteIntakeCache(j);
                Event("INTAKE_READY",$"{j.Id} → {renderId} resumed={resumed} duration={media.Duration:F2}");
                return true;
            });
        }catch(OperationCanceledException){
            Exec("UPDATE local_intake SET state='queued',error='中断，等待恢复' WHERE id=$0 AND state='copying'",j.Id);
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception or Microsoft.Data.Sqlite.SqliteException){
            var retry=e is IOException&&j.Failures<4;
            var due=DateTimeOffset.UtcNow.AddSeconds(30<<Math.Min(j.Failures,4));
            var reason=e is InvalidDataException or AmbiguousSourceException?e.Message:e.GetType().Name;
            Exec("UPDATE local_intake SET state=$0,error=$1,due=$2,failures=failures+1 WHERE id=$3 AND state='copying'",retry?"retry":"review",reason,due.ToUnixTimeMilliseconds(),j.Id);
            Event("INTAKE_FAILED",j.Id+" "+reason);
        }finally{ReleaseLease(lease);}
        return true;
    }
}

