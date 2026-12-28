namespace Xuji.Core;

internal static partial class NativeReviewMedia {
    internal static string ManagedFolder(long uid,string showName)=>
        ManagedFolder(uid,showName,MediaLibraryPaths.Normalize(MediaLibraryPaths.Read()).Output);
    internal static string ManagedFolder(long uid,string showName,string root){
        if(uid<=0)throw new InvalidDataException("修订目录缺少账号。");
        var folder=Path.Combine(root,MediaLibraryPaths.Title(showName),"投稿修订",uid.ToString());
        MediaEngine.RejectLinks(folder);
        return folder;
    }
    internal static FileStream ClaimRevision(NativeReview row,string folder){
        if(row.Aid<=0||folder!=OutputFolder(row.Uid))throw new InvalidDataException("修订锁目录已变化。");
        string gate=Path.Combine(folder,$"{row.Aid}.lock");
        MediaEngine.RejectLinks(gate);
        return new FileStream(gate,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
    }
}

public sealed partial class Store {
    internal string[] RevisionFolders(long uid){
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(uid);
        var root=MediaLibraryPaths.Normalize(MediaLibraryPaths.Read()).Output;
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase){NativeReviewMedia.OutputFolder(uid)};
        foreach(var show in Shows().Where(s=>long.TryParse(s.Season,out var id)&&id>0)){
            try{result.Add(NativeReviewMedia.ManagedFolder(uid,ManualName(show),root));}
            catch(Exception error)when(CreatorFreshProof.Rejected(error)){}
        }
        return result.ToArray();
    }
    internal static string ManagedRevisionFolder(long uid,ShowRow owner,IEnumerable<ShowRow> shows)=>
        NativeReviewMedia.ManagedFolder(uid,UniqueRevisionTitle(owner,shows));
    internal static string UniqueRevisionTitle(ShowRow owner,IEnumerable<ShowRow> shows){
        string title=MediaLibraryPaths.Title(ManualName(owner));
        bool Collides(ShowRow other){
            try{return string.Equals(MediaLibraryPaths.Title(ManualName(other)),title,StringComparison.OrdinalIgnoreCase);}
            catch(InvalidDataException){return false;}
        }
        if(shows.Any(s=>s.Id!=owner.Id&&Collides(s)))
            throw new InvalidDataException("多个番剧使用相同的成片目录，请先核对本地番名。");
        return title;
    }
    internal string RevisionFolder(NativeReview row){
        var shows=Shows();
        if(row.Uid<=0||row.Collection<=0||row.Aid<=0||row.Episode<=0||
           shows.Where(x=>x.Season==row.Collection.ToString()).ToArray() is not [var owner]||
           IsShowRemoved(owner.Id)||MigrationExcluded(owner.Id))
            throw new InvalidDataException("原稿和番剧目录关联不唯一，未归档修订成片。");
        return ManagedRevisionFolder(row.Uid,owner,shows);
    }
    internal bool IsManagedRevisionFile(NativeReview row,string file)=>RevisionFileMatches(row,file,false);
    internal bool RevisionFileMatches(NativeReview row,string file,bool manual){
        try{
            if(row.Uid<=0||row.Aid<=0||!Path.IsPathFullyQualified(file)||Path.GetFullPath(file)!=file||
               !file.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)||file.AsSpan(2).Contains(':'))return false;
            MediaEngine.RejectLinks(file);
            string? parent=Path.GetDirectoryName(file);
            // Older queues and outstanding edits keep their originally
            // registered file. Do not relocate a receipt during a transfer.
            if(!manual&&string.Equals(parent,NativeReviewMedia.OutputFolder(row.Uid),StringComparison.OrdinalIgnoreCase))
                return file==row.Output;
            var stem=Path.GetFileNameWithoutExtension(file);
            var prefix=$"{row.Aid}-{row.Action}-";
            var folder=RevisionFolder(row);
            if(manual)folder=Path.Combine(folder,"手动");
            return stem.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(stem[prefix.Length..],"N",out var id)&&
                id!=Guid.Empty&&file==Path.Combine(folder,$"{prefix}{id:N}.mp4");
        }catch(Exception error)when(CreatorFreshProof.Rejected(error)){return false;}
    }
    void ArchiveRevisionBoundary(NativeReview row,CutResult result,string stagedOutput,bool manual){
        string staging=NativeReviewMedia.OutputFolder(row.Uid);
        if(manual)staging=Path.Combine(staging,"手动");
        if(stagedOutput!=Path.Combine(staging,Path.GetFileName(result.Output))||
           !RevisionFileMatches(row,result.Output,manual))
            throw new InvalidDataException("修订成片与工作区凭据不一致。");
        using var move=Cmd("UPDATE video_cover_boundaries SET output=$0 WHERE output=$1 AND digest=$2 AND seconds>0",
            result.Output,stagedOutput,result.Sha256);
        if(move.ExecuteNonQuery()!=1)throw new InvalidDataException("修订成片缺少正片边界凭据。");
    }
    internal static bool SameRevisionFile(FileStream source,FileStream destination){
        var first=new uint[13];
        var second=new uint[13];
        return SingleLocalMedia(source)&&SingleLocalMedia(destination)&&
            MirrorFileInfo(source.SafeFileHandle,first)&&MirrorFileInfo(destination.SafeFileHandle,second)&&
            first.AsSpan(5).SequenceEqual(second.AsSpan(5));
    }
}
