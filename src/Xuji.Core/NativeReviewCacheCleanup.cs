using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

public sealed record ReviewCacheSweep(int Files,long Bytes,int UnverifiedFiles,long UnverifiedBytes){
    public int Archived {get;init;}
    public int Rejected {get;init;}
}

public sealed partial class Store {
    sealed record RetiredRender(long Aid,long PublishedAid,long Cid,string Action,string File,string Digest,long Season,int Episode,string? PassedPrior,bool Rejected);
    sealed class ReviewCacheIndex {
        internal bool Ready;
        internal readonly Dictionary<string,RetiredRender> Completed=new(StringComparer.OrdinalIgnoreCase);
        internal readonly HashSet<string> Keep=new(StringComparer.OrdinalIgnoreCase);
        internal void Protect(string? path){
            if(!string.IsNullOrWhiteSpace(path))Keep.Add(path);
        }
        internal void Recipe(EpisodeSplit? split){
            Protect(split?.TailFile);
            if(split?.PartTails is {} endings)foreach(var part in endings)Protect(part.TailFile);
        }
        internal void ProtectReview(NativeReview row,bool archived){
            if(!archived)Protect(row.Output);
            Protect(row.Input?.File);
            Protect(row.ManualSource?.File);
            Protect(row.SeriesRound?.Source);
            Recipe(row.Split);
            Recipe(row.SeriesRound?.Base);
            if(row.BeforeRestart is {} prior)ProtectReview(prior,false);
        }
        internal bool Allows(RetiredRender file)=>!Keep.Contains(file.File)&&Completed.GetValueOrDefault(file.File)==file;
    }

    // Require a successful upload AND a public review for this exact version.
    // An earlier pass, an archive's disappearance, or an unreferenced render
    // alone cannot authorize removing a file. Never rewrite receipt history.
    ReviewCacheIndex ReviewCacheEvidence(long uid){
        var index=new ReviewCacheIndex();
        if(!MigrationTable("native_posts")||!MigrationTable("native_reviews")||
           !MigrationTable("native_previous")||!MigrationTable("video_cover_boundaries"))return index;
        var posts=NativePosts(uid);
        var rows=NativeReviews(uid).ToDictionary(r=>r.Aid);
        var previous=PreviousForCleanup(uid).ToDictionary(p=>p.Aid);
        var keep=ProtectedForCleanup(uid);
        int invalid=0;
        var edits=EditProofs(uid,null,null,DateTimeOffset.UtcNow,ref invalid);
        var latest=edits.GroupBy(p=>p.Review.Aid).ToDictionary(g=>g.Key,g=>g.First());
        var released=new HashSet<long>();
        void Complete(NativeReview render,long published,long cid,string? prior=null,bool rejected=false){
            if(render.Split!=null||render.PartList!=null||keep.Contains(render.Aid)||
               !ValidRevisionDigest(render.Input?.Digest)||!ValidRevisionDigest(render.Digest)||
               render.Input?.Digest==render.Digest||string.IsNullOrEmpty(render.Output))return;
            using var query=Cmd("SELECT digest,seconds FROM video_cover_boundaries WHERE output=$0",render.Output);
            using var evidence=query.ExecuteReader();
            if(!evidence.Read()||evidence.GetString(0)!=render.Digest||evidence.GetDouble(1)<=0||
               !double.IsFinite(evidence.GetDouble(1))||evidence.Read())return;
            var target=new RetiredRender(render.Aid,published,cid,render.Action,render.Output,render.Digest,render.Collection,render.Episode,prior,rejected);
            if(!index.Completed.TryAdd(render.Output,target))index.Protect(render.Output);
            if(render.Aid!=published)released.Add(render.Aid);
        }
        if(invalid==0)foreach(var post in posts){
            if(post.Aid<=0||post.Updated==default||post.Updated>DateTimeOffset.UtcNow||
               post.Stage is not ("已受理" or "已公开入集并核序" or "入集待核" or "等待排序" or "排序待核")||
               !rows.TryGetValue(post.Aid,out var row)||!ReceiptIdentityMatches(post,row)||
                row.PendingEdit!=null||row.Reason==null||
               row.Edit is {Phase:not NativeTrafficEdit.Restored}||keep.Contains(post.Aid)||
               NativeReview.TrafficAffected(0,row.Reason)||NativeReview.SubmissionForbidden(row.Reason)||
                NativeReview.SexualReason(row.Reason,true)||NativeTrafficEdit.StillProcessing(row.Reason))continue;
            bool accepted=row is {Action:NativeReview.Public,Passed:true,Output:"",Digest:""};
            // A later "under review", a missing record or an older return cannot
            // dispose of a pending edit. Only a verified new generation qualifies.
            bool rejected=!row.HadPublicReceipt&&row.Action is (NativeReview.Second or NativeReview.Stop)&&
                row.Edit==null&&row.Attempt>=1&&row.Reason.Length>0&&row.SeriesRound==null;
            if(!accepted&&!rejected)continue;
            if(latest.TryGetValue(post.Aid,out var proof)){
                // Only the last independently confirmed CID can have passed
                // this review. Traffic edits retain the short post's digest.
                var sent=proof.Review;
                if(sent.Bvid!=post.Bvid||sent.Collection!=post.Collection||sent.Episode!=post.Episode||
                   sent.SubmittedTitle!=post.Title||sent.Uid!=post.Uid)continue;
                bool normal=sent.Edit==null&&sent.Digest==post.Sha256&&row.Edit==null;
                bool restored=sent.Edit is {} edit&&row.Edit is {Phase:NativeTrafficEdit.Restored,Checked:not null} done&&
                    done.Matches(row)&&edit.Started==done.Started&&edit.BeforeCid==done.BeforeCid&&
                    done.FirstDigest==sent.Digest&&proof.Prior==post.Sha256;
                if(rejected){
                    if(normal&&!sent.HadPublicReceipt&&sent.NextAttempt==row.Attempt&&sent.Action!=row.Action&&
                       sent.Action is NativeReview.First or NativeReview.Second)
                        Complete(sent,post.Aid,proof.Receipt.Cid,null,true);
                }else if(normal||restored)Complete(sent,post.Aid,proof.Receipt.Cid,
                    sent.Passed&&sent.Attempt==0?proof.Prior:null);
            }else if(accepted&&row.Replaces is {Subject:>0,Season:>0} link&&link.OriginalAid!=post.Aid&&
                rows.TryGetValue(link.OriginalAid,out var parent)&&previous.TryGetValue(parent.Aid,out var archived)&&
                !posts.Any(p=>p.Aid==parent.Aid)&&ReceiptIdentityMatches(archived,parent)&&
                parent.PendingEdit==null&&parent.Collection==post.Collection&&parent.Episode==post.Episode&&
                parent.Bvid==link.OriginalBvid&&parent.SubmittedTitle==post.Title&&parent.Digest==post.Sha256&&
                link.Collection==post.Collection&&link.Episode==post.Episode&&
                (RefersTo(link,parent)||link.Kind==NativeTrafficEdit.Linked&&parent.CanSubmitLinked)){
                Complete(parent,post.Aid,0);
            }
        }
        foreach(var row in rows.Values)index.ProtectReview(row,released.Contains(row.Aid));
        foreach(var setting in ReadSeriesSplitSettings(uid,false))index.Recipe(setting.Recipe);
            foreach(var setting in EpisodePostingModes(uid))index.Recipe(setting.Recipe);
        foreach(var setting in PendingSeriesSettings(uid,false))index.Recipe(setting.Recipe);
        foreach(var edit in PendingHistoricalEdits(uid)){
            index.Protect(edit.Input.File);
            index.Protect(edit.Output);
        }
        void ProtectFiles(string table,string select){
            if(!MigrationTable(table))return;
            using var query=Cmd(select);
            using var reader=query.ExecuteReader();
            while(reader.Read())for(int i=0;i<reader.FieldCount;i++)
                if(!reader.IsDBNull(i))index.Protect(reader.GetString(i));
        }
        ProtectFiles("render_jobs","SELECT source,tail,output FROM render_jobs");
        ProtectFiles("local_intake","SELECT source,local_file,tail,output FROM local_intake");
        index.Ready=true;
        return index;
    }

    static bool AutomaticReviewFile(string file,out long aid,out string action){
        action="";aid=0;
        var fields=Path.GetFileNameWithoutExtension(file).Split('-');
        if(fields.Length!=3||!long.TryParse(fields[0],out aid)||aid<=0||
           fields[1] is not (NativeReview.First or NativeReview.Second or NativeReview.Repair or NativeReview.ReplacedAction)||
           !Guid.TryParseExact(fields[2],"N",out var id)||id==Guid.Empty)return false;
        action=fields[1];
        return Path.GetFileName(file)==$"{aid}-{action}-{id:N}.mp4";
    }
    static bool IsReviewTail(string file){
        var config=AutoTailSettings.Read();
        return config.Quick.Concat(config.First).Concat(config.Second).Contains(file,StringComparer.OrdinalIgnoreCase);
    }

    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern SafeFileHandle OpenReviewCacheFile(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint ReviewCacheHandlePath(SafeFileHandle handle,StringBuilder buffer,uint size,uint flags);
    [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",ExactSpelling=true)]
    static extern bool DisposeReviewCacheFile(SafeFileHandle handle,int kind,byte[] data,int size);
    static bool ReviewCacheHandleMatches(SafeFileHandle handle,string file){
        var name=new StringBuilder(32768);
        var size=ReviewCacheHandlePath(handle,name,(uint)name.Capacity,0);
        var info=new uint[13];
        return size>0&&size<name.Capacity&&name.ToString().Equals(@"\\?\"+file,StringComparison.OrdinalIgnoreCase)&&
            MirrorFileInfo(handle,info)&&info[10]==1&&(info[0]&0x440E51)==0;
    }
    static string ReviewCacheDigest(FileStream input,CancellationToken ct){
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[131072];
        int read;
        while((read=input.Read(buffer))>0){
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer,0,read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public ReviewCacheSweep SweepReviewCache(long uid,bool apply,CancellationToken ct,int limit=300,IProgress<string>? progress=null){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows()||!MainLibrary||!MediaLibraryPaths.Enabled)return new(0,0,0,0);
        var folder=NativeReviewMedia.OutputFolder(uid);
        MediaEngine.RejectLinks(folder);
        if(!Directory.Exists(folder)&&!apply)return new(0,0,0,0);
        if(apply)MediaLibraryPaths.PrepareFolder(folder);
        progress?.Report("正在核对本账号的修订回执和审核结果…");
        ReviewCacheIndex snapshot;
        Exec("BEGIN");
        try{snapshot=ReviewCacheEvidence(uid);}
        finally{Exec("ROLLBACK");}
        int files=0,unverified=0,archived=0,rejected=0;
        long bytes=0,unverifiedBytes=0;
        foreach(var file in ManagedRenderFiles(uid)){
            ct.ThrowIfCancellationRequested();
            if(!AutomaticReviewFile(file,out var aid,out var action)||!snapshot.Ready||snapshot.Keep.Contains(file))continue;
            try{
                var gate=Path.Combine(folder,$"{aid}.lock");
                MediaEngine.RejectLinks(file);
                MediaEngine.RejectLinks(gate);
                if(File.Exists(gate)||IsReviewTail(file))continue;
                var item=new FileInfo(file);
                if(item.Length<=0)continue;
                if(!snapshot.Completed.TryGetValue(file,out var proof)||proof.Aid!=aid||proof.Action!=action||proof.File!=file){
                    unverified++;unverifiedBytes+=item.Length;continue;
                }
                if(files+archived>=limit||CacheTokenUsed(uid,file,proof.PublishedAid!=proof.Aid?proof.Aid:0))continue;
                // Preview never creates a lock, modifies a database or reads
                // media bytes. The execution path uses the renderer's lock.
                using var guard=apply?new FileStream(gate,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose):null;
                // GENERIC_READ | DELETE, OPEN_EXISTING, OPEN_REPARSE_POINT.
                // Deny readers/writers while verifying and deleting by handle.
                using var handle=OpenReviewCacheFile(file,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                if(handle.IsInvalid||!ReviewCacheHandleMatches(handle,file))continue;
                using var pinned=new FileStream(handle,FileAccess.Read);
                var length=pinned.Length;
                if(length<=0||length!=item.Length)continue;
                var plan=RetentionPlan(uid,proof);
                if(!proof.Rejected&&plan==null)continue;
                if(!apply&&!proof.Rejected&&plan!.Shorter==null){archived++;continue;}
                if(apply){
                    progress?.Report($"正在校验第 {files+1} 个修订文件 · 已回收 {bytes/1048576:N0} MB");
                    if(!ReviewCacheDigest(pinned,ct).Equals(proof.Digest,StringComparison.OrdinalIgnoreCase)){
                        unverified++;unverifiedBytes+=length;continue;
                    }
                    using var retained=plan?.Shorter==null?null:PinPreviousApproval(plan,proof,ct);
                    bool move=!proof.Rejected&&retained==null;
                    if(move){
                        if(plan==null||File.Exists(plan.Keep))continue;
                        MediaLibraryPaths.PrepareFolder(Path.GetDirectoryName(plan.Keep)!);
                    }
                    // Never hold the writer lock while hashing large files.
                    // Re-read authorization inside the same transaction as
                    // disposition. A late state change always wins.
                    if(!Atomic(()=>{
                        ct.ThrowIfCancellationRequested();
                        if(!ReviewCacheEvidence(uid).Allows(proof)||NativeReviewMedia.OutputFolder(uid)!=folder||
                           CacheTokenUsed(uid,file,proof.PublishedAid!=proof.Aid?proof.Aid:0)||
                           IsReviewTail(file)||!ReviewCacheHandleMatches(handle,file))return false;
                        ct.ThrowIfCancellationRequested();
                        if(!proof.Rejected){
                            if(RetentionPlan(uid,proof)!=plan)return false;
                            if(move)return ArchiveRevision(uid,proof,plan!,handle);
                            if(retained==null||!ReviewCacheHandleMatches(retained.SafeFileHandle,plan!.Shorter!))return false;
                        }
                        return DisposeReviewCacheFile(handle,4,[1,0,0,0],4);
                    }))continue;
                    if(move){archived++;continue;}
                }
                if(proof.Rejected)rejected++;
                files++;bytes+=length;
            }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){
                // A busy renderer, open player, link or changed local path is
                // never grounds to force release or fall back to path deletion.
            }
        }
        progress?.Report(apply?$"已回收 {files} 个修订文件。":$"预计可回收 {files} 个已审核通过的修订文件，执行时将逐一校验。");
        return new(files,bytes,unverified,unverifiedBytes){Archived=archived,Rejected=rejected};
    }
}
