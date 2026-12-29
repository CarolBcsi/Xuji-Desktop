using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// A render receipt conveys no submission permission. Always obtain the live
// review, its source proof and the per-AID lock before looking up an output.
internal sealed record RevisionRecipe(string Key,string SubmittedDigest,long EditSequence,double Boundary){
    internal static RevisionRecipe Create(NativeReview row,ReviewMediaSource media,CutRequest request,
        string encoder,string tailHash,string submitted,long sequence,double boundary){
        var binary=new FileInfo(encoder);
        var body=JsonSerializer.SerializeToUtf8Bytes(new{
            Version=1,row.Uid,row.Collection,row.Episode,row.Aid,row.Bvid,row.Title,row.Attempt,row.Action,
            row.RestartAid,row.Replaces,row.Restricted,Edit=row.Edit?.Phase,Submitted=submitted,Sequence=sequence,
            media.Source,media.SourceDigest,Original=media.Output,media.OutputDigest,
            request.Start,request.End,request.Tail,TailSha=tailHash,request.Route,request.AutoQuality,request.Crf,request.Speed,
            Encoder=binary.FullName,binary.Length,binary.LastWriteTimeUtc,Boundary=boundary
        });
        // Retain v1 keys for ordinary revisions. An explicitly approved source
        // has a distinct provenance even when paths, media and tail coincide.
        if(row.Reviewed is {} proof){
            if(!proof.Binds(row)||media.Source!=proof.File||media.SourceDigest!=proof.Hash)
                throw new InvalidDataException("出片原片与已审阅版本不一致。");
            body=JsonSerializer.SerializeToUtf8Bytes(new{Version=2,Recipe=Convert.ToHexString(SHA256.HashData(body)),
                proof.Show,proof.Subject,proof.Season,proof.Inspection,proof.Previous,proof.Hash});
        }
        return new(Convert.ToHexString(SHA256.HashData(body)),submitted,sequence,boundary);
    }
}

public sealed partial class Store {
    long RevisionEditSequence(NativeReview row){
        if(!MigrationTable("native_edit_history"))return 0;
        using var c=Cmd("SELECT coalesce(max(rowid),0) FROM native_edit_history WHERE uid=$0 AND aid=$1",row.Uid,row.Aid);
        return (long)c.ExecuteScalar()!;
    }
    internal RevisionRecipe RevisionRenderRecipe(NativeReview row,ReviewMediaSource media,CutRequest request,
        string encoder,string tailHash,double boundary){
        if(row.PendingEdit!=null||row.Split!=null||!row.CanEdit||!ValidRevisionDigest(media.SourceDigest)||
           !ValidRevisionDigest(tailHash)||request.TailDigest!=null&&request.TailDigest!=tailHash||
           !double.IsFinite(boundary)||boundary<=0||NativePosts(row.Uid).SingleOrDefault(p=>p.Aid==row.Aid) is not {} post||
           !ReceiptIdentityMatches(post,row))throw new InvalidDataException("修订原稿、正片或片尾已变化。");
        return RevisionRecipe.Create(row,media,request,encoder,tailHash,post.Sha256,RevisionEditSequence(row),boundary);
    }
    bool HasRevisionBoundary(string output,string digest,double expected){
        if(!MigrationTable("video_cover_boundaries"))return false;
        using var query=Cmd("SELECT seconds FROM video_cover_boundaries WHERE output=$0 AND digest=$1",output,digest);
        return query.ExecuteScalar() is double seconds&&Math.Abs(seconds-expected)<0.001;
    }
    void RememberRevisionRender(NativeReview row,NativePost post,CutResult result,RevisionRecipe recipe){
        if(post.Sha256!=recipe.SubmittedDigest||RevisionEditSequence(row)!=recipe.EditSequence||
           !IsManagedRevisionFile(row,result.Output)||
           !HasRevisionBoundary(result.Output,result.Sha256,recipe.Boundary))
            throw new InvalidDataException("原稿版本或修订成片的正片边界已变化，请重新核对。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_revision_render_cache(
                uid INTEGER NOT NULL,aid INTEGER NOT NULL,recipe TEXT NOT NULL,
                output TEXT NOT NULL,digest TEXT NOT NULL,PRIMARY KEY(uid,aid,recipe))
            """);
        Exec("""
            INSERT INTO native_revision_render_cache(uid,aid,recipe,output,digest) VALUES($0,$1,$2,$3,$4)
            ON CONFLICT(uid,aid,recipe) DO UPDATE SET output=excluded.output,digest=excluded.digest
            """,row.Uid,row.Aid,recipe.Key,result.Output,result.Sha256);
    }
    internal (string Path,string Digest)? CachedRevisionRender(NativeReview row,RevisionRecipe recipe){
        if(!MigrationTable("native_revision_render_cache"))return null;
        using var query=Cmd("SELECT output,digest FROM native_revision_render_cache WHERE uid=$0 AND aid=$1 AND recipe=$2",
            row.Uid,row.Aid,recipe.Key);
        using var reader=query.ExecuteReader();
        if(!reader.Read())return null;
        string file=reader.GetString(0),digest=reader.GetString(1);
        reader.Close();
        if(!IsManagedRevisionFile(row,file)||!ValidRevisionDigest(digest)||
           !HasRevisionBoundary(file,digest,recipe.Boundary))return null;
        return (file,digest);
    }
}
