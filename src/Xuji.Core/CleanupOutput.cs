namespace Xuji.Core;

// This workflow knows no directory picker or user supplied path. Only the
// built-in test bars produced here can acquire an output registration.
public sealed partial class Store {
    sealed record FixtureFiles(string Source,string Tail,string Output,string Held);

    FixtureFiles FixturePaths(string folder,string? newRoot=null){
        if(!Guid.TryParseExact(folder,"N",out var key)||key.ToString("N")!=folder)
            throw new InvalidDataException("样片目录标识异常。");
        var data=Path.GetDirectoryName(db.DataSource)!;
        if(!string.Equals(db.DataSource,RuntimePaths.Database,StringComparison.OrdinalIgnoreCase)&&
            !(Path.GetFileName(db.DataSource)=="offline.db"&&Path.GetFileName(data).StartsWith("xuji-hold-",StringComparison.Ordinal)&&
              data.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetTempPath())+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("仅限专属自制样片库。");
        if(new DriveInfo(Path.GetPathRoot(data)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("仅限本机固定磁盘。");
        var root=Path.Combine(newRoot??SavedMediaWorkRoot("fixture",folder),"media-tests",folder);
        var paths=new FixtureFiles(Path.Combine(root,"source","正片.mp4"),Path.Combine(root,"source","尾段.mp4"),
            Path.Combine(root,"output","测试番 S1 第01集.mp4"),Path.Combine(root,"output","xuji-output.held"));
        foreach(var path in new[]{paths.Source,paths.Tail,paths.Output,paths.Held})MediaEngine.RejectLinks(path);
        return paths;
    }

    void InitFixtureOutputs()=>Exec("""
        CREATE TABLE IF NOT EXISTS fixture_outputs(
            job INTEGER PRIMARY KEY REFERENCES render_jobs(id),folder TEXT NOT NULL UNIQUE,source_hash TEXT NOT NULL,tail_hash TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS fixture_output_moves(
            id INTEGER PRIMARY KEY AUTOINCREMENT,job INTEGER NOT NULL,stamp TEXT NOT NULL,
            src TEXT NOT NULL,dst TEXT NOT NULL,size INTEGER NOT NULL,hash TEXT NOT NULL,
            reason TEXT NOT NULL,result TEXT NOT NULL);
        """);

    public async Task<long> GenerateFixtureOutput(string ffmpeg,string probe,CancellationToken token=default){
        var generation=Control().Generation;
        var folder=Guid.NewGuid().ToString("N");
        var work=NewMediaWorkRoot;
        var files=FixturePaths(folder,work);
        void Guard(){
            token.ThrowIfCancellationRequested();
            if(Control().Generation!=generation)throw new OperationCanceledException();
        }
        Guard();
        Directory.CreateDirectory(Path.GetDirectoryName(files.Source)!);
        string[] codec=GetRenderPreferences().Route==RenderRoute.Nvenc?NvencPipeline.Encode(21):["-c:v","libx264","-threads:v","2"];
        foreach(var target in new[]{files.Source,files.Tail}){
            Guard();
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i",
                target==files.Source?"testsrc2=size=320x180:rate=24":"smptebars=size=320x180:rate=24","-f","lavfi","-i",
                target==files.Source?"sine=frequency=440:sample_rate=48000":"sine=frequency=660:sample_rate=48000",
                "-af","volume=0.15","-t","1",..codec,"-pix_fmt","yuv420p","-c:a","aac",target],token);
        }
        Guard();
        var show=EnsureMediaFixture();
        var id=EnqueueRender(show,files.Source,files.Tail,files.Output,ffmpeg,probe);
        return Atomic(()=>{
            Guard();
            var job=RenderJobs().Single(x=>x.Id==id);
            InitFixtureOutputs();
            SaveMediaWorkRoot("fixture",folder,work);
            Exec("INSERT INTO fixture_outputs VALUES($0,$1,$2,$3)",id,folder,job.SourceHash,job.TailHash);
            Event("GENERATED_SAMPLE",id.ToString());
            return id;
        });
    }

    long LastFixtureMove(long id){
        using var q=Cmd("SELECT COALESCE(MAX(id),0) FROM fixture_output_moves WHERE job=$0",id);
        return (long)q.ExecuteScalar()!;
    }

    (RenderJob Job,FixtureFiles Files,CleanupItem Row) InspectFixture(long id){
        var job=RenderJobs().Single(x=>x.Id==id);
        string folder;
        using(var q=Cmd("SELECT folder,source_hash,tail_hash FROM fixture_outputs WHERE job=$0",id))
        using(var r=q.ExecuteReader()){
            if(!r.Read()||r.GetString(1)!=job.SourceHash||r.GetString(2)!=job.TailHash)
                throw new InvalidOperationException("自制样片来源凭据不匹配。");
            folder=r.GetString(0);
        }
        var files=FixturePaths(folder);
        if(job.Show!="__xuji_media_fixture__"||job.Source!=files.Source||job.Tail!=files.Tail||job.Output!=files.Output)
            throw new InvalidOperationException("任务路径不是已登记的专属自制样片。");
        if(job.State!="completed")throw new InvalidOperationException("成片未完成，已保护。");
        var digest=EvidenceFor(job).OutputHash;
        var held=File.Exists(files.Held);
        var path=held?files.Held:files.Output;
        if(Path.Exists(held?files.Output:files.Held))throw new InvalidOperationException("原位或目标存在冲突。");
        var f=new FileInfo(path);
        if(!f.Exists||f.Length is <=0 or >16*1024*1024||MediaEngine.Hash(path)!=digest)
            throw new InvalidOperationException("文件缺失、大小或指纹变化。");
        if(held){
            using var q=Cmd("""
                SELECT 1 FROM fixture_output_moves WHERE job=$0 AND src=$1 AND dst=$2 AND size=$3 AND hash=$4
                  AND result IN ('待复核','已隔离') LIMIT 1
                """,id,files.Output,files.Held,f.Length,digest);
            if(q.ExecuteScalar()==null)throw new InvalidOperationException("缺少隔离存根，不移动未知文件。");
        }
        return (job,files,new CleanupItem("render:"+id,$"自制成片 #{id}",path,f.Length,f.LastWriteTimeUtc.Ticks,digest,
            held?"原位空闲，隔离指纹一致":"核对业务证据",held?"已隔离":"保护",false,held){
                RenderId=id,MoveVersion=LastFixtureMove(id),Generation=Control().Generation});
    }

    string CheckFixtureProof(RenderJob job,Store platform,Delivery d,CollectionSnapshot snapshot,CollectionSnapshot? before){
        var now=DateTimeOffset.UtcNow;
        bool Same(string path)=>string.Equals(path,job.Output,StringComparison.OrdinalIgnoreCase);
        void Require(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        var proof=EvidenceFor(job);
        Require(!RenderLocked(job.Id)&&!IsReviewBlocked(job.Show,d.Season,d.Episode)&&!IsShowRemoved(job.Show),"任务锁定、剔除或已移出。");
        Require(!RenderJobs().Any(x=>Same(x.Source)||Same(x.Tail))&&
            !Intakes().Any(x=>Same(x.Source)||Same(x.Tail)||Same(x.Local))&&
            !Inbox().Any(x=>Same(x.Tail)||Same(x.ExpectedPath)),"有其他任务正在引用这份文件。");
        Require(!RevisionRows().Any(x=>x.State is not ("已取消" or "已撤销" or "需重新预览")&&
            (x.Target.Old.Attempt==d.Attempt||x.Proof is {} p&&(Same(p.File)||p.Digest==proof.OutputHash))),"修订或补档所需，保留。");
        Require(!PendingReceipts().Any(x=>x.Show==job.Show&&x.Season==d.Season&&x.Episode==d.Episode),"存在未核实受理。");
        var review=ReviewHistory().LastOrDefault(x=>!x.Archived&&x.Evidence.Receipt.Attempt==d.Attempt);
        Require(review==null||review.Evidence.State==0&&!ReviewPolicy.Traffic(review.Evidence)&&!ReviewPolicy.RequiresManual(review.Evidence),"审核、流量或补档仍待复核。");
        var submissions=Submissions().Where(x=>x.Show==job.Show&&x.Season==d.Season&&x.Episode==d.Episode).ToArray();
        Require(submissions.Length==1&&submissions[0].Account==SampleAccount&&submissions[0].Attempt==d.Attempt,"同集提交记录不唯一或未确认。");
        var row=submissions[0];
        var actual=platform.ReadFixtureReceipt(SampleAccount,d.Attempt);
        using(var q=Cmd("SELECT accepted_at FROM offline_submissions WHERE attempt=$0",row.Attempt))
            Require(actual!=null&&OfflineSubmissionFlow.IsExactReceipt(actual,row.Account,row.Attempt,SubmissionIntentAt(row.Attempt),now)&&
                actual.Completed.ToUniversalTime().ToString("O")==q.ExecuteScalar() as string,"独立模拟库与回执时间不符。");
        Require(Transfers().SingleOrDefault(x=>x.RenderId==job.Id) is {State:"已传完"} t&&t.Bytes==t.Total&&t.Total==new FileInfo(job.Output).Length,"传输未完成或长度不符。");
        Require(!WorkerBusy(Control().Generation,now.ToUnixTimeMilliseconds()),"仍有租约或活跃传输。");
        Require(job.SourceHash==MediaEngine.Hash(job.Source)&&job.TailHash==MediaEngine.Hash(job.Tail),"自制正片或尾段已变化。");
        using(var q=Cmd("SELECT stamp FROM render_completion WHERE job=$0 AND version=$1",job.Id,TimelineRecipe.Short.Version()))
            Require(q.ExecuteScalar() as string==CompletionStamp(job),"成片来源或配方版本不符。");
        var binding=DeliveryProof(job,d.Season,d.Episode,d.Hash);
        using(var q=Cmd("SELECT fingerprint FROM sample_delivery_proof WHERE render_id=$0",job.Id))
            Require(q.ExecuteScalar() as string==binding,"缺少交付来源凭据。");
        var audit=SeasonAudits().SingleOrDefault(x=>x.Show==job.Show&&x.Season==d.Season);
        Require(audit is {Status:"全序一致",Failures:0,Pending:0,Checked:{} at}&&at<=now&&now-at<=TimeSpan.FromMinutes(40)&&
            audit.Published==snapshot.MemberCount&&audit.Members==snapshot.MemberCount,"请先完成全季复核：无在审、已入集且全序一致。");
        var plan=CollectionReview.Analyze(snapshot,now);
        Require(plan.Verified&&plan.Order.SequenceEqual(snapshot.Members)&&snapshot.Archives.All(x=>x.State=="public")&&
            snapshot.Archives.Count(x=>x==new ArchiveItem(row.Aid,row.Bvid,d.Episode,"public"))==1&&row.Version==proof.OutputHash,"未确认唯一公开及当前合集全序。");
        if(before!=null&&CleanupPolicy.Protect(d,row,before,snapshot,now,proof.OutputHash,false) is {} why)
            throw new InvalidOperationException(why);
        return $"S{d.Season} 第 {d.Episode} 集 · {row.Bvid} · 回读一致、唯一公开、全序复核 {audit!.Last}";
    }

    public CleanupItem[] GeneratedOutputs(){
        if(!MigrationTable("fixture_outputs"))return [];
        var ids=new List<long>();
        using(var q=Cmd("SELECT job FROM fixture_outputs ORDER BY job DESC"))
        using(var r=q.ExecuteReader())while(r.Read())ids.Add(r.GetInt64(0));
        return ids.Select(id=>{
            var item=new CleanupItem("render:"+id,$"自制成片 #{id}","",0,0,"","任务待核","保护",false,false);
            try{
                var (job,files,row)=InspectFixture(id);
                item=row;
                if(row.CanRestore)return row;
                if(!Deliveries().Any(x=>x.RenderId==id&&x.State=="回读一致"))
                    throw new InvalidOperationException("尚未收到同版本模拟回读，继续保留。");
                if(!File.Exists(db.DataSource+".simulated-platform.db"))
                    throw new InvalidOperationException("未找到独立模拟平台证据。");
                return SampleTransaction(id,false,(platform,d,snapshot)=>{
                    if(!RenderJobs().Contains(job))throw new InvalidOperationException("任务已变化。");
                    var reason=CheckFixtureProof(job,platform,d,snapshot,null);
                    return row with{Reason=reason,Result="可隔离",CanHold=true,Archive=snapshot};
                });
            }catch(Exception ex)when(ex is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException
                or Microsoft.Data.Sqlite.SqliteException or FormatException or ArgumentException or System.Text.Json.JsonException){
                return item with{Reason="保留："+ex.Message,CanHold=false};
            }
        }).ToArray();
    }

    public CleanupItem MoveGeneratedOutput(CleanupItem preview,bool restore){
        var id=preview.RenderId;
        if(id<=0||!(restore?preview.CanRestore:preview.CanHold&&preview.Archive!=null))
            throw new InvalidOperationException("需要重新预览并选择可操作的自制样片。");
        // Journal intent first. If the process stops immediately after rename, the
        // exact held name and digest still make the operation recoverable.
        long move=Atomic(()=>{
            var (_,paths,row)=InspectFixture(id);
            if(row!=(preview with{Archive=null,CanHold=false,Reason=row.Reason,Result=row.Result})||row.CanRestore!=restore)
                throw new InvalidOperationException("样片或交接状态变化，请重新预览。");
            Exec("""
              INSERT INTO fixture_output_moves(job,stamp,src,dst,size,hash,reason,result)
              VALUES($0,$1,$2,$3,$4,$5,$6,'待复核')
              """,id,DateTimeOffset.UtcNow.ToString("O"),row.Path,restore?paths.Output:paths.Held,row.Bytes,row.Hash,preview.Reason);
            using var q=Cmd("SELECT last_insert_rowid()");return (long)q.ExecuteScalar()!;
        });
        CleanupItem Complete(Store? platform,Delivery? d,CollectionSnapshot? snapshot){
            var (job,files,row)=InspectFixture(id);
            if(row!=(preview with{Archive=null,CanHold=false,Reason=row.Reason,Result=row.Result,MoveVersion=move}))
                throw new InvalidOperationException("确认期间样片变化。");
            if(!restore){
                var reason=CheckFixtureProof(job,platform!,d!,snapshot!,preview.Archive);
                if(reason!=preview.Reason)throw new InvalidOperationException("业务证据已变，请重新预览。");
            }
            var target=restore?files.Output:files.Held;
            CleanupSandbox.RenameFixtureOutput(row.Path,target,row.Hash);
            var final=InspectFixture(id).Row;
            if(final.Path!=target||final.Hash!=row.Hash)throw new IOException("移动结果待复核。");
            var result=restore?"已恢复":"已隔离";
            Exec("UPDATE fixture_output_moves SET result=$0 WHERE id=$1",result,move);
            Event("FIXTURE_OUTPUT_MOVE",$"#{id} {result} · {row.Bytes} B · 释放 0 B · {preview.Reason}");
            return final with{Result=result};
        }
        if(restore)return Atomic(()=>Complete(null,null,null));
        if(!File.Exists(db.DataSource+".simulated-platform.db"))throw new InvalidOperationException("缺少模拟平台，已保护。");
        return SampleTransaction(id,false,Complete);
    }
}
