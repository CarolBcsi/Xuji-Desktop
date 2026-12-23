namespace Xuji.Core;

internal sealed record ReviewMediaSource(string Source,string SourceDigest,string Output,string OutputDigest,
    IntakeJob? Intake,LocalQueueEntry? Local){
    internal NativeReview? Restart {get;init;}
}

internal static class NativeReviewMedia {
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
        if(!Active()||Path.GetFileName(tail)!=row.Tail||tail!=row.Tail&&!File.Exists(tail))return null;
        using var db=new Store(database);
        var encoder=db.ConfiguredEncoder()??throw new InvalidDataException("请先配置 FFmpeg。");
        var folder=MediaLibraryPaths.PrepareFolder(OutputFolder(row.Uid));
        string gate=Path.Combine(folder,$"{row.Aid}.lock");
        MediaEngine.RejectLinks(gate);
        using var claim=new FileStream(gate,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        ReviewMediaSource? media;
        try{media=db.FindReviewMedia(row,ct);}
        catch(Exception e)when(CreatorFreshProof.Rejected(e)){return null;}
        if(media==null)return null;
        string output=Path.Combine(folder,$"{row.Aid}-{row.Action}-{Guid.NewGuid():N}.mp4");
        using var source=File.OpenRead(media.Source);
        using var original=File.OpenRead(media.Output);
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
                    if(!db.NativeReviews(row.Uid).Any(r=>r.Output==parts[0].File)){
                        var directoryName=Path.GetDirectoryName(parts[0].File)!;
                        if(Path.GetDirectoryName(directoryName)==folder&&
                            Path.GetFileName(directoryName).StartsWith($"{row.Aid}-分P-",StringComparison.Ordinal)&&
                            parts.All(p=>p.File==Path.Combine(directoryName,$"P{p.Number:D3}.mp4"))){
                            MediaEngine.RejectLinks(directoryName);
                            foreach(var p in parts){MediaEngine.RejectLinks(p.File);File.Delete(p.File);}
                            Directory.Delete(directoryName,false);
                        }
                    }
                }catch(Exception e)when(e is not OutOfMemoryException){
                    progress?.Report("未能核实分 P 保存状态，请核对 "+parts[0].File);
                }
                throw;
            }
        }
        var selected=await AutoTailSettings.ResolveRevisionAsync(
            CreateRevisionRequest(db,row,media.Source,tail,output),encoder,ct,progress).ConfigureAwait(false);
        tail=selected.Tail;
        ValidateOutput(row,media.Source,tail,output);
        using var ending=File.OpenRead(tail);
        var request=selected with{BeforeRevisionSave=Confirm};
        var result=await VideoCoverFrames.RenderRevisionAsync(request,encoder,ct,progress,database).ConfigureAwait(false);
        Confirm();
        db.SaveRevision(row,result,media.SourceDigest);
        return result;
    }
}

public sealed partial class Store {
    internal static Task<string> RevisionSourceDigestAsync(FileStream source,CancellationToken ct)=>MirrorHash(source,ct);

    // A later rejection refers to the first revision, not to the short cut.
    // Trace the archived original for this exact account, title and episode.
    bool ReviewMatchesLocal(NativeReview row,NativePost post,RenderEvidence evidence,string source){
        if(post.Sha256==evidence.OutputHash)return true;
        var prior=NativeReviews(row.Uid).Where(r=>r.Uid==row.Uid&&r.Collection==row.Collection&&
            r.Episode==row.Episode&&r.Title==row.Title&&r.Input?.File==source&&
            r.Input.Digest==evidence.SourceHash).ToLookup(r=>r.Digest);
        var history=PreviousForCleanup(row.Uid).Where(p=>p.Collection==row.Collection&&
            p.Episode==row.Episode&&p.Title==row.Title).ToDictionary(p=>p.Aid);
        var link=row.Replaces;
        while(post.Sha256!=evidence.OutputHash){
            // A final submission deliberately shares a digest with the second
            // extension. Only the accepted predecessor link can disambiguate it.
            var matches=prior[post.Sha256];
            if(link!=null)matches=matches.Where(r=>r.Aid==link.OriginalAid&&r.Bvid==link.OriginalBvid);
            if(matches.ToArray() is not [var previous]||
               !history.Remove(previous.Aid,out var old)||old.Bvid!=previous.Bvid)return false;
            post=old;link=previous.Replaces;
        }
        return true;
    }
    internal ReviewMediaSource? FindReviewMedia(NativeReview row,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        if(!row.CanEdit||row.Output!=""||row.Digest!=""||!NativeReviews(row.Uid).Contains(row))return null;
        if(row.RestartAid>0)return RestartMedia(row,ct);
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
           BangumiFor(owner.Id) is not {} subject||!NativeAutoSlot.Preview(this).Contains((owner.Id,subject,owner.Season))||
           BangumiEntries().SingleOrDefault(x=>x.Id==subject) is not {} entry)return null;
        int season=LocalOrdinal(owner,entry);
        if(season<=0||IsReviewBlocked(owner.Id,season,row.Episode)||!ReceptionRule(owner.Id,season).Includes(row.Episode))return null;
        var folders=MediaLibraryPaths.Read();
        var raw=LocalEpisodeIndex.Read(folders.Download,owners,ct).SingleOrDefault(f=>f.Show==owner.Id&&f.Episode==row.Episode);
        if(raw==null)return null;
        var name=string.IsNullOrWhiteSpace(owner.Local)?owner.Site:owner.Local;
        var output=MediaLibraryPaths.EpisodePath(folders.Output,name,row.Episode);
        if(LocalEpisodeRender.Read(raw.Path,output) is not {} evidence||!ReviewMatchesLocal(row,post,evidence,raw.Path))return null;
        var mark=LibraryCaption(raw,owner,season,subject,evidence.SourceHash);
        if(mark.Extra||mark.Language is not ("简中" or "简繁")||CreatorFreshProof.FormatTitle(row.Title,mark.Language)!=row.Title)return null;
        var local=new LocalQueueEntry(raw,subject,season,row.Collection,owner.Site,output,row.Title,"修订",mark.Language);
        return new(raw.Path,evidence.SourceHash,output,evidence.OutputHash,null,local);
    }
    internal async Task<bool> VerifyReviewMedia(ReviewMediaSource media,string encoder,CancellationToken ct){
        if(media.Restart is {} restart)return await VerifyRestartAsync(restart,media,encoder,ct).ConfigureAwait(false);
        if(media.Intake is {} job){
            using var source=await VerifyDeskClip(job.Show,job.Season,job.Episode,job.Id,false,ct).ConfigureAwait(false);
            using var output=await VerifyDeskClip(job.Show,job.Season,job.Episode,job.Id,true,ct).ConfigureAwait(false);
            await ProgrammeQuality.RequireFileAsync(source.File,encoder,ct).ConfigureAwait(false);
            await ProgrammeQuality.RequireFileAsync(output.File,encoder,ct).ConfigureAwait(false);
            return source.File==media.Source&&source.Sha256==media.SourceDigest&&output.File==media.Output&&output.Sha256==media.OutputDigest;
        }
        if(media.Local is not {} local||LocalEpisodeRender.Read(media.Source,media.Output) is not {} evidence||
           evidence.SourceHash!=media.SourceDigest||evidence.OutputHash!=media.OutputDigest)return false;
        var item=new CreatorQueueItem(0,local.Collection.ToString(),local.Name,local.Raw.Episode,local.Title,media.Output,
            "done","pending",false,false,false,false,null,true);
        return VerifyLocal(local,LocalProof(local,item,evidence),ct);
    }
}
