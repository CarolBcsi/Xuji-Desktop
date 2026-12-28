using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;
public sealed partial class Store {
    sealed record Retention(string Show,string Keep,string? Shorter,string? Digest);
    IEnumerable<string> ManagedRenderFiles(long uid){
        foreach(var path in RevisionFolders(uid).Distinct(StringComparer.OrdinalIgnoreCase)){
            if(!Directory.Exists(path))continue;
            try{MediaEngine.RejectLinks(path);}catch(Exception ex)when(ex is UnauthorizedAccessException or IOException or InvalidDataException){continue;}
            string[] files;
            try{files=Directory.GetFiles(path,"*.mp4",SearchOption.TopDirectoryOnly);}
            catch(Exception ex)when(ex is UnauthorizedAccessException or IOException){continue;}
            foreach(var file in files)yield return file;
        }
    }
    static int LengthTier(string action)=>action switch{
        NativeReview.Repair=>0,NativeReview.First=>1,NativeReview.Second=>2,_=>3
    };
    Retention? RetentionPlan(long uid,RetiredRender target){
        if(target.Rejected)return null;
        var owners=Shows().Where(s=>s.Season==target.Season.ToString()).ToArray();
        if(owners.Length>1||target.Episode<=0||target.Season<=0)return null;
        var owner=owners.SingleOrDefault();
        var name=owner==null?$"合集{target.Season}":UniqueRevisionTitle(owner,Shows());
        var first=MediaLibraryPaths.EpisodePath(MediaLibraryPaths.Read().Output,name,target.Episode);
        var path=Path.Combine(Path.GetDirectoryName(first)!,"已通过",uid.ToString(),$"第{target.Episode}集");
        var keep=Path.Combine(path,Path.GetFileName(target.File));
        MediaEngine.RejectLinks(keep);
        if(keep.Length>248)return null;
        var show=owner?.Id??"";
        if(target.PassedPrior!=null&&File.Exists(first))return new(show,keep,first,target.PassedPrior);
        if(MigrationTable("approved_renders")){
            using var query=Cmd("""
                SELECT file,digest,tier FROM approved_renders
                WHERE uid=$0 AND season=$1 AND ep=$2 AND show=$3 AND tier<=$4 ORDER BY tier, rowid
                """,uid,target.Season,target.Episode,show,LengthTier(target.Action));
            using var reader=query.ExecuteReader();
            while(reader.Read()){
                string file=reader.GetString(0),digest=reader.GetString(1);
                if(Path.GetDirectoryName(file)==path&&File.Exists(file)&&ValidRevisionDigest(digest)&&
                   AutomaticReviewFile(file,out _,out var action)&&LengthTier(action)==reader.GetInt32(2))
                    return new(show,keep,file,digest);
            }
        }
        return new(show,keep,null,null);
    }
    static FileStream? PinPreviousApproval(Retention plan,RetiredRender proof,CancellationToken ct){
        if(plan.Shorter==null||plan.Shorter==proof.File||!ValidRevisionDigest(plan.Digest))return null;
        MediaEngine.RejectLinks(plan.Shorter);
        var handle=OpenReviewCacheFile(plan.Shorter,0x80000000,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if(handle.IsInvalid||!ReviewCacheHandleMatches(handle,plan.Shorter)){handle.Dispose();throw new IOException();}
        var stream=new FileStream(handle,FileAccess.Read);
        try{
            if(ReviewCacheDigest(stream,ct)==plan.Digest)return stream;
            stream.Dispose();
            return null;
        }catch{stream.Dispose();throw;}
    }

    void CollectApprovedArchives(TrackingRelease plan,int ep,List<TrackingFile> files){
        if(!MigrationTable("approved_renders")||!long.TryParse(plan.Owner.Season,out long season))return;
        var root=Path.GetDirectoryName(MediaLibraryPaths.EpisodePath(plan.Folders.Output,ManualName(plan.Owner),ep))!;
        using var query=Cmd("SELECT uid,file,digest FROM approved_renders WHERE show=$0 AND season=$1 AND ep=$2",
            plan.Owner.Id,season,ep);
        using var reader=query.ExecuteReader();
        while(reader.Read()){
            long uid=reader.GetInt64(0);
            var file=reader.GetString(1);
            var digest=reader.GetString(2);
            if(uid<=0||!ValidRevisionDigest(digest)||!AutomaticReviewFile(file,out _,out _)||
               Path.GetDirectoryName(file)!=Path.Combine(root,"已通过",uid.ToString(),$"第{ep}集"))throw new InvalidDataException();
            if(File.Exists(file)){
                if(IsReviewTail(file)||ReviewCacheEvidence(uid).Keep.Contains(file))throw new IOException();
                files.Add(new(file,digest));
            }
        }
    }

    // Move the checked file itself on the same volume, without replace.
    // No second multi-GB copy and no path-only fallback if the handle is busy.
    bool ArchiveRevision(long uid,RetiredRender proof,Retention plan,SafeFileHandle handle){
        var file=plan.Keep;
        if(File.Exists(file)||!string.Equals(Path.GetPathRoot(file),Path.GetPathRoot(proof.File),StringComparison.OrdinalIgnoreCase))return false;
        MediaEngine.RejectLinks(file);
        var utf16=Encoding.Unicode.GetBytes(file);
        int header=2*IntPtr.Size;
        var info=new byte[header+4+utf16.Length+2];
        BitConverter.GetBytes(utf16.Length).CopyTo(info,header);
        utf16.CopyTo(info,header+4);
        Exec("""
            CREATE TABLE IF NOT EXISTS approved_renders(
                uid INTEGER NOT NULL, season INTEGER NOT NULL, ep INTEGER NOT NULL, show TEXT NOT NULL,
                file TEXT PRIMARY KEY, digest TEXT NOT NULL, tier INTEGER NOT NULL, aid INTEGER NOT NULL, cid INTEGER NOT NULL
            )
            """);
        if(!DisposeReviewCacheFile(handle,3,info,info.Length))return false;
        Exec("INSERT INTO approved_renders VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8)",
            uid,proof.Season,proof.Episode,plan.Show,file,proof.Digest,LengthTier(proof.Action),proof.PublishedAid,proof.Cid);
        return true;
    }
}
