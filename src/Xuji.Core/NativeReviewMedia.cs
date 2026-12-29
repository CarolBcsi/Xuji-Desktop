namespace Xuji.Core;

internal sealed record ReviewMediaSource(string Source,string SourceDigest,string Output,string OutputDigest,
    IntakeJob? Intake,LocalQueueEntry? Local){
    internal NativeReview? Restart {get;init;}
}

internal static partial class NativeReviewMedia {
    internal static CutRequest CreateRevisionRequest(Store db,NativeReview row,string source,string tail,string output,
        Action? beforeSave=null){
        var preferences=LocalEpisodeRender.ForAutomatic(db.GetRenderPreferences());
        bool adaptive=preferences.Factor==RenderPreferences.Default.Factor;
        int cq=adaptive?25:RenderRoutes.NvencCq(preferences.Factor);
        return new(source,tail,output,0,null,cq){
            Revision=row,BeforeRevisionSave=beforeSave,Route=RenderRoute.Nvenc,
            Speed=preferences.Speed,AutoQuality=adaptive
        };
    }
    internal static string SourceFile(string file){
        if(!Path.IsPathFullyQualified(file))throw new InvalidDataException("请选择本机正片。");
        return ShelfFiles.Programme(Path.GetDirectoryName(file)!,Path.GetFileName(file));
    }
    internal static string OutputFolder(long uid){
        if(uid<=0)throw new InvalidDataException("未核实修订账号。");
        var folders=MediaLibraryPaths.Normalize(MediaLibraryPaths.Read());
        return Path.Combine(folders.Output,".序集工作区","审核修订",uid.ToString());
    }
    // The installed tails can live directly above both media folders. Only a
    // named, pinned review tail may share that ancestor with a managed output.
    internal static void ValidateOutput(NativeReview row,string source,string? tail,string output){
        var folder=OutputFolder(row.Uid);
        var target=Path.GetDirectoryName(output);
        if(!row.CanEdit||tail==null||Path.GetFileName(tail)!=row.Tail||
            target!=folder&&target!=Path.Combine(folder,"手动")||
            ShelfFiles.Sample(Path.GetDirectoryName(tail)!,row.Tail)!=tail||!File.Exists(tail)||
            string.Equals(Path.GetDirectoryName(tail),target,StringComparison.OrdinalIgnoreCase)||SourceFile(source)!=source)
            throw new InvalidDataException("修订片尾或受管出片目录不符。");
        MediaEngine.ValidateOutput(source,source,output);
    }
    internal static async Task<CutResult?> RenderAsync(string database,NativeReview row,CreatorDirectory directory,
        string tail,IProgress<string>? progress,CancellationToken ct,Func<bool> current){
        using var scope=MediaWorkScope.Enter(database);
        using var linked=MediaWorkScope.Link(ct);
        ct=linked.Token;
        ct.ThrowIfCancellationRequested();
        var started=DateTimeOffset.UtcNow;
        bool Active()=>current()&&directory.Pages==Math.Max(1,(directory.Videos.Length+49)/50)&&
            directory.Captured<=started&&directory.Captured>=started.AddMinutes(-40)&&
            directory.Seasons.All(s=>s.Complete&&s.Count==s.Members.Length)&&Store.AutomaticReview(row,directory);
        // A split can be entirely tail-free or use a different clip for each
        // part. NativePartRender verifies only the endings in the saved plan.
        if(!Active()||row.Split==null&&(Path.GetFileName(tail)!=row.Tail||tail!=row.Tail&&!File.Exists(tail)))return null;
        using var db=new Store(database);
        var encoder=db.ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg。");
        var folder=MediaLibraryPaths.PrepareFolder(OutputFolder(row.Uid));
        using var claim=ClaimRevision(row,folder);
        ReviewMediaSource? media;
        try{media=db.FindReviewMedia(row,ct);}
        catch(Exception e)when(CreatorFreshProof.Rejected(e)){return null;}
        if(media==null)return null;
        string output=Path.Combine(folder,$"{row.Aid}-{row.Action}-{Guid.NewGuid():N}.mp4");
        using var source=File.OpenRead(media.Source);
        // A separately authorised replacement can be backed by the original
        // submission receipt and a newly pinned source, without an old render.
        using var original=media is {Restart:not null,Output:"",OutputDigest:""}?null:File.OpenRead(media.Output);
        progress?.Report(media.Restart==null?$"正在核对第 {row.Episode} 集原片、原投稿成片及回执…":
            $"正在核对第 {row.Episode} 集恢复时确认的原片、画质和历史回执…");
        try{
            if(!await db.VerifyReviewMedia(media,encoder,ct).ConfigureAwait(false))return null;
        }catch(Exception e)when(CreatorFreshProof.Rejected(e)){return null;}
        void Confirm(){
            ct.ThrowIfCancellationRequested();
            if(!Active()||OutputFolder(row.Uid)!=folder||encoder!=db.ConfiguredEncoder()||db.FindReviewMedia(row,ct)!=media)
                throw new InvalidOperationException("修订期间账号、名单、路径或素材凭据已变化，未关联新成片。");
        }
        Confirm();
        if(row.Split is {} split&&row.Action==NativeReview.ReplacedAction){
            var parts=await NativePartRender.RenderAsync(database,row,media.Source,media.SourceDigest,split,progress,ct,Confirm)
                .ConfigureAwait(false);
            try{
                var raw=await LocalProgrammeQuality.ProbeAsync(media.Source,encoder,ct,true).ConfigureAwait(false);
                var head=await LocalProgrammeQuality.ProbeAsync(parts[0].File,encoder,ct,true).ConfigureAwait(false);
                var first=new CutResult(parts[0].File,parts[0].Sha256,head){
                    Source=media.Source,SourceWidth=raw.Width,SourceHeight=raw.Height};
                Confirm();
                db.SavePartRevision(row,first,media.SourceDigest,parts);
                return first;
            }catch{
                // Delete only this run's generated outputs after confirming no receipt was committed.
                try{
                    if(!db.NativeReviews(row.Uid).Any(r=>r.Output==parts[0].File))
                        db.DiscardUnclaimedParts(row,parts);
                }catch(Exception e)when(e is not OutOfMemoryException){
                    progress?.Report("未能核实分 P 保存状态，请核对 "+parts[0].File);
                }
                throw;
            }
        }
        // Only the automatic, whole-programme revision enters here. Manual
        // editing remains available for removing an unwanted segment locally.
        var programme=await LocalProgrammeQuality.RequireAsync(media.Source,encoder,ct).ConfigureAwait(false);
        var scan=await ProgrammeAdGuard.RequireClean(media.Source,encoder,programme,media.SourceDigest,ct,progress).ConfigureAwait(false);
        var caption=scan.Caption is "简中" or "繁中" or "简繁"?scan.Caption:media.Local?.Caption;
        Confirm();
        string tailVersion=AutoTailSettings.Read().Version;
        var selected=await AutoTailSettings.ResolveRevisionAsync(
            CreateRevisionRequest(db,row,media.Source,tail,output),encoder,ct,progress).ConfigureAwait(false);
        tail=selected.Tail;
        ValidateOutput(row,media.Source,tail,output);
        using var ending=File.OpenRead(tail);
        var tailHash=await Store.RevisionSourceDigestAsync(ending,ct).ConfigureAwait(false);
        double boundary=VideoCoverFrames.Duration(programme);
        var recipe=db.RevisionRenderRecipe(row,media,selected,encoder,tailHash,boundary);
        var destination=db.RevisionFolder(row);
        var archived=Path.Combine(destination,Path.GetFileName(output));
        if(!db.IsManagedRevisionFile(row,archived))throw new InvalidDataException("未能确定本集的修订成片目录。");
        void ConfirmRecipe(){
            Confirm();
            var currentRequest=CreateRevisionRequest(db,row,media.Source,tail,output);
            if(tailVersion!=AutoTailSettings.Read().Version||db.RevisionFolder(row)!=destination||
               recipe!=db.RevisionRenderRecipe(row,media,currentRequest,encoder,tailHash,boundary))
                throw new InvalidOperationException("修订配方、编码参数或原稿版本已变化，请重新排片。");
        }
        // This path is entered only after the same live eligibility, original
        // source, ad and caption checks as a fresh render. Hold source, tail,
        // per-AID mutex and cached bytes through the database commit.
        if(db.CachedRevisionRender(row,recipe) is {} cache){
            FileStream? cached=null;
            try{
                CutResult? reuse=null;
                try{
                    ct.ThrowIfCancellationRequested();
                    MediaEngine.RejectLinks(cache.Path);
                    cached=File.OpenRead(cache.Path);
                    if(Store.PartIsLocal(cached)&&await Store.RevisionSourceDigestAsync(cached,ct).ConfigureAwait(false)==cache.Digest){
                        var engine=new MediaEngine(encoder,Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe"));
                        var probe=await engine.Probe(cache.Path,ct).ConfigureAwait(false);
                        var tailInfo=await engine.Probe(tail,ct).ConfigureAwait(false);
                        double expected=programme.Duration+tailInfo.Duration;
                        bool Complete(double seconds)=>double.IsFinite(seconds)&&seconds>programme.Duration&&Math.Abs(seconds-expected)<=.25;
                        if(probe.StandardTracks&&probe.DisplayOk&&probe.Audio&&probe.VideoCodec=="h264"&&probe.AudioCodec=="aac"&&
                           probe.Width==(programme.Width&~1)&&probe.Height==(programme.Height&~1)&&
                           Complete(probe.Duration)&&Complete(probe.AudioLength)&&Complete(probe.VideoLength))
                            reuse=new(cache.Path,cache.Digest,probe){Source=media.Source,SourceWidth=programme.Width,SourceHeight=programme.Height};
                    }
                }catch(Exception error)when(!ct.IsCancellationRequested&&CreatorFreshProof.Rejected(error)){
                    // A missing, invalid or retired cache entry is a miss.
                }
                if(reuse!=null){
                    ConfirmRecipe();
                    db.SaveRevision(row,reuse,media.SourceDigest,caption,recipe);
                    progress?.Report("已核对同稿、原片和片尾，复用同配方修订成片。");
                    return reuse;
                }
            }finally{cached?.Dispose();}
        }
        var request=selected with{BeforeRevisionSave=ConfirmRecipe};
        var result=await VideoCoverFrames.RenderRevisionAsync(request,encoder,ct,progress,database).ConfigureAwait(false);
        return ArchiveRevision(db,row,result,output,archived,media.SourceDigest,ConfirmRecipe,progress,caption,recipe);
    }
    // Manual saves use a separate subdirectory and never register a reusable
    // automatic recipe. Both paths keep the AID lock until the receipt commits.
    internal static CutResult ArchiveRevision(Store db,NativeReview row,CutResult result,string output,string archived,
        string sourceDigest,Action confirm,IProgress<string>? progress,string? caption=null,RevisionRecipe? recipe=null){
        bool manual=recipe==null;
        string folder=OutputFolder(row.Uid);
        if(manual)folder=Path.Combine(folder,"手动");
        if(result.Output!=output||output!=Path.Combine(folder,Path.GetFileName(archived))||
           !db.RevisionFileMatches(row,archived,manual))
            throw new InvalidDataException("修订成片路径发生变化，未归档。");
        try{
            confirm();
            // Cut and verify under the workspace lock, then publish exactly
            // this file beside the show's regular output. Never overwrite it.
            MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(archived)!);
            MediaEngine.RejectLinks(output);
            MediaEngine.RejectLinks(archived);
            if(!db.RevisionFileMatches(row,archived,manual))
                throw new InvalidDataException("修订成片路径发生变化，未归档。");
            using var pin=new FileStream(output,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(!Store.PartIsLocal(pin))throw new InvalidDataException("修订成片不是独立的本地文件。");
            File.Move(output,archived,false);
            using var published=File.OpenRead(archived);
            if(!Store.SameRevisionFile(pin,published))throw new InvalidDataException("归档时修订成片发生变化。");
            result=result with{Output=archived};
            confirm();
            db.SaveRevision(row,result,sourceDigest,caption,recipe,output);
            return result;
        }catch{
            // The generated GUID path belongs to this call only. Do not
            // remove an output if the transaction might have committed.
            try{
                if((result.Output==output&&Path.GetDirectoryName(output)==folder||
                    result.Output==archived&&db.RevisionFileMatches(row,archived,manual))&&
                   !db.NativeReviews(row.Uid).Any(r=>r.Output==result.Output)){
                    MediaEngine.RejectLinks(result.Output);
                    if(File.Exists(result.Output)&&MediaEngine.Hash(result.Output)==result.Sha256)
                        File.Delete(result.Output);
                }
            }catch(Exception error)when(error is not OutOfMemoryException){
                progress?.Report("未能确认本次成片的保存状态，已保留文件。");
            }
            throw;
        }
    }
}

public sealed partial class Store {
    internal static Task<string> RevisionSourceDigestAsync(FileStream source,CancellationToken ct)=>MirrorHash(source,ct);

    // A later rejection refers to the first revision, not to the short cut.
    // Trace the archived original for this exact account, title and episode.
    internal bool ReviewMatchesLocal(NativeReview row,NativePost post,string source,string sourceHash,string outputHash){
        if(post.Uid!=row.Uid||post.Collection!=row.Collection||post.Episode!=row.Episode||
           post.Title!=row.Title||post.Aid!=row.Aid||post.Bvid!=row.Bvid)return false;
        if(post.Sha256==outputHash)return true;
        var prior=NativeReviews(row.Uid);
        if(OriginalEdits(row) is not {} edits)return false;
        var history=PreviousForCleanup(row.Uid).Where(p=>p.Collection==row.Collection&&
            p.Episode==row.Episode).ToDictionary(p=>p.Aid);
        var link=row.Replaces;
        while(post.Sha256!=outputHash){
            // A final submission deliberately shares a digest with the second
            // extension. Only the accepted predecessor link can disambiguate it.
            if(PreviousRevision(post,link,edits,prior,history) is not (var previous,var old)||
               previous.Input?.File!=source||previous.Input.Digest!=sourceHash)return false;
            post=old;link=previous.Replaces;
        }
        return true;
    }
    internal ReviewMediaSource? FindReviewMedia(NativeReview row,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!row.CanEdit||row.Output!=""||row.Digest!=""||!NativeReviews(row.Uid).Contains(row))return null;
        if(row.ManualSource!=null)return CanRenderSeriesRevision(row)?RestartMedia(row,ct):null;
        if(row.SeriesRound is {} series)return CanRenderSeriesRevision(row)?
            new(series.Source,series.SourceHash,"","",null,null){Restart=row}:null;
        if(row.RestartAid>0||row.Reviewed!=null)return RestartMedia(row,ct);
        var owners=Shows().ToArray();
        if(owners.Where(s=>s.Season==row.Collection.ToString()).ToArray() is not [var owner])return null;
        if(Intakes().Any(j=>j.Show==owner.Id&&j.Episode==row.Episode)){
            if(ReviewSource(row) is not {} job)return null;
            var rendered=DeskClipIdentity(job.Show,job.Season,job.Episode,job.Id,true);
            return new(job.Local,job.Digest,job.Output,rendered.Hash,job,null);
        }
        if(!MediaLibraryPaths.Enabled||ExistingOrder.Episode(row.Title)!=row.Episode||
           NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} post||
           post.Bvid!=row.Bvid||post.Title!=row.Title||post.Collection!=row.Collection||post.Episode!=row.Episode||
           BangumiFor(owner.Id) is not {} subject||!NativeAutoSlot.PreparationOwners(this,row.Uid).Contains((owner.Id,subject,owner.Season))||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)return null;
        int season=LocalOrdinal(owner,entry);
        if(season<=0||IsReviewBlocked(owner.Id,season,row.Episode)||!ReceptionRule(owner.Id,season).Includes(row.Episode))return null;
        var folders=MediaLibraryPaths.Read();
        var raw=LocalEpisodeIndex.Read(folders.Download,owners,ct).SingleOrDefault(f=>f.Show==owner.Id&&f.Episode==row.Episode);
        if(raw==null)return null;
        var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
        var historic=HistoricalEdits(row.Uid,true,row.Aid).SingleOrDefault(h=>h.Target.Traffic!=null&&
            h.Target.Original.Aid==row.Aid&&h.Target.Original.Bvid==row.Bvid&&h.SubmittedTitle==row.Title&&
            h.Target.Collection==row.Collection&&h.Target.ShowId==owner.Id&&h.Target.Season==season&&
            h.Target.Subject==subject&&h.Target.Episode==row.Episode);
        var traffic=historic?.Target.Traffic;
        var output=traffic?.OutputPath(folders.Output,UniqueRevisionTitle(owner,owners),row.Episode)??
            MediaLibraryPaths.EpisodePath(folders.Output,name,row.Episode);
        if(LocalEpisodeRender.Read(raw.Path,output,out _,traffic) is not {} evidence||
           historic!=null&&(historic.Output!=output||historic.Digest!=evidence.OutputHash||
              historic.Input.File!=raw.Path||historic.Input.Digest!=evidence.SourceHash)||
           !ReviewMatchesLocal(row,post,raw.Path,evidence.SourceHash,evidence.OutputHash))return null;
        var mark=LibraryCaption(raw,owner,season,subject,evidence.SourceHash);
        if(!CanWatch(mark)||!CaptionAllowed(owner.Id,season,mark))return null;
        var local=new LocalQueueEntry(raw,subject,season,row.Collection,owner.Site,output,row.Title,"修订",mark.Language){Traffic=traffic};
        return new(raw.Path,evidence.SourceHash,output,evidence.OutputHash,null,local);
    }
    internal async Task<bool> VerifyReviewMedia(ReviewMediaSource media,string encoder,CancellationToken ct){
        if(media.Restart is {ManualSource:not null} manual)
            return CanRenderSeriesRevision(manual)&&await VerifyRestartAsync(manual,media,encoder,ct).ConfigureAwait(false);
        if(media.Restart is {SeriesRound:{} series} retry){
            if(encoder!=ConfiguredEncoder()||!CanRenderSeriesRevision(retry)||media.Source!=series.Source||
               media.SourceDigest!=series.SourceHash||media.Output!=""||media.OutputDigest!="")return false;
            using var pin=File.OpenRead(series.Source);
            var anchor=new SourceAnchor(series.Source,series.SourceHash,series.Digest,"","",series.Show,
                series.Season,retry.Episode,series.Subject,retry.Uid,series.SourceHash);
            return await CheckReplacementBytes(anchor,pin,encoder,ct).ConfigureAwait(false)==series.SourceHash;
        }
        if(media.Restart is {} restart)return await VerifyRestartAsync(restart,media,encoder,ct).ConfigureAwait(false);
        if(media.Intake is {} job){
            using var source=await VerifyDeskClip(job.Show,job.Season,job.Episode,job.Id,false,ct).ConfigureAwait(false);
            using var output=await VerifyDeskClip(job.Show,job.Season,job.Episode,job.Id,true,ct).ConfigureAwait(false);
            await ProgrammeQuality.RequireFileAsync(source.File,encoder,ct).ConfigureAwait(false);
            await ProgrammeQuality.RequireFileAsync(output.File,encoder,ct).ConfigureAwait(false);
            return source.File==media.Source&&source.Sha256==media.SourceDigest&&output.File==media.Output&&output.Sha256==media.OutputDigest;
        }
        if(media.Local is not {} local||local.Raw.Path!=media.Source||local.Output!=media.Output||
           LocalEpisodeRender.Read(local,out _) is not {} evidence||
           evidence.SourceHash!=media.SourceDigest||evidence.OutputHash!=media.OutputDigest)return false;
        var item=new CreatorQueueItem(0,local.Collection.ToString(),local.Name,local.Raw.Episode,local.Title,media.Output,
            "done","pending",false,false,false,false,null,true);
        return VerifyLocal(local,LocalProof(local,item,evidence),ct);
    }
}
