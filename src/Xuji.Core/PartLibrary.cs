using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    internal sealed record PartLocation(long Uid,long Collection,int Episode,string Show,string Root);
    sealed record PartRegistration(PartLocation Location,string Folder,string Source,string Hash,string Parts,
        EpisodeSplit Recipe);
    static string ManualPartRoot(long uid,long collection,int ep)=>
        Path.Combine(MediaLibraryPaths.Normalize(MediaLibraryPaths.Read()).Output,"手动投稿",$"账号{uid}",$"合集{collection}",$"第{ep}集分P");
    internal PartLocation PartDestination(long uid,long collection,int episode,bool allowManual=false){
        if(uid<=0||collection<=0||episode<=0)throw new InvalidDataException("分 P 缺少账号、合集或集号。");
        var shows=Shows();
        var mapped=shows.Where(s=>s.Season==collection.ToString()).ToArray();
        if(allowManual&&mapped.Length==0){
            // A standalone render is never attributed to a guessed show.
            // Keep it out of both automation and untracking cleanup.
            string manual=ManualPartRoot(uid,collection,episode);
            MediaEngine.RejectLinks(manual);
            return new(uid,collection,episode,"",manual);
        }
        if(mapped is not [var owner])
            throw new InvalidDataException("分 P 未绑定唯一的番剧和合集，未写入正式成片目录。");
        var folder=Path.Combine(ManagedRevisionFolder(uid,owner,shows),$"第{episode}集分P");
        MediaEngine.RejectLinks(folder);
        return new(uid,collection,episode,owner.Id,folder);
    }
    internal static bool PartFolder(string path,long uid,long aid,int ep,long collection=0){
        string prefix=$"{aid}-分P-";
        var leaf=Path.GetFileName(path);
        if(!leaf.StartsWith(prefix,StringComparison.Ordinal)||!Guid.TryParseExact(leaf[prefix.Length..],"N",out var id)||
           id==Guid.Empty||leaf!=prefix+id.ToString("N"))return false;
        var folder=new DirectoryInfo(path);
        MediaEngine.RejectLinks(path);
        if(folder.Parent?.FullName==NativeReviewMedia.OutputFolder(uid))return true;
        if(collection>0&&folder.Parent?.FullName==ManualPartRoot(uid,collection,ep))return true;
        if(folder.Parent?.Parent?.Parent?.Parent is not {} show)return false;
        return folder.Parent.FullName==Path.Combine(NativeReviewMedia.ManagedFolder(uid,show.Name),$"第{ep}集分P");
    }

    static EpisodePart[] LocatedParts(EpisodePart[] parts,string folder)=>
        parts.Select(p=>p with{File=Path.Combine(folder,$"P{p.Number:D3}.mp4"),UploadedCid=0}).ToArray();

    internal void DiscardUnclaimedParts(NativeReview row,EpisodePart[] parts){
        var loc=PartDestination(row.Uid,row.Collection,row.Episode);
        string folder=Path.GetDirectoryName(parts[0].File)!;
        var saved=StoredParts(loc).SingleOrDefault(x=>x.Entry.Folder==folder);
        if(saved==null||saved.Approval!=""||!RegisteredFiles(saved.Entry).SequenceEqual(parts)||
           !PartFolder(folder,row.Uid,row.Aid,row.Episode))return;
        var key=new NativePost(row.Uid,row.Collection,row.Episode,row.Title,"",row.Aid,row.Bvid,"",default);
        var token=Path.GetFileName(folder).Split('-')[^1];
        var target=new ApprovedParts(key,row,folder,token,saved.Entry.Parts);
        bool Unused()=>StoredParts(loc).Contains(saved)&&!NeedsPartCache(target)&&
            !NativePosts(row.Uid).Any(x=>x.Collection==row.Collection&&x.Episode==row.Episode&&
                (x.Sha256==parts[0].Sha256||x.Aid<=0));
        if(!Unused())return;
        using var group=PinPartGroup(parts,true,saved.Created);
        if(group.HashesMatch(parts,default))group.Release(this,()=>Unused()&&group.Valid(parts,saved.Created),default);
    }

    void RecordPartGroup(PartRegistration group,string approved=""){
        var loc=group.Location;
        if(PartDestination(loc.Uid,loc.Collection,loc.Episode,loc.Show=="")!=loc||
           Path.GetDirectoryName(group.Folder)!=loc.Root||!ValidRevisionDigest(group.Hash))throw new InvalidDataException();
        Exec("""
            CREATE TABLE IF NOT EXISTS native_part_library(
              uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,show_id TEXT NOT NULL,
              folder TEXT PRIMARY KEY COLLATE NOCASE,registration TEXT NOT NULL,approved TEXT NOT NULL,created INTEGER NOT NULL)
            """);
        var body=JsonSerializer.Serialize(group);
        Exec("INSERT OR IGNORE INTO native_part_library VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
            loc.Uid,loc.Collection,loc.Episode,loc.Show,group.Folder,body,approved,DateTime.UtcNow.Ticks);
        using var check=Cmd("""
            SELECT approved FROM native_part_library WHERE uid=$0 AND season=$1 AND ep=$2 AND show_id=$3
              AND folder=$4 AND registration=$5
            """,loc.Uid,loc.Collection,loc.Episode,loc.Show,group.Folder,body);
        if(check.ExecuteScalar() is not string prior||prior!=""&&prior!=approved)
            throw new InvalidDataException("该分 P 目录已有其他出片凭据，保留原文件。");
        if(prior==""&&approved!="")
            Exec("UPDATE native_part_library SET approved=$1 WHERE folder=$0 AND registration=$2",group.Folder,approved,body);
    }
    internal async Task<EpisodePart[]> PublishParts(PartLocation loc,string temporary,EpisodePart[] parts,
        string source,string hash,EpisodeSplit recipe,Action guard,CancellationToken ct){
        string target=Path.Combine(loc.Root,Path.GetFileName(temporary));
        var output=LocatedParts(parts,target);
        if(Path.GetDirectoryName(temporary)!=NativeReviewMedia.OutputFolder(loc.Uid)||parts.Length<1||
           parts.Where((p,i)=>p.Number!=i+1||p.UploadedCid!=0||p.File!=Path.Combine(temporary,$"P{i+1:D3}.mp4")||
             !ValidRevisionDigest(p.Sha256)).Any()||output.Any(p=>p.File.Length>248)||
           !parts.Select(p=>p.File).ToHashSet(StringComparer.Ordinal).SetEquals(Directory.EnumerateFileSystemEntries(temporary)))
            throw new InvalidDataException("分 P 暂存目录或目标路径不符，未交接。");
        MediaEngine.RejectLinks(temporary);
        MediaLibraryPaths.PrepareFolder(loc.Root);
        MediaEngine.RejectLinks(target);
        guard();
        if(PartDestination(loc.Uid,loc.Collection,loc.Episode,loc.Show=="")!=loc||Path.Exists(target))
            throw new InvalidDataException("分 P 正式目录有变化，未覆盖。");
        // Both locations are on the output volume. Publish the directory in
        // a single rename, then pin and validate the files at the final paths.
        Directory.Move(temporary,target);
        var pins=new List<FileStream>();
        try{
            foreach(var part in output){
                ct.ThrowIfCancellationRequested();
                MediaEngine.RejectLinks(part.File);
                var pin=File.OpenRead(part.File);
                pins.Add(pin);
                if(!ReviewCacheHandleMatches(pin.SafeFileHandle,part.File)||
                   Convert.ToHexString(await SHA256.HashDataAsync(pin,ct).ConfigureAwait(false))!=part.Sha256)
                    throw new InvalidDataException("正式分 P 文件的路径或摘要变化，未交给上传。");
            }
            guard();
            Atomic(()=>{
                ct.ThrowIfCancellationRequested();
                RecordPartGroup(new(loc,target,source,hash,JsonSerializer.Serialize(output),recipe));
                return true;
            });
            return output;
        }finally{
            // Never delete by the final name on failure. A changed path is
            // not proof that its contents still belong to this render.
            foreach(var pin in pins)pin.Dispose();
        }
    }
}
