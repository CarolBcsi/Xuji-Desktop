using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Xuji.Core;

public sealed partial class Store {
    sealed record TrackingFile(string Path,string Digest,long Size=0,byte[]? Metadata=null);
    sealed record TrackingMedia(int Ep,string Raw,string Output,string SourceHash,WatchReceipt? Watch,
        string? FeedKey,IntakeJob? Intake,RenderJob? Render,List<TrackingFile> Files,string Archives);
    static string TrackingReceipt(TrackingRelease plan,int ep)=>Path.Combine(plan.Folders.Output,".序集工作区",
        "本地排片",MediaLibraryPaths.Title(ManualName(plan.Owner)),$"E{ep:D3}.json");

    TrackingMedia? TrackingTarget(TrackingRelease plan,int ep){
        var owner=plan.Owner;
        var title=ManualName(owner);
        string raw=MediaLibraryPaths.EpisodePath(plan.Folders.Download,title,ep);
        string output=MediaLibraryPaths.EpisodePath(plan.Folders.Output,title,ep);
        string receipt=TrackingReceipt(plan,ep);
        MediaEngine.RejectLinks(receipt);
        if(Path.Exists(receipt+".lock"))throw new IOException();
        var files=new List<TrackingFile>();
        CollectApprovedArchives(plan,ep,files);
        CollectTrackingParts(plan,ep,files);
        string archives=JsonSerializer.Serialize(files);
        string? key=null;
        string digest;
        long bytes;
        var watch=ReadWatch(owner.Id,plan.Season,ep);
        if(Path.Exists(raw+".download.json")||Path.Exists(output+".download.json")||
           watch==null&&(!MigrationTable("feed_library")||!TrackingFeed(owner.Id,plan.Season,ep))){
            if(files.Count==0)throw new InvalidDataException();
            return new(ep,files[0].Path,files[^1].Path,"",watch,null,null,null,files,archives);
        }
        if(watch!=null){
            if(!MatchesWatch(watch,owner.Id,plan.Season,ep,plan.Subject)||watch.Source!=raw)throw new InvalidDataException();
            digest=watch.Digest;
            bytes=watch.Size;
        }else{
            if(!MigrationTable("feed_receipt")||!MigrationTable("feed_library"))throw new InvalidDataException();
            key=FeedKey(new{Show=owner.Id,Season=plan.Season,Episode=ep})[..32];
            if(LocateFeed(key,owner.Id,plan.Season,ep).Final!=raw)throw new InvalidDataException();
            using var q=Cmd("SELECT digest,bytes FROM feed_receipt WHERE episode_key=$0",key);
            using var r=q.ExecuteReader();
            if(!r.Read()||!ValidRevisionDigest(r.GetString(0))||r.GetInt64(1)<=0)throw new InvalidDataException();
            digest=r.GetString(0);bytes=r.GetInt64(1);
        }
        IntakeJob? intake=null;
        RenderJob? render=null;
        if(MigrationTable("local_intake")){
            intake=Intakes().SingleOrDefault(j=>j.Show==owner.Id&&j.Season==plan.Season&&j.Episode==ep);
            if(intake!=null){
                if(intake.State=="copying")throw new IOException();
                if(intake.Source!=raw||intake.Digest!=digest||intake.Size!=bytes||intake.Output!=output||
                   intake.Bind||IntakeRoot(intake)==null||!MigrationTable("intake_library")||
                   watch!=null&&ReadWatch(owner.Id,plan.Season,ep,intake.Id)!=watch)throw new InvalidDataException();
                if(intake.RenderId>0){
                    render=ReadRenderJobs(intake.RenderId).Single();
                    if(render.State=="running")throw new IOException();
                    if(render.Source!=intake.Local||render.SourceHash!=digest||render.Show!=owner.Id||
                       render.Output!=output||render.Tail!=intake.Tail||render.TailHash!=intake.TailHash)
                        throw new InvalidDataException();
                }
                if(intake.Local!=raw&&File.Exists(intake.Local))files.Add(new(intake.Local,digest,bytes));
            }
        }
        if(File.Exists(output)){
            RenderEvidence? evidence;
            if(render!=null){
                if(render.State!="completed"||intake?.State!="ready")throw new InvalidDataException();
                evidence=JsonSerializer.Deserialize<RenderEvidence>(render.Evidence,WatchJson);
                if(evidence?.TailHash!=render.TailHash)throw new InvalidDataException();
            }else{
                // A local render's small receipt is retained in the journal so
                // an old slot marker cannot block a later explicit re-track.
                if(!File.Exists(receipt)||new FileInfo(receipt).Length is <=0 or >16384)throw new InvalidDataException();
                byte[] copy=File.ReadAllBytes(receipt);
                evidence=LocalEpisodeRender.BeforeSourceChange(raw,output);
                if(evidence==null||!File.ReadAllBytes(receipt).SequenceEqual(copy))throw new InvalidDataException();
                files.Add(new(receipt,Convert.ToHexString(SHA256.HashData(copy)),copy.Length,copy));
            }
            if(evidence==null||evidence.Output!=output||evidence.SourceHash!=digest||
               !ValidRevisionDigest(evidence.OutputHash)||evidence.Integrity!=MediaEngine.DecodeProof)
                throw new InvalidDataException();
            files.Insert(0,new(output,evidence.OutputHash));
        }
        if(File.Exists(raw))files.Add(new(raw,digest,bytes));
        return files.Count==0?null:new(ep,raw,output,digest,watch,key,intake,render,files,archives);
    }
    bool TrackingFeed(string id,int season,int ep){
        using var q=Cmd("SELECT 1 FROM feed_library WHERE show_id=$0 AND season=$1 AND episode=$2",id,season,ep);
        return q.ExecuteScalar()!=null;
    }
    void CollectTrackingParts(TrackingRelease plan,int ep,List<TrackingFile> files){
        if(!MigrationTable("native_part_library")||!long.TryParse(plan.Owner.Season,out var collection))return;
        using var q=Cmd("SELECT DISTINCT uid FROM native_part_library WHERE season=$0 AND ep=$1 AND show_id=$2 ORDER BY uid",
            collection,ep,plan.Owner.Id);
        using var r=q.ExecuteReader();
        while(r.Read()){
            var loc=PartDestination(r.GetInt64(0),collection,ep);
            if(loc.Show!=plan.Owner.Id)throw new InvalidDataException();
            foreach(var saved in StoredParts(loc).OrderBy(s=>s.Entry.Folder,StringComparer.Ordinal)){
                var group=saved.Entry;
                if(saved.Created<=0||saved.Created>plan.Requested||!Directory.Exists(group.Folder))continue;
                var parts=RegisteredFiles(group);
                var names=Directory.EnumerateFileSystemEntries(group.Folder).ToArray();
                if(names.Length==0)continue;
                if(!parts.Select(p=>p.File).ToHashSet(StringComparer.Ordinal).SetEquals(names))
                    throw new InvalidDataException();
                foreach(var p in parts)files.Add(new(p.File,p.Sha256));
            }
        }
    }

    bool TrackingBusy(TrackingRelease plan,TrackingMedia target){
        var owner=plan.Owner;
        int ep=target.Ep;
        long collection=0;
        if(owner.Season!=""&&(!long.TryParse(owner.Season,out collection)||collection<=0))throw new InvalidDataException();
        var archives=new List<TrackingFile>();
        CollectApprovedArchives(plan,ep,archives);
        CollectTrackingParts(plan,ep,archives);
        if(JsonSerializer.Serialize(archives)!=target.Archives)throw new InvalidDataException();
        bool Any(string table,string filter,params object[] args){
            if(!MigrationTable(table))return false;
            using var command=Cmd("SELECT 1 FROM "+table+" WHERE "+filter+" LIMIT 1",args);
            return command.ExecuteScalar()!=null;
        }
        if(Path.Exists(TrackingReceipt(plan,ep)+".lock")||
           Any("native_posts","season=$0 AND ep=$1 AND (aid<=0 OR stage NOT IN ('已公开入集并核序','已受理'))",collection,ep)||
           Any("native_part_checkpoint","season=$0 AND ep=$1 AND expires>$2",collection,ep,DateTimeOffset.UtcNow.UtcTicks)||
           Any("native_series_resume_manifest","season=$0 AND ep=$1 AND expires>$2",collection,ep,DateTimeOffset.UtcNow.UtcTicks)||
           Any("native_public_series_edit","season=$0 AND ep=$1 AND confirmed=0",collection,ep)||
           Any("native_historical_edit","season=$0 AND ep=$1 AND confirmed=0",collection,ep)||
           Any("native_historical_repost","season=$0 AND ep=$1 AND confirmed=0",collection,ep)||
           Any("native_edit_attempts","season=$0 AND ep=$1 AND outcome='registered'",collection,ep)||
           Any("mirror_queue","show_id=$0 AND season=$1 AND episode=$2 AND state='传输中'",owner.Id,plan.Season,ep))return true;
        var paths=target.Files.Select(x=>x.Path).Append(target.Raw).Append(target.Output).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(TrackingReferenced(collection,ep,paths))return true;
        if(AutoTailSettings.Read() is {} tails&&tails.Quick.Concat(tails.First).Concat(tails.Second).Any(paths.Contains))
            throw new InvalidDataException();
        if(MigrationTable("native_posts")){
            using var q=Cmd("SELECT uid,aid,stage FROM native_posts WHERE season=$0 AND ep=$1",collection,ep);
            using var r=q.ExecuteReader();
            while(r.Read()){
                if(!MigrationTable("native_reviews"))return true;
                using var check=Cmd("SELECT record FROM native_reviews WHERE uid=$0 AND aid=$1 AND season=$2 AND ep=$3",
                    r.GetInt64(0),r.GetInt64(1),collection,ep);
                if(check.ExecuteScalar() is not string body||JsonSerializer.Deserialize<NativeReview>(body,WatchJson) is not {} row||
                   (row.Uid,row.Collection,row.Episode,row.Aid)!=(r.GetInt64(0),collection,ep,r.GetInt64(1))||
                   row.PendingEdit!=null||row.Edit!=null||row.ManualSource!=null||row.Action is not (NativeReview.Public or NativeReview.Stop))return true;
            }
        }
        if(MigrationTable("watch_play")){
            using var q=Cmd("SELECT receipt FROM watch_play WHERE show<>$0 OR season<>$1 OR episode<>$2",owner.Id,plan.Season,ep);
            using var r=q.ExecuteReader();
            while(r.Read())if(JsonSerializer.Deserialize<WatchReceipt>(r.GetString(0),WatchJson) is not {} other||
                paths.Contains(other.Source))throw new InvalidDataException();
        }
        if(ReadWatch(owner.Id,plan.Season,ep,target.Intake?.Id)!=target.Watch||
           target.FeedKey!=null&&(!Any("feed_receipt","episode_key=$0 AND digest=$1",target.FeedKey,target.SourceHash)||
               LocateFeed(target.FeedKey,owner.Id,plan.Season,ep).Final!=target.Raw)||
           Path.Exists(target.Raw+".download.json")||Path.Exists(target.Output+".download.json"))throw new InvalidDataException();
        if(MigrationTable("local_intake")){
            var rows=Intakes();
            if(target.Intake!=null&&!rows.Contains(target.Intake))throw new IOException();
            if(rows.Any(j=>paths.Contains(j.Tail)||j!=target.Intake&&
               (paths.Contains(j.Source)||paths.Contains(j.Output)||paths.Contains(j.Local))))throw new InvalidDataException();
        }
        if(MigrationTable("render_jobs")){
            var renders=RenderJobs();
            if(target.Render!=null&&!renders.Contains(target.Render))throw new IOException();
            if(renders.Any(j=>paths.Contains(j.Tail)||j!=target.Render&&
               (paths.Contains(j.Source)||paths.Contains(j.Output))))throw new InvalidDataException();
        }
        foreach(string path in paths)
            if(Any("feed_library","final_path=$0 COLLATE NOCASE AND episode_key<>$1",path,target.FeedKey??"")||
               Any("asset_origin","source=$0 COLLATE NOCASE",path))throw new InvalidDataException();
        return false;
    }

    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle OpenTrackingFile(string path,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode)]
    static extern uint TrackingFinalPath(SafeFileHandle handle,StringBuilder path,uint capacity,uint flags);
    [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
    static extern bool SetTrackingDisposition(SafeFileHandle handle,int kind,byte[] data,int size);
    static void VerifyTrackingPin(FileStream pin,TrackingFile file,long at){
        MediaEngine.RejectLinks(file.Path);
        var path=new StringBuilder(1024);
        if(!SingleLocalMedia(pin)||pin.Length<=0||file.Size>0&&pin.Length!=file.Size||
           File.GetLastWriteTimeUtc(pin.SafeFileHandle).Ticks>at||File.GetCreationTimeUtc(pin.SafeFileHandle).Ticks>at||
           TrackingFinalPath(pin.SafeFileHandle,path,(uint)path.Capacity,0) is 0 or >=1024||
           !string.Equals(path.ToString(),@"\\?\"+file.Path,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException();
    }
    async Task<string?> RemoveTrackingMedia(string token,TrackingRelease plan,TrackingMedia target,CancellationToken ct){
        // Open all files exclusively and verify actual bytes outside the DB
        // write transaction. Commit through those exact handles, never names.
        var pins=new List<FileStream>();
        int marked=0;
        try{
            foreach(var file in target.Files){
                ct.ThrowIfCancellationRequested();
                MediaEngine.RejectLinks(file.Path);
                var handle=OpenTrackingFile(file.Path,0x80010000,0,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
                if(handle.IsInvalid){handle.Dispose();throw new IOException();}
                FileStream pin;
                try{pin=new FileStream(handle,FileAccess.Read);}
                catch{handle.Dispose();throw;}
                pins.Add(pin);
                VerifyTrackingPin(pin,file,plan.Requested);
                if(Convert.ToHexString(await SHA256.HashDataAsync(pin,ct).ConfigureAwait(false))!=file.Digest)
                    return "文件指纹不符，保留本集";
            }
            return Atomic<string?>(()=>{
                if(!TrackingCurrent(token,plan))return "追踪或绑定变化，未清理";
                if(TrackingBusy(plan,target))throw new IOException();
                foreach(var (pin,file) in pins.Zip(target.Files)){
                    VerifyTrackingPin(pin,file,plan.Requested);
                    if(file.Metadata!=null){
                        Exec("CREATE TABLE IF NOT EXISTS tracking_render_history(token TEXT,ep INTEGER,data BLOB,PRIMARY KEY(token,ep))");
                        Exec("INSERT OR IGNORE INTO tracking_render_history VALUES($0,$1,$2)",token,target.Ep,file.Metadata);
                    }
                }
                ct.ThrowIfCancellationRequested();
                foreach(var pin in pins){
                    if(!SetTrackingDisposition(pin.SafeFileHandle,4,[1,0,0,0],4))throw new IOException();
                    marked++;
                }
                Exec("UPDATE tracking_cleanup SET files=files+$1,bytes=bytes+$2 WHERE token=$0",token,pins.Count,pins.Sum(p=>p.Length));
                return null;
            });
        }catch{
            // Keep the episode together if a later disposition fails or the
            // database transaction cannot commit its archived render receipt.
            for(int i=0;i<marked;i++)
                if(!SetTrackingDisposition(pins[i].SafeFileHandle,4,[0,0,0,0],4))
                    System.Diagnostics.Trace.TraceWarning("取消追踪清理撤销失败，需复核本集文件。");
            throw;
        }finally{foreach(var pin in pins)pin.Dispose();}
    }
}
