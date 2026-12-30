using System.Security.Cryptography;

namespace Xuji.Core;

// One claim and one platform submission. Hold every validated output open
// until the final acknowledgement, including the wait for a batch turn.
internal sealed class NativePartUpload : IDisposable {
    readonly List<FileStream> files=[];
    readonly List<long> cids=[];
    internal long[] TransferredCids=>[..cids];
    long total;
    readonly Store preuploadStore;
    NativePartUpload(Store db)=>preuploadStore=db;
    public void Dispose(){
        foreach(var stream in files)stream.Dispose();
        files.Clear();
    }
    internal static CreatorQueueItem Freeze(CreatorQueueItem item)=>item.Parts==null?item:
        item with{Parts=[..item.Parts],PartOrigins=item.PartOrigins?.ToArray()};
    internal static string? ReceiptDigest(CreatorQueueItem item)=>
        item.FreshSha256??item.Revision?.Digest??item.Parts?.FirstOrDefault()?.Sha256;

    // Pure metadata checks for the UI. File opening, probing and hashing take
    // place on the submission path and never block a picker or repaint.
    internal static string? Issue(CreatorQueueItem item,string expected){
        if(item.BatchGate!=null&&item.Revision!=null)return "修订稿需单独核对原稿，不加入并发批次。";
        if(item.Parts is not {} parts)return item.PartOrigins==null&&item.Revision?.Split==null?null:"缺少分 P 清单，请重新排片。";
        if(parts.Length==0||parts[0]==null||parts[0].File!=item.File||parts[0].Sha256!=expected||
           item.FreshSha256!=null&&item.FreshSha256!=expected)return "第 1 P 与确认的成片或指纹不一致。";
        var origins=item.PartOrigins;
        if(item.Revision is {} review){
            if(origins!=null||review.Output!=item.File||review.Digest!=expected||item.BatchGate!=null)
                return "修订稿与分 P 成片不一致，请重新核对。";
        }else if(origins==null||origins.Length==0||origins.Length!=1&&origins.Length!=parts.Length)
            return "分 P 缺少完整的原集关联。";
        bool grouped=origins is {Length:>1};
        var episodes=new HashSet<int>();
        if(origins!=null){
            for(int i=0;i<origins.Length;i++){
                var origin=origins[i];
                if(origin==null||origin.Parts!=null||origin.PartOrigins!=null||origin.Revision!=null||
                   origin.Show!=item.Show||origin.Collection!=item.Collection||origin.Episode<=0||
                   !episodes.Add(origin.Episode)||i==0&&origin.Episode!=item.Episode||origin.Fresh==null)
                    return "原集关联重复，或作品、合集、集号不一致。";
            }
        }
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hashes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels=new HashSet<string>(StringComparer.Ordinal);
        double end=0;
        for(int i=0;i<parts.Length;i++){
            if(parts[i] is not {} part||part.Number!=i+1||string.IsNullOrWhiteSpace(part.Title)||
               part.Title!=part.Title.Trim()||part.Title.Any(char.IsControl)||!labels.Add(part.Title))
                return $"第 {i+1} P 的序号或标题异常。";
            if(string.IsNullOrWhiteSpace(part.File)||!Path.IsPathFullyQualified(part.File)||
               !Path.GetExtension(part.File).Equals(".mp4",StringComparison.OrdinalIgnoreCase)||!paths.Add(part.File)||
               part.Sha256 is not {Length:64}||!part.Sha256.All(char.IsAsciiHexDigit)||!hashes.Add(part.Sha256))
                return $"第 {i+1} P 文件路径或指纹无效、重复。";
            if(part.UploadedCid!=0||part.EncodedSeconds<0||!double.IsFinite(part.EncodedSeconds)||
               !double.IsFinite(part.Start)||part.Start<0||!double.IsFinite(part.Duration)||part.Duration<0||
               !double.IsFinite(part.Start+part.Duration))return $"第 {i+1} P 时间范围异常。";
            if(grouped){
                var source=origins![i];
                if(part.File!=source.File||part.Sha256!=source.FreshSha256||part.Start!=0)
                    return $"第 {i+1} P 与原集成片顺序或指纹不一致。";
            }else if(part.Duration<=0||Math.Abs(part.Start-end)>.001)
                return $"第 {i+1} P 正片区间不连续。";
            end=part.Start+part.Duration;
        }
        return null;
    }

    internal static async Task<NativePartUpload> OpenAsync(CreatorQueueItem item,string expected,Store db,
        CreatorQueueItem[] originals,Action guard,IProgress<NativeProgress> progress,CancellationToken ct){
        if(Issue(item,expected) is {} issue)throw new InvalidDataException(issue);
        var upload=new NativePartUpload(db);
        try{
            var count=item.Parts?.Length??1;
            for(int i=0;i<count;i++){
                ct.ThrowIfCancellationRequested();
                var path=item.Parts?[i].File??item.File;
                string full=ShelfFiles.Sample(Path.GetDirectoryName(path)!,Path.GetFileName(path));
                if(item.Parts!=null&&!string.Equals(full,path,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"第 {i+1} P 文件路径未经核实。");
                var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read,1,
                    FileOptions.Asynchronous|FileOptions.SequentialScan);
                upload.files.Add(stream);
                if(item.Parts!=null&&!Store.PartIsLocal(stream))throw new InvalidDataException($"第 {i+1} P 不是独立的本机成片。");
                // A short final cut can be just one frame. Keep the ordinary
                // whole-episode guard, and verify all cuts below before sending.
                if(stream.Length<=0||stream.Length<=1024*1024&&
                   !(count>1&&item.PartOrigins is not {Length:>1}&&item.Parts![i].Duration>0))
                    throw new InvalidDataException($"第 {i+1} P 文件过小，未上传。");
                upload.total=checked(upload.total+stream.Length);
            }
            progress.Report(new("正在核对原片和成片的 1080p 最低分辨率"));
            var verified=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var origin in originals){
                guard();
                await db.RequirePublishQualityAsync(origin,ct).ConfigureAwait(false);
                verified.Add(origin.File);
            }
            for(int i=0;i<count;i++){
                guard();
                var stream=upload.files[i];
                if(item.Parts!=null)progress.Report(new($"核对第 {i+1}/{count} P 分辨率和指纹"));
                if(!verified.Contains(stream.Name)){
                    if(db.ConfiguredEncoder() is not {} encoder||!EnvironmentCheck.Pair(encoder))
                        throw new InvalidDataException("未配置 FFmpeg 和 ffprobe，无法核验分 P。");
                    await ProgrammeQuality.RequireFileAsync(stream.Name,encoder,ct).ConfigureAwait(false);
                }
                var actual=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct).ConfigureAwait(false));
                if(actual!=(item.Parts?[i].Sha256??expected)||i==0&&item.FreshSha256!=null&&actual!=item.FreshSha256)
                    throw new InvalidDataException($"第 {i+1} P 文件指纹变化，未上传。");
                stream.Position=0;
            }
            return upload;
        }catch{
            upload.Dispose();
            throw;
        }
    }
    internal sealed class PartProgress(IProgress<NativeProgress> report,long total,long sent,int index,int count,long reused):IProgress<NativeProgress>{
        public void Report(NativeProgress update)=>report.Report(new($"第 {index}/{count} P · {update.Step}",sent+update.Bytes,total){
            ReusedBytes=reused
        });
    }
    internal async Task<string[]> TransferAsync(NativeCreator creator,Action guard,IProgress<NativeProgress> progress,CancellationToken ct,
        NativePartJournal? journal=null){
        var session=creator.Account;
        void Check(){
            ct.ThrowIfCancellationRequested();
            guard();
            if(!ReferenceEquals(session,creator.Account))
                throw new InvalidDataException("本次上传的登录会话已经变化，未继续传输。");
        }
        var result=new string[files.Count];
        long sent=0;
        Check();
        int first=journal?.Restore(cids,result)??0;
        if(first>0){
            sent=files.Take(first).Sum(f=>f.Length);
            progress.Report(new(first==files.Count?$"已核对全部 {first} P，正在复查稿件和合集":
                $"已核对 {first} 个合并回执，从第 {first+1} P 接续",sent,total){ReusedBytes=sent});
            Check();
        }
        long reused=sent;
        var cadence=files.Count>1?new NativePartCadence():null;
        NativeNextTicket? ahead=null;
        try{
            for(int i=first;i<files.Count;i++){
                Check();
                var reporter=files.Count==1?progress:new PartProgress(progress,total,sent,i+1,files.Count,reused);
                var timing=new NativePartTiming();
                await using var current=ahead;
                ahead=null;
                void Early(){
                    if(i+1>=files.Count||session is not {} owner||cadence?.Following() is not {} sequence)return;
                    // Reserve only if immediately eligible. No SQLite access
                    // to the active connection after the GET has yielded.
                    void BeforeNext(){
                        Check();
                        if(i==0)journal?.CheckFirstClaim();
                        else journal?.CheckPrefix(i,cids,result);
                    }
                    ahead=new(creator,owner,files[i+1],preuploadStore,BeforeNext,sequence,reporter,ct);
                }
                try{
                    result[i]=await creator.Transfer(files[i],Check,reporter,ct,files.Count>1,cids.Add,
                        journal==null?null:(cid,media,done)=>journal.Merge(i,cid,media,done),
                        journal==null||i==0?null:()=>journal.CheckPrefix(i,cids,result),preuploadStore,
                        journal!=null&&i==0?journal.CheckFirstClaim:null,cadence,current,Early,timing).ConfigureAwait(false);
                }catch(NativeTransferException error){
                    error.Locate(i+1,files.Count);
                    if(error.PreuploadRefused406)journal?.Refused(i,error.RetryAfter);
                    throw;
                }
                Check();
                if(Array.IndexOf(result,result[i])!=i)throw new InvalidDataException("分 P 媒体编号重复，未提交。");
                cadence?.Confirmed();
                sent+=files[i].Length;
                journal?.RecordTiming(i,timing);
            }
            return result;
        }finally{
            if(ahead!=null)await ahead.DisposeAsync().ConfigureAwait(false);
        }
    }
}

public sealed partial class Store {
    internal static bool PartIsLocal(FileStream stream)=>SingleLocalMedia(stream);
}
