using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    static bool FixedRevisionPath(string path)=>path is {Length:>3}&&char.IsAsciiLetter(path[0])&&
        path[1]==':'&&path[2]=='\\'&&!path.AsSpan(2).Contains(':')&&Path.GetFullPath(path)==path&&
        new DriveInfo(path[..3]) is {DriveType:DriveType.Fixed,IsReady:true};
    // File.Exists is only a cheap filter. A false result also covers an
    // inaccessible drive or a sharing violation and cannot authorize a reset.
    static bool PossiblyMissing(NativeReview row){
        if(row is not {CanEdit:true,Output.Length:>0,Digest.Length:64,Input.Digest.Length:64,
           Edit:null,PendingEdit:null,ManualSource:null,SingleSplit:null}||
           row.Split!=null&&!row.SeriesChoice&&row.SeriesRound==null||
           !FixedRevisionPath(row.Output)||!FixedRevisionPath(row.Input.File))return false;
        return !File.Exists(row.Output)||row.Split!=null&&row.PartList!=null&&
            JsonSerializer.Deserialize<EpisodePart[]>(row.PartList) is {Length:>=2 and <=10000} parts&&
            parts.Any(p=>p!=null&&Path.GetDirectoryName(p.File)==Path.GetDirectoryName(row.Output)&&!File.Exists(p.File));
    }

    bool RevisionInFlight(NativeReview row){
        bool Found(string table,string predicate,params object[] extra){
            if(!MigrationTable(table))return false;
            using var query=Cmd($"SELECT 1 FROM {table} WHERE uid=$0 AND season=$1 AND ep=$2 AND ({predicate}) LIMIT 1",
                [row.Uid,row.Collection,row.Episode,..extra]);
            return query.ExecuteScalar()!=null;
        }
        if(Found("native_transfer_owner","1")||Found("native_part_checkpoint","1")||
           Found("native_series_resume_manifest","1")||Found("native_part_transfers","head_digest=$3",row.Digest)||
           Found("native_historical_edit","confirmed=0")||Found("native_historical_repost","confirmed=0")||
           Found("native_public_series_edit","confirmed=0"))return true;
        if(MigrationTable("native_edit_attempts")){
            // Only an earlier, independently matched CID can be excluded.
            var pending=MigrationTable("native_edit_history")?"""
                outcome='registered' OR NOT EXISTS(SELECT 1 FROM native_edit_history h
                    WHERE h.uid=native_edit_attempts.uid AND h.aid=native_edit_attempts.aid
                      AND h.season=native_edit_attempts.season AND h.ep=native_edit_attempts.ep
                      AND h.cid=native_edit_attempts.target_cid)
                """:"1";
            if(Found("native_edit_attempts",pending))return true;
        }
        return false;
    }

    (string File,string Digest)[]? MissingRevisionProof(NativeReview row){
        if(row.Input is not {Digest:{} sha} input||!ValidRevisionDigest(sha)||!ValidRevisionDigest(row.Digest)||
           !MigrationTable("video_cover_boundaries"))return null;
        using(var boundary=Cmd("SELECT seconds FROM video_cover_boundaries WHERE output=$0 AND digest=$1",row.Output,row.Digest)){
            if(boundary.ExecuteScalar() is not double span||!double.IsFinite(span)||span<=0)return null;
        }
        if(row.Split==null){
            if(row.PartList!=null||!AutomaticReviewFile(row.Output,out var aid,out var action)||aid!=row.Aid||
               action!=row.Action||!IsManagedRevisionFile(row,row.Output))return null;
            return [(row.Output,row.Digest)];
        }
        if(row is not {Action:NativeReview.ReplacedAction,Attempt:-1,PartList:{} json}||row.RestartAid!=row.Aid||
           JsonSerializer.Deserialize<EpisodePart[]>(json) is not [var first,_,..] parts||first==null||
           parts.Length>10000||first.Sha256!=row.Digest||first.File!=row.Output)return null;
        var folder=Path.GetDirectoryName(row.Output)!;
        if(!PartFolder(folder,row.Uid,row.Aid,row.Episode)||
           parts.Where((p,i)=>p==null||p.Number!=i+1||p.UploadedCid!=0||!ValidRevisionDigest(p.Sha256)||
               p.File!=Path.Combine(folder,$"P{i+1:D3}.mp4")).Any())return null;
        if(Path.GetDirectoryName(folder)!=NativeReviewMedia.OutputFolder(row.Uid)){
            var loc=PartDestination(row.Uid,row.Collection,row.Episode);
            if(!StoredParts(loc).Any(s=>s.Approval==""&&s.Entry.Folder==folder&&s.Entry.Source==input.File&&
               s.Entry.Hash==sha&&s.Entry.Parts==json&&s.Entry.Recipe==row.Split))return null;
        }
        return parts.Select(p=>(p.File,p.Sha256)).ToArray();
    }

    static HashSet<string> AbsentRevisionFiles((string File,string Digest)[] expected){
        string parent=Path.GetDirectoryName(expected[0].File)!;
        MediaEngine.RejectLinks(parent);
        // Require a successful listing of the actual leaf directory. A missing
        // parent (including a whole missing split folder) is not a missing file.
        var entries=Directory.GetFileSystemEntries(parent).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> missing=new(StringComparer.OrdinalIgnoreCase);
        foreach(var (file,_) in expected){
            if(entries.Contains(file))continue;
            try{_=File.GetAttributes(file);}
            catch(FileNotFoundException error)when(error.HResult==unchecked((int)0x80070002)){missing.Add(file);}
        }
        return missing;
    }

    internal int RequeueMissingRevisions(long uid,IReadOnlySet<(long Collection,int Episode)> allowed,
        CreatorDirectory directory,Func<NativeReview,bool> authorized,CancellationToken ct){
        if(uid<=0||allowed.Count==0||!OperatingSystem.IsWindows()||!MainLibrary||!MediaLibraryPaths.Enabled||
           !NativeRepairPlan.Complete(directory))return 0;
        var posts=NativePosts(uid).Where(p=>p.Aid>0).ToLookup(p=>p.Aid);
        foreach(var row in NativeReviews(uid)){
            ct.ThrowIfCancellationRequested();
            if(!allowed.Contains((row.Collection,row.Episode))||posts[row.Aid].Take(2).ToArray() is not [var post])continue;
            var pins=new List<FileStream>();
            try{
                if(!PossiblyMissing(row)||!authorized(row)||
                   post.Stage is not ("已受理" or "已公开入集并核序" or "入集待核" or "等待排序" or "排序待核")||
                   post.Updated==default||post.Updated>=directory.Captured||!ReceiptIdentityMatches(post,row)||
                   post.Sha256==row.Digest||!ValidRevisionDigest(post.Sha256))continue;
                using var gate=NativeReviewMedia.ClaimRevision(row,NativeReviewMedia.OutputFolder(uid));
                bool Current(){
                    ct.ThrowIfCancellationRequested();
                    var now=DateTimeOffset.UtcNow;
                    return directory.Captured<=now&&directory.Captured>=now.AddMinutes(-40)&&authorized(row)&&
                        NativePosts(uid).Contains(post)&&NativeReviews(uid).Contains(row)&&
                        AutomaticReview(row,directory)&&RevisionPreparationCurrent(row)&&!ProtectedForCleanup(uid).Contains(row.Aid)&&
                        !RevisionInFlight(row)&&!ManualUploadQueue(uid).Any(m=>m.Removed&&m.Collection==row.Collection.ToString()&&m.Episode==row.Episode)&&
                        Shows().Where(s=>s.Season==row.Collection.ToString()).ToArray() is [{Tracking:true,Download:true,Upload:true} owner]&&
                        !IsShowRemoved(owner.Id)&&!MigrationExcluded(owner.Id)&&!HasSeriesStop(uid,row.Collection)&&
                        !ReviewBlocks().Any(h=>h.Show==owner.Id&&(h.Episode==0||h.Episode==row.Episode))&&
                        !Pauses().Any(p=>p.Paused&&(p.Scope=="preparation"||p.Scope=="show"&&p.Key==owner.Id));
                }
                if(!Current()||MissingRevisionProof(row) is not {} expected)continue;
                var missing=AbsentRevisionFiles(expected);
                if(missing.Count==0)continue;
                // An older installation might not yet have a transfer marker.
                // Probe before reading large files, then release through the
                // digest pass so unrelated uploads can start immediately.
                using(NativeTransferLease.Begin(db.DataSource,uid)){}
                using(var available=NativeTransferLease.Exclusive(db.DataSource,uid))
                    if(available==null)continue;
                bool Pin(string path,string digest){
                    MediaEngine.RejectLinks(path);
                    var pin=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None);
                    pins.Add(pin);
                    return pin.Length>0&&ReviewCacheHandleMatches(pin.SafeFileHandle,path)&&
                        ReviewCacheDigest(pin,ct).Equals(digest,StringComparison.OrdinalIgnoreCase);
                }
                if(!Pin(row.Input!.File,row.Input.Digest!)||
                   expected.Any(f=>!missing.Contains(f.File)&&!Pin(f.File,f.Digest)))continue;
                // No networking or hashing under the transfer fence or writer
                // transaction. Never consume the prior receipt, level or input.
                using var exclusive=NativeTransferLease.Exclusive(db.DataSource,uid);
                if(exclusive==null)continue;
                if(Atomic(()=>{
                    if(!Current()||MissingRevisionProof(row) is not {} again||!expected.SequenceEqual(again)||
                       !missing.SetEquals(AbsentRevisionFiles(again))||
                       pins.Any(pin=>!ReviewCacheHandleMatches(pin.SafeFileHandle,pin.Name)))return false;
                    ct.ThrowIfCancellationRequested();
                    WriteReview(row with{Output="",Digest="",PartList=null,OutputCaption=null,SplitCaption=null});
                    Event("NATIVE_REVISION_MISSING",$"{row.Collection} E{row.Episode} · {row.Action} 缺少 {missing.Count} 个成片文件，已核实原片并保留原档次重新排片");
                    return true;
                }))return 1;
            }catch(Exception error)when(CreatorFreshProof.Rejected(error)){
                // Ambiguous ownership, inaccessible volumes, changed bytes or
                // contention are not evidence of a vanished render.
            }finally{foreach(var pin in pins)pin.Dispose();}
        }
        return 0;
    }
}
