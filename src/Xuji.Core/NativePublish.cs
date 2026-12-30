using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

public sealed record NativePost(long Uid,long Collection,int Episode,string Title,string Sha256,long Aid,string Bvid,
    string Stage,DateTimeOffset Updated);
public sealed record NativeProgress(string Step,long Bytes=0,long Total=0){
    // The progress bar includes earlier, verified parts. Speed and activity
    // indicators must count only bytes confirmed in this transfer.
    public long ReusedBytes {get;init;}
    internal bool Submitting {get;init;}
    public long NewBytes=>Bytes>0?Bytes-Math.Clamp(ReusedBytes,0,Bytes):0;
}
// Only the publishing code before the durable "提交待核" boundary can issue this
// signal. The workspace must obtain a new account snapshot before a new attempt.
internal sealed class PreSubmitInterruption(long uid,long collection,int subject,int episode,string digest,
    NativePost? reservation,Exception cause) : IOException(cause is ArchiveRefreshRequiredException?
        "稿件或合集有变化，尚未发送最终投稿请求。":"传输中断，尚未发送最终投稿请求。",cause){
    internal bool RequiresDirectoryRefresh=>InnerException is ArchiveRefreshRequiredException;
    internal long Uid {get;}=uid;
    internal long Collection {get;}=collection;
    internal int Subject {get;}=subject;
    internal int Episode {get;}=episode;
    internal string Digest {get;}=digest;
    internal NativePost? Reservation {get;}=reservation;
}
internal sealed class UploadQuotaWaitException(long uid,DateTimeOffset until,Exception? cause=null)
    : InvalidOperationException($"本账号今日投稿额度已满，{until.ToLocalTime():yyyy-MM-dd HH:mm:ss} 后重新核对再投稿。",cause){
    internal long Uid {get;}=uid;
    internal DateTimeOffset Until {get;}=until;
}
public sealed partial class Store {
    // Only inspect the selected files. The caller holds the exact output open until submission.
    internal async Task RequirePublishQualityAsync(CreatorQueueItem item,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var encoder=ConfiguredEncoder();
        if(encoder==null||!EnvironmentCheck.Pair(encoder))
            throw new InvalidDataException("无法核对 1080p 分辨率，请先配置 FFmpeg 和 ffprobe。");
        await ProgrammeQuality.RequireFileAsync(item.File,encoder,ct).ConfigureAwait(false);
        string raw;
        string? expected;
        if(item.Revision is {} revision){
            if(revision.Input is not {} input)
                throw new InvalidDataException("旧修订缺少 1080p 原片核验记录，请从原片重新出片。");
            ProgrammeQuality.Require(input.Width,input.Height);
            raw=NativeReviewMedia.SourceFile(input.File);
            expected=input.Digest;
        }else if(item.Fresh?.Local is {} local){
            raw=local.Raw.Path;
            MediaEngine.RejectLinks(raw);
            if(local.HeldSplit is {} held){
                if(item.File!=raw||held.Digest!=item.Fresh.Digest||!held.Matches(local)||!FreshSplitRows(held.Hold.Uid).Contains(held))
                    throw new InvalidDataException("分 P 授权或原片已变化。");
                expected=held.Digest;
            }else{
                var proof=LocalEpisodeRender.Read(local,out _);
                if(proof==null||proof.OutputHash!=item.Fresh.Digest)
                    throw new InvalidDataException("本集原片与成片凭据已变化，未上传。");
                expected=proof.SourceHash;
            }
        }else if(item.Fresh is {} fresh){
            (raw,expected,_)=DeskClipIdentity(fresh.ShowId,fresh.Season,item.Episode,fresh.Intake,false);
        }else throw new InvalidDataException("缺少本集 1080p 原片核验依据，停止投稿。");
        using var pin=File.OpenRead(raw);
        var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
        var info=await new MediaEngine(encoder,probe).Probe(raw,ct).ConfigureAwait(false);
        ProgrammeQuality.Require(info.Width,info.Height);
        var digest=await MirrorHash(pin,ct).ConfigureAwait(false);
        if(expected!=null&&digest!=expected)throw new InvalidDataException("原片内容已变化，请重新核实本集素材。");
        var scan=await ProgrammeAdGuard.RequirePinned(pin,encoder,info,digest,ct).ConfigureAwait(false);
        if(scan.Caption is "简中" or "繁中" or "简繁"&&CreatorFreshProof.FormatTitle(item.Title,scan.Caption)!=item.Title){
            if(item.Revision is {PendingEdit:null,Edit:null} previous&&previous.Input?.Digest==digest)
                Atomic(()=>{
                    if(!NativeReviews(previous.Uid).Contains(previous))return false;
                    if(previous.Split==null)WriteReview(previous with{OutputCaption=scan.Caption});
                    else if(previous is {Action:NativeReview.ReplacedAction,CanSubmitRevision:true,PartList:not null}&&
                        previous.SubmittedTitle==item.Title&&previous.Output==item.File&&
                        item.Parts is {Length:>0} parts&&previous.PartList==JsonSerializer.Serialize(parts)&&
                        NativePosts(previous.Uid).Any(p=>ReceiptIdentityMatches(p,previous)))
                        WriteReview(previous with{SplitCaption=scan.Caption});
                    return true;
                });
            throw new InvalidDataException("当前实片字幕与待投标题不同，已停止本次提交，请重新排片。");
        }
    }

    void NativeTable()=>Exec("""
      CREATE TABLE IF NOT EXISTS native_posts(
        uid INTEGER NOT NULL,season INTEGER NOT NULL,ep INTEGER NOT NULL,title TEXT NOT NULL,digest TEXT NOT NULL,
        aid INTEGER NOT NULL,bvid TEXT NOT NULL,stage TEXT NOT NULL,updated TEXT NOT NULL,
        PRIMARY KEY(uid,season,ep), UNIQUE(uid,title), UNIQUE(uid,digest))
      """);
    public NativePost[] NativePosts(long uid){
        NativeTable();
        using var command=Cmd("SELECT * FROM native_posts WHERE uid=$0 ORDER BY updated DESC",uid);
        using var rows=command.ExecuteReader();
        var result=new List<NativePost>();
        while(rows.Read())result.Add(new(rows.GetInt64(0),rows.GetInt64(1),rows.GetInt32(2),rows.GetString(3),
            rows.GetString(4),rows.GetInt64(5),rows.GetString(6),rows.GetString(7),DateTimeOffset.Parse(rows.GetString(8))));
        return result.ToArray();
    }
    internal void ClaimPost(NativePost post,NativeReview? revision=null,NativeAutoSlot? linked=null,
        CreatorQueueItem? multipart=null,NativeTransferLease? lease=null)=>Atomic(()=>{
        NativeTable();
        if(PendingHistoricalEdits(post.Uid).Select(h=>(h.Target,h.Digest))
           .Concat(PendingHistoricalReposts(post.Uid).Select(h=>(h.Target,h.Digest)))
           .Any(h=>h.Target.Original.Title==post.Title||h.Digest==post.Sha256||
               h.Target.Collection==post.Collection&&(h.Target.Episode==post.Episode||
                   multipart?.PartOrigins?.Any(x=>x.Episode==h.Target.Episode)==true)))
            throw new InvalidDataException("本集历史原稿编辑尚在回查，未重复投稿。");
        if(revision!=null)ArchivePrevious(revision,post,linked);
        CheckPartSlot(post);
        using(var duplicate=Cmd("SELECT 1 FROM native_posts WHERE uid=$0 AND ((season=$1 AND ep=$2) OR title=$3 OR digest=$4)",
            post.Uid,post.Collection,post.Episode,post.Title,post.Sha256))
            if(duplicate.ExecuteScalar()!=null)throw new InvalidDataException("本账号已有同集、同标题或相同成片的任务，请先核对回执。");
        Exec("INSERT INTO native_posts VALUES($0,$1,$2,$3,$4,0,'',$5,$6)",post.Uid,post.Collection,post.Episode,
            post.Title,post.Sha256,post.Stage,post.Updated.ToString("O"));
        if(multipart!=null)ReserveSubmissionParts(post,multipart);
        if(lease!=null&&revision==null)RegisterTransferOwner(lease,post);
        else if(lease!=null&&revision is {NewSplitSubmission:true})RegisterSplitRevisionOwner(lease,post,revision);
        Event("NATIVE_RESERVED",$"{post.Uid} · {post.Collection} E{post.Episode}");return true;
    });
    internal NativePost AdvancePost(NativePost post,string next,long? aid=null,string? bv=null,NativeReview? revision=null,
        NativeReplacementOrigin? replaces=null,Action? beforeAdvance=null)=>Atomic(()=>{
        beforeAdvance?.Invoke();
        var saved=post with{Stage=next,Aid=aid??post.Aid,Bvid=bv??post.Bvid,Updated=DateTimeOffset.UtcNow};
        using var c=Cmd("""
          UPDATE native_posts SET aid=$0,bvid=$1,stage=$2,updated=$3
          WHERE uid=$4 AND season=$5 AND ep=$6 AND digest=$7 AND stage=$8 AND aid=$9 AND updated=$10
          """,saved.Aid,saved.Bvid,next,saved.Updated.ToString("O"),post.Uid,post.Collection,post.Episode,
          post.Sha256,post.Stage,post.Aid,post.Updated.ToString("O"));
        if(c.ExecuteNonQuery()!=1)throw new InvalidDataException("任务版本已变化，请刷新回执。");
        EndTransferOwner(post);
        if(post.Stage=="传输中"&&next=="提交待核")EndSplitClaim(post);
        if(post.Stage=="传输中"&&next=="未提交，待复核")
            InterruptPartJournal(post,saved.Updated.ToString("O"));
        if(next=="已受理"&&saved.Aid>0){
            ReviewTables();
            if(NativeReviews(saved.Uid).Any(x=>x.Aid==saved.Aid||x.Bvid==saved.Bvid))throw new InvalidDataException("平台回执重复，待复核。");
            var series=AcceptedSeriesRound(saved,revision);
            // The response can arrive after the operator revoked the policy.
            // Keep the submitted identity even when no new revision is allowed.
            bool unresolved=series==null&&(revision is {SeriesChoice:true} or {SeriesRound:not null}||
                revision==null&&HasSeriesReservation(saved));
            WriteReview(new(saved.Uid,saved.Collection,saved.Episode,saved.Aid,saved.Bvid,saved.Title,
                series?.Level??revision?.NextAttempt??0,false,unresolved?"整部分 P 回执待核":"待回查",""){
                    SeriesRound=series,SeriesChoice=unresolved,
                    SeriesToken=unresolved?revision?.SeriesRound?.Token??revision?.SeriesToken??SubmittedSeriesToken(saved):null,
                    Replaces=replaces,RestartAid=revision?.ReviewedRestart==true?0:revision?.RestartAid??0,
                    Reviewed=revision is {Reviewed:{} approved}?approved.BindAccepted(revision,saved):null,
                    PreviouslyPublic=revision?.HadPublicReceipt==true||revision==null&&PublicBeforeRemoval(saved)});
        }
        Event("NATIVE_STATE",$"{post.Collection} E{post.Episode} · {next}");return saved;
    });
}

public sealed partial class NativeCreator {
    const string UploadProfile="ugcfx/bup";
    const string UploadClientVersion="2.10.4.0";
    const string UploadClientBuild="2140000";
    static string Escape(string text)=>Uri.EscapeDataString(text);
    async Task<JsonElement> Post(string route,Func<string,object> body,CancellationToken ct){
        // Anti-forgery field issued to this client's own fresh login. Never copied from a browser.
        var form=jar.GetCookies(new Uri(Member))["bili_jct"]?.Value;
        if(string.IsNullOrEmpty(form))throw new InvalidDataException("当前登录未取得写入授权，已停止。");
        var url=Member+route+"?csrf="+Escape(form);
        using var request=new HttpRequestMessage(HttpMethod.Post,url){Content=JsonContent.Create(body(form))};
        var endpoint=request.RequestUri?.AbsolutePath??route;
        var root=await Send(site,request,ct);
        return Data(root,endpoint);
    }
    internal static string DeliveryAddress(string endpoint,string resource){
        if(endpoint.StartsWith("//"))endpoint="https:"+endpoint;
        if(!Uri.TryCreate(endpoint,UriKind.Absolute,out var host)||host.Scheme!="https"||!host.IsDefaultPort||
            host.UserInfo!=""||host.AbsolutePath!="/"||host.Query!=""||host.Fragment!=""||
            !(host.IdnHost.EndsWith(".bilivideo.com",StringComparison.OrdinalIgnoreCase)||
              host.IdnHost.EndsWith(".bilibili.com",StringComparison.OrdinalIgnoreCase))||
            !resource.StartsWith("upos://",StringComparison.Ordinal)||resource.Length>1024||
            resource[7..].Split('/').Any(s=>s is "" or "." or ".."||!s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_' or '.')))
            throw new InvalidDataException("非预期的上传存储地址。");
        return host.GetLeftPart(UriPartial.Authority)+"/"+resource[7..];
    }
    // The platform decides the part size (up to 64 MiB). Keep this independent
    // of the resident buffer. The caller owns the open file for the whole upload.
    sealed class PartContent(FileStream file,long start,int length,byte[] buffer,CancellationToken upload):HttpContent {
        internal bool SourceFailed{get;private set;}
        protected override bool TryComputeLength(out long value){value=length;return true;}
        protected override Task SerializeToStreamAsync(Stream target,System.Net.TransportContext? context)=>
            SerializeToStreamAsync(target,context,upload);
        protected override async Task SerializeToStreamAsync(Stream target,System.Net.TransportContext? context,CancellationToken cancellation){
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(cancellation,upload);
            var ct=linked.Token;
            ct.ThrowIfCancellationRequested();
            // The same source can be transferred by more than one worker. Do not
            // mutate the shared FileStream cursor: concurrent requests would read
            // another part and surface as intermittent SerializeToStreamAsync IO
            // failures. RandomAccess reads from the explicit offset instead.
            long position=start;
            for(int left=length;left>0;){
                var slice=buffer.AsMemory(0,Math.Min(left,buffer.Length));
                try{
                    int read=0;
                    while(read<slice.Length){
                        int n=await RandomAccess.ReadAsync(file.SafeFileHandle,slice[read..],position+read,ct).ConfigureAwait(false);
                        if(n<=0)throw new EndOfStreamException("分片源文件提前结束。");
                        read+=n;
                    }
                }catch(IOException){SourceFailed=true;throw;}
                await target.WriteAsync(slice,ct).ConfigureAwait(false);
                position+=slice.Length;
                left-=slice.Length;
            }
        }
    }
    // This helper is confined to the storage preparation/transfer path. The final
    // submission keeps Send and its durable uncertain-result fence unchanged.
    static async Task<JsonElement> TransferReply(NativeCreatorTransport.Endpoint client,HttpRequestMessage request,
        NativeTransferFailure stage,CancellationToken ct){
        using(request){
            var response=await client.SendAsync(request,ct).ConfigureAwait(false);
            if(stage==NativeTransferFailure.PreuploadNotConfirmed&&(int)response.StatusCode==406)
                throw await TicketRefusal(response,ct).ConfigureAwait(false); // owns the refused response
            using var owned=response;
            ct.ThrowIfCancellationRequested();
            if(stage==NativeTransferFailure.PreuploadNotConfirmed&&response.IsSuccessStatusCode)
                return await PreuploadReply(response,ct).ConfigureAwait(false);
            if(Challenge(response))throw VerificationResponse(response);
            if(!response.IsSuccessStatusCode){
                var wait=response.Headers.RetryAfter;
                DateTimeOffset? due=wait?.Date;
                if(wait?.Delta is {} delta){
                    var now=DateTimeOffset.UtcNow;
                    due=delta>=DateTimeOffset.MaxValue-now?DateTimeOffset.MaxValue:now+delta;
                }
                throw new NativeTransferException(stage,(int)response.StatusCode){RetryAfter=due};
            }
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
                new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=48});
            return json.RootElement.Clone();
        }
    }
    internal async Task<string> Transfer(FileStream stream,Action guard,IProgress<NativeProgress> progress,CancellationToken ct,
        bool verifiedParts=false,Action<long>? transferredCid=null,
        Action<long,string,bool>? journalMerge=null,Action? checkCompletedPrefix=null,Store? preuploadStore=null,
        Action? checkFirstClaim=null,NativePartCadence? cadence=null,
        NativeNextTicket? prepared=null,Action? prepareNext=null,NativePartTiming? timing=null){
        long total=stream.Length;
        if(total<=(verifiedParts?0:1024*1024)||stream.Position!=0)throw new NativeTransferException(NativeTransferFailure.InvalidSource);
        var identity=Account;
        var modified=File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        var name=Escape(Path.GetFileName(stream.Name));
        guard();
        async Task<JsonElement> SendTicket(){
            ct.ThrowIfCancellationRequested();
            progress.Report(new("正在向平台申请上传地址"));
            timing?.Requested();
            return await RequestFileTicket(name,total,ct).ConfigureAwait(false);
        }
        void VerifyTicket(){
            guard();
            if(!ReferenceEquals(identity,Account))throw new InvalidDataException("上传期间账号已变化，未继续传输。");
            checkFirstClaim?.Invoke();
            checkCompletedPrefix?.Invoke();
        }
        Task<JsonElement> ReadTicket(){
            if(preuploadStore==null&&transport.InjectedPeers)return SendTicket();
            if(preuploadStore==null||identity is not {Uid:>0})throw new InvalidDataException("预上传缺少本账号的持久化核对。");
            var schedule=(transport.InjectedPeers?FixtureSchedule:null)??NativePreuploadSchedule.Shared;
            return schedule.Request(preuploadStore,identity.Uid,VerifyTicket,SendTicket,progress,ct,verifiedParts,cadence);
        }
        JsonElement ticket;
        try{
            JsonElement? prefetched=prepared==null?null:await prepared.Take(stream,identity,cadence,VerifyTicket,ct).ConfigureAwait(false);
            if(prefetched!=null){
                if(preuploadStore==null||identity==null)throw new InvalidDataException("下一段取址缺少当前账号。");
                preuploadStore.CheckTicketUse(identity.Uid);
            }
            ticket=prefetched??await ReadTicket();
            timing?.Received(prefetched!=null);
        }
        catch(HttpRequestException error)when(checkCompletedPrefix!=null&&identity!=null&&!ct.IsCancellationRequested&&
            error is {StatusCode:null,HttpRequestError:HttpRequestError.ConnectionError}&&NativePartRetry.Interrupted(error)){
            // Only the next GET on this live call. No prior P, storage POST,
            // explicit refusal or final submission can be replayed here.
            progress.Report(new("预上传连接中断，保留已合并的 P，重新读取本段参数一次"));
            await Task.Delay(500,ct);
            ticket=await ReadTicket();
            timing?.Received(false);
        }
        string address;
        try{address=DeliveryAddress(S(ticket,"endpoint"),S(ticket,"upos_uri"));}
        catch(InvalidDataException){throw new NativeTransferException(NativeTransferFailure.InvalidStorageAddress);}
        var auth=S(ticket,"auth");
        if(N(ticket,"chunk_size") is not long block||block is <65536 or >67108864||
            N(ticket,"biz_id") is not long biz||biz<1||auth.Length is <1 or >8192||auth.Any(char.IsControl))
            throw new NativeTransferException(NativeTransferFailure.InvalidUploadParameters);
        HttpRequestMessage Part(HttpMethod method,string query,HttpContent? content=null){
            var msg=new HttpRequestMessage(method,address+"?"+query){Content=content};
            msg.Headers.Add("X-Upos-Auth",auth);
            return msg;
        }
        ct.ThrowIfCancellationRequested();
        // Sign-in, claims and permissions may have changed while the ticket GET
        // was in flight. Do not create a storage session for the old identity.
        if(preuploadStore!=null)VerifyTicket();
        ct.ThrowIfCancellationRequested();
        progress.Report(new("已取得上传地址，正在建立传输"));
        var start=await TransferReply(storage,Part(HttpMethod.Post,
            $"uploads=&output=json&profile={Escape(UploadProfile)}&filesize={total}&partsize={block}&biz_id={biz}"),
            NativeTransferFailure.UploadStartNotConfirmed,ct);
        var upload=S(start,"upload_id");
        if(upload.Length is <1 or >2048)throw new NativeTransferException(NativeTransferFailure.MissingUploadId);
        var id=Escape(upload);
        // A server error can also wrap a platform refusal. Only replay an
        // idempotent range with an empty or clearly generic error response.
        // Never inspect a POST here, and never log the response or upload URL.
        static async Task<bool> TemporaryRangeError(HttpResponseMessage response,CancellationToken ct){
            if((int)response.StatusCode is not (500 or 502 or 504)||
                response.Headers.Contains("Retry-After")||response.Headers.Contains("WWW-Authenticate")||
                response.Headers.Contains("Proxy-Authenticate")||response.Headers.Contains("Location")||
                response.Headers.Contains("cf-mitigated")||response.Headers.Contains("X-Bili-Status-Code")||
                response.Content.Headers.ContentLength>16384)return false;
            static bool Refusal(string value){
                string[] markers=["captcha","challenge","risk control","rate limit","too many requests","access denied",
                    "forbidden","unauthorized","authenticate","authentication","retry-after","登录","频率","限流","验证",
                    "风控","限制","权限","拒绝","额度","上限","401","403","407","412","429","503"];
                return markers.Any(term=>value.Contains(term,StringComparison.OrdinalIgnoreCase));
            }
            if(Refusal(response.ReasonPhrase??""))return false;
            if(response.Content.Headers.ContentLength==0)return true;
            var type=response.Content.Headers.ContentType?.MediaType;
            if(type!=null&&!type.StartsWith("text/",StringComparison.OrdinalIgnoreCase))return false;
            using var read=CancellationTokenSource.CreateLinkedTokenSource(ct);
            read.CancelAfter(TimeSpan.FromSeconds(2));
            try{
                await response.Content.LoadIntoBufferAsync(16384,read.Token).ConfigureAwait(false);
                var body=(await response.Content.ReadAsStringAsync(read.Token).ConfigureAwait(false)).Trim();
                if(body.Length==0)return true;
                if(body[0] is '{' or '['||Refusal(body))return false;
                if((int)response.StatusCode==500)
                    return body.Equals("Internal Server Error",StringComparison.OrdinalIgnoreCase)||
                        body.Equals("500 Internal Server Error",StringComparison.OrdinalIgnoreCase)||
                        body.Equals("HTTP 500 Internal Server Error",StringComparison.OrdinalIgnoreCase);
                return body.Contains("Bad Gateway",StringComparison.OrdinalIgnoreCase)||
                    body.Contains("Gateway Timeout",StringComparison.OrdinalIgnoreCase)||
                    body.Contains("Gateway Time-out",StringComparison.OrdinalIgnoreCase)||
                    body.Contains("网关超时")||body.Contains("网关错误");
            }catch(Exception e)when(!ct.IsCancellationRequested&&e is OperationCanceledException or HttpRequestException
                or IOException or InvalidOperationException or ArgumentException){return false;}
        }
        var bytes=new byte[64*1024];
        int chunks=checked((int)((total+block-1)/block));
        var parts=new List<object>();
        for(int i=0;i<chunks;i++){
            long offset=i*block;
            int size=(int)Math.Min(total-offset,block);
            var query=$"uploadId={id}&partNumber={i+1}&chunk={i}&chunks={chunks}&size={size}&start={offset}&end={offset+size}&total={total}";
            var route=new NativeCreatorTransport.UploadPart(i+1);
            // Both production callers hold this read-only handle with FileShare.Read
            // for the entire session. Replay just this range, never a POST.
            for(int retry=0;;retry++){
                ct.ThrowIfCancellationRequested();
                guard();
                if(!ReferenceEquals(identity,Account))throw new InvalidDataException("上传期间账号已变化，未提交。");
                if(retry!=0&&(stream.CanWrite||RandomAccess.GetLength(stream.SafeFileHandle)!=total||
                    File.GetLastWriteTimeUtc(stream.SafeFileHandle)!=modified))
                    throw new NativeTransferException(NativeTransferFailure.InvalidSource);
                if(retry==0&&i==chunks-1)prepareNext?.Invoke();
                var content=new PartContent(stream,offset,size,bytes,ct);
                content.Headers.ContentType=new("application/octet-stream");
                using var part=Part(HttpMethod.Put,query,content);
                HttpResponseMessage response;
                try{response=await transport.SendPartAsync(part,route,ct);}
                catch(Exception error)when(!ct.IsCancellationRequested&&identity!=null&&ReferenceEquals(identity,Account)&&
                    !content.SourceFailed&&NativePartRetry.PutInterrupted(error)){
                    guard();
                    ct.ThrowIfCancellationRequested();
                    if(retry==2)throw new NativeTransferException(NativeTransferFailure.ChunkInterrupted,part:i+1);
                    progress.Report(new($"第 {i+1} / {chunks} 分片连接中断，重试 {retry+1} / 2",offset,total));
                    await Task.Delay(retry==0?350:1000,ct);
                    continue;
                }
                using(response){
                    ct.ThrowIfCancellationRequested();
                    if(Challenge(response))throw VerificationResponse(response);
                    if((int)response.StatusCode is 500 or 502 or 504&&retry<2&&identity!=null&&ReferenceEquals(identity,Account)&&!content.SourceFailed&&!stream.CanWrite&&
                        await TemporaryRangeError(response,ct)){
                        int statusCode=(int)response.StatusCode;
                        response.Dispose();
                        ct.ThrowIfCancellationRequested();
                        guard();
                        progress.Report(new($"第 {i+1} / {chunks} 分片 HTTP {statusCode}，重试 {retry+1} / 2",offset,total));
                        await Task.Delay(statusCode==500?(retry==0?1000:3000):(retry==0?350:1000),ct);
                        continue;
                    }
                    if(!response.IsSuccessStatusCode)throw new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,(int)response.StatusCode,i+1);
                    parts.Add(new{partNumber=i+1,eTag=response.Headers.ETag?.Tag?.Trim('"')??"etag"});
                }
                break;
            }
            var step=i+1==chunks?"文件块已传完，等待平台合并确认":$"上传分片 {i+1} / {chunks}";
            progress.Report(new(step,offset+size,total));
        }
        guard();
        var filename=Path.GetFileNameWithoutExtension(new Uri(address).AbsolutePath);
        if(filename.Length==0)throw new NativeTransferException(NativeTransferFailure.MissingMediaId);
        timing?.Merging();
        journalMerge?.Invoke(biz,filename,false);
        var merged=await TransferReply(storage,Part(HttpMethod.Post,
            $"name={name}&uploadId={id}&biz_id={biz}&output=json&profile={Escape(UploadProfile)}",JsonContent.Create(new{parts})),
            NativeTransferFailure.MergeNotConfirmed,ct);
        if(N(merged,"OK")!=1)throw new NativeTransferException(NativeTransferFailure.MergeNotConfirmed);
        journalMerge?.Invoke(biz,filename,true);
        transferredCid?.Invoke(biz);
        return filename;
    }
    static ShowRow Permission(Store db,string collection,int episode=0,CreatorQueueItem? chosen=null,
        NativeAutoSlot? membership=null,NativePost? receipt=null){
        var owner=db.Shows().SingleOrDefault(s=>s.Season==collection);
        // Reconcile has already matched the public archive against this
        // receipt. A pause of new uploads cannot grant any other operation.
        bool Maintenance()=>chosen==null&&membership is {Continuous:true}&&receipt is {Aid:>0,Episode:>0}&&
            receipt.Episode==episode&&receipt.Collection.ToString()==collection&&
            membership.CoversEpisode(receipt.Collection,episode)&&
            membership.SameWorkflow(db,receipt.Uid,DateTimeOffset.UtcNow)&&
            db.NativePosts(receipt.Uid).Any(p=>NativeAutoSlot.SameReceiptOrMembership(receipt,p));
        bool Single()=>episode>0&&(chosen is {Revision:{SingleSplit:not null} row,ContinuousReview:{} run}&&
            row.Collection.ToString()==collection&&row.Episode==episode&&run.Grant.OwnsClaim(chosen)&&
            run.Grant.AllowsReview(row)&&db.SingleSplitAuthorized(row.Uid,row)||
            chosen is {PartOrigins:[{Fresh.Local:{HeldSplit:{} fresh} local}],Revision:null,ContinuousReview:{} flow}&&
            fresh.Collection==collection&&fresh.Raw.Episode==episode&&flow.Grant.OwnsClaim(chosen)&&
            flow.Grant.CoversFresh(local)&&db.FreshSplitRows(fresh.Hold.Uid).Contains(fresh)||
            membership is {Continuous:true}&&receipt!=null&&receipt.Collection.ToString()==collection&&receipt.Episode==episode&&
            (db.SingleSplitMembership(receipt,membership)||db.FreshSplitMembership(receipt,membership)));
        if(owner==null||!owner.Tracking||!owner.Download||!owner.Upload&&!Single()||db.IsShowRemoved(owner.Id)||
            db.MigrationExcluded(owner.Id)||db.BangumiFor(owner.Id) is not >0||
            db.ReviewBlocks().Any(h=>h.Show==owner.Id&&(h.Episode==0||h.Episode==episode))||
            db.Pauses().Any(x=>x.Paused&&(x.Scope=="upload"&&!Maintenance()||x.Scope=="show"&&x.Key==owner.Id)))
            throw new InvalidDataException("名单开关、绑定或复核状态不允许投稿。");
        return owner;
    }
    internal static async Task RecheckArchives(CreatorDirectory directory,Func<int,Task<string>> fetch,Action guard,NativeReview? linked=null){
        int count=directory.Videos.Length;
        if(count>10000||directory.Pages!=Math.Max(1,(count+49)/50))
            throw new InvalidDataException("稿件目录页数未核实，停止提交。");
        // Equal publication times may reorder rows across page boundaries. Match each
        // verified AID exactly once, keeping every other observed field unchanged.
        var expected=new Dictionary<long,DirectoryVideo>(count);
        var bvids=new HashSet<string>(StringComparer.Ordinal);
        foreach(var video in directory.Videos){
            if(video.Aid<=0||!expected.TryAdd(video.Aid,video)||!bvids.Add(video.Bvid))
                throw new InvalidDataException("原稿件目录存在重复或无效编号，停止提交。");
        }
        for(int index=1;index<=directory.Pages;index++){
            guard();
            using var response=JsonDocument.Parse(await fetch(index).ConfigureAwait(false));
            var page=response.RootElement;
            InvalidDataException Changed()=>new($"第 {index} 页稿件发生变化，停止提交并重新同步。");
            var rows=Field(page,"rows");
            if(N(page,"code")!=0||N(page,"total")!=count||rows.ValueKind!=JsonValueKind.Array||
                rows.GetArrayLength()!=Math.Min(50,count-(index-1)*50))throw Changed();
            foreach(var row in rows.EnumerateArray()){
                if(N(row,"aid") is not long id||!expected.Remove(id,out var before)||
                    S(row,"bvid")!=before.Bvid||S(row,"title")!=before.Title||N(row,"state")!=before.State||
                    Field(row,"reason").ValueKind is not (JsonValueKind.String or JsonValueKind.Undefined))throw Changed();
                var reason=S(row,"reason");
                if(linked!=null&&id==linked.Aid&&(reason!=linked.Reason||!NativeReview.TrafficAffected(0,reason)))
                    throw new InvalidDataException("传输期间原稿流量状态已经变化，停止关联修订。");
                if(reason!=before.Reason)throw Changed();
            }
        }
        if(expected.Count!=0)throw new InvalidDataException("复核时缺少稿件，停止提交。");
        guard();
    }
    public async Task<NativePost> PublishOne(string database,CreatorQueueItem item,long uid,int tid,
        bool original,string source,string expectedDigest,IProgress<NativeProgress> progress,CancellationToken ct,byte[]? cover=null){
        if(item.HistoricalCandidate!=null)throw new InvalidDataException("历史原稿必须按独立核实的补档通道处理。");
        try{
            return await PublishOnce(database,item,uid,tid,original,source,expectedDigest,progress,ct,cover);
        }catch(Exception ex)when(Account?.Uid==uid&&uid>0&&DailyQuotaReached(ex)){
            using var db=new Store(database);
            var until=db.StartUploadQuota(uid,DateTimeOffset.UtcNow,ex);
            throw new UploadQuotaWaitException(uid,until,ex);
        }
    }
    async Task<NativePost> PublishOnce(string database,CreatorQueueItem item,long uid,int tid,
        bool original,string source,string expectedDigest,IProgress<NativeProgress> progress,CancellationToken ct,byte[]? cover){
        item=NativePartUpload.Freeze(item);
        NativeSeriesTransfer? parallel=null;
        if(item.ContinuousReview is {} continuous){
            if(!continuous.Grant.OwnsClaim(item))throw new InvalidDataException("自动投稿领取记录已变化。");
            parallel=continuous.Grant.ParallelClaimFor(item);
            parallel?.Start();
            item=item with{ContinuousReview=(continuous.Grant,[..continuous.Accepted])};
        }
        if(NativePartUpload.Issue(item,expectedDigest) is {} issue)throw new InvalidDataException(issue);
        if(Account is not {} session||session.Uid!=uid||uid<=0||Directory is not {} directory||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Length==0||!long.TryParse(item.Collection,out var collection)||collection<=0||
            !members.TryGetValue(collection,out var group)||group.OnlySection==null||
            tid<=0||tid>99999||!Categories.Any(c=>c.Tid==tid)||!File.Exists(database)||!original&&(!Uri.TryCreate(source,UriKind.Absolute,out var origin)||
            origin.Scheme!="https"||origin.UserInfo!=""||source.Length>200))
            throw new InvalidDataException("账号、来源、分区或单节合集未核实。");
        using var db=new Store(database);
        bool seriesGate=item.Revision?.SingleSplit==null&&
            item.PartOrigins is not [{Fresh.Local.HeldSplit:not null}];
        void CheckPostingGates(){
            var now=DateTimeOffset.UtcNow;
            NativePreuploadGate.Check(db,uid);
            if(db.UploadQuotaUntil(uid,now) is {} due)throw new UploadQuotaWaitException(uid,due);
            if(db.SubmissionFrequencyUntil(uid,now) is {} until)
                // This is a local gate, never evidence of an add/v3 refusal.
                throw new InvalidDataException($"投稿频率等待中，{until.ToLocalTime():yyyy-MM-dd HH:mm:ss} 后复核。"){
                    Data={[holdKey]=true,[submissionFrequencyKey]=true}};
        }
        CheckPostingGates();
        if(seriesGate)db.RequireSeriesOpen(uid,collection);
        var generation=db.Control();
        var owner=Permission(db,item.Collection,item.Episode,item);
        int subject=db.NativeSubjectsFor(uid).GetValueOrDefault(owner.Id);
        if(subject<=0&&db.BangumiFor(owner.Id)>0)
            throw new InvalidDataException("历史投稿与当前 Bangumi 关联不一致，请核对原条目和合集，未上传。");
        if(subject<=0||item.Fresh is {} freshProof&&(freshProof.Subject!=subject||freshProof.ShowId!=owner.Id))
            throw new InvalidDataException("缺少与成片相符的 Bangumi 名单关联。");
        bool reserved=false;
        var initial=directory;
        bool staged=parallel!=null;
        bool renewable=item.ContinuousReview!=null&&item.BatchGate==null&&item.Revision==null&&
            item.HistoricalCandidate==null&&item.PartOrigins is null or {Length:1}&&
            NativeRepairPlan.Complete(initial);
        void Guard()=>VerifyScope(false);
        void BinaryGuard()=>VerifyScope(true);
        void VerifyScope(bool transferring){
            ct.ThrowIfCancellationRequested();
            if(seriesGate)db.RequireSeriesOpen(uid,collection);
            if(seriesGate&&!db.FreshModeCurrent(uid,item,collection))
                throw new ArchiveRefreshRequiredException(context:"当前普通稿已切换到分 P，等待按新方案重新排片");
            if(item.ContinuousReview!=null&&item.Revision is {} mode&&!db.CurrentRevisionMode(mode))
                throw new ArchiveRefreshRequiredException(context:"原稿修订的分 P 名单或授权已变化");
            if(item.PreparedSeriesToken is {} token&&(item.PartOrigins is not [var preparedOrigin]||
                SeriesPartRequest.For(db,uid,preparedOrigin)?.Token!=token))
                throw new InvalidDataException("预制分 P 的名单授权已变化，未继续投稿。");
            // During the binary phase the foreground lane may advance the
            // account snapshot. It may not change this claim, owner or grant.
            if(db.Control()!=generation||!ReferenceEquals(Account,session)||(!staged&&!ReferenceEquals(Directory,initial))||
               Permission(db,item.Collection,item.Episode,item)!=owner||db.BangumiFor(owner.Id)!=subject)
                throw new InvalidDataException("账号、目录或名单变化，停止提交。");
            if(parallel!=null&&(!ReferenceEquals(Account,session)||item.ContinuousReview is not {} flow||
               !ReferenceEquals(flow.Grant.ParallelClaimFor(item),parallel)||!flow.Grant.ValidAt(DateTimeOffset.UtcNow)||
               !flow.Grant.CoversEpisode(collection,item.Episode)||db.ManualUploadPaused()||
               db.ManualUploadQueue(uid).Any(x=>x.Collection==item.Collection&&x.Episode==item.Episode&&x.Removed)))
                throw new ArchiveRefreshRequiredException(context:"后台分 P 的授权、账号或队列已变化");
            CheckPostingGates();
            var age=DateTimeOffset.UtcNow-directory.Captured;
            if(transferring&&renewable&&reserved&&age>=TimeSpan.Zero&&item.ContinuousReview is {} active&&
               active.Grant.OwnsClaim(item)&&active.Grant.ValidAt(DateTimeOffset.UtcNow))return;
            if(age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40)){
                if(item.ContinuousReview==null||age<TimeSpan.Zero)throw new InvalidDataException("目录过期，请重新同步。");
                var expired=new ArchiveRefreshRequiredException(context:"传输准备或上传期间目录已过期");
                if(!reserved)throw new PreSubmitInterruption(uid,collection,subject,item.Episode,expectedDigest,null,expired);
                throw expired;
            }
        }
        CreatorQueueItem[] CheckCandidate(){
            Guard();
            var check=directory;
            if(item.Revision is {} prior){
                var splitRead=item.ContinuousReview?.Grant.SplitApproval(prior);
                if(prior.NewSplitSubmission&&(splitRead==null||item.ContinuousReview is not {} currentSplit||!currentSplit.Grant.OwnsClaim(item)||
                   !original||!reserved&&!db.NativePosts(uid).Contains(splitRead.Post)))
                    throw new ArchiveRefreshRequiredException(context:"原分 P 未完成本次另投核验");
                if(prior.SeriesRound!=null&&!reserved&&!db.AuthorizedSeriesRevision(prior))
                    throw new InvalidDataException("整部分 P 方案或原回执已变化，停止本次投稿。");
                if((prior.CanSubmitRevision||prior.RestartAid>0)&&(!(Store.AutomaticReview(prior,directory)||splitRead is {Deleted:true}&&
                    (reserved||db.ConfirmedRemovedSplit(splitRead.Post,prior,directory)))||NativeReview.SubmissionForbidden(prior.Reason)))
                    throw new InvalidDataException("换片后平台回执有变化，请先重新核对这一集。");
                if(prior.FinalSubmission&&!Store.AutomaticReview(prior,directory))
                    throw new InvalidDataException("第二档原稿未确认退回，停止末次投稿。");
                if(prior.Uid!=uid||prior.Collection!=collection||prior.Episode!=item.Episode||prior.SubmittedTitle!=item.Title||
                   prior.Output!=item.File||prior.Digest!=expectedDigest||!db.NativeReviews(uid).Contains(prior))
                    throw new InvalidDataException("修订成片与回执不匹配。");
                if(prior.CanSubmitLinked&&original&&item.LinkedGrant is {} linked&&linked.Includes(item)){
                    check=db.TrafficPreflight(prior,directory,linked);
                }else if(prior.CanSubmitRevision)check=db.RevisionDirectory(uid,directory,collection,prior);
                else throw new InvalidDataException("缺少本次修订回执和授权。");
            }
            var aliasIndex=NativeAlias.Index(db,directory);
            var aliases=aliasIndex.GetValueOrDefault(item.Collection)??[];
            void Plan(CreatorQueueItem candidate){
                var plan=item.PartOrigins is [{Fresh.Local.HeldSplit:{} single}]&&item.Revision==null
                    ?db.CheckSelectedSplit(check,candidate,aliasIndex,single)
                    :CreatorDirectoryPlan.Evaluate(check,candidate,aliases:aliases);
                if(plan.Action!="已匹配")throw new InvalidDataException(plan.Message);
            }
            Plan(item);
            if(item.Revision!=null)return [item];
            var current=NativeLibraryQueue.Build(db,directory,uid,ct,item).Snapshot;
            CreatorQueueItem CheckOriginal(CreatorQueueItem origin){
                if(item.Parts!=null){
                    if(Permission(db,item.Collection,origin.Episode,item)!=owner||origin.Fresh is not {} proof||
                       proof.Subject!=subject||proof.ShowId!=owner.Id)throw new InvalidDataException("分集名单或条目关联已改变。");
                    Plan(origin);
                }
                var row=current.Queue.Items.SingleOrDefault(x=>x.Collection==origin.Collection&&x.Episode==origin.Episode);
                if(row==null||row.Title!=origin.Title||row.File!=origin.File||row.FreshSha256!=origin.FreshSha256||
                    row.Fresh?.Local!=origin.Fresh?.Local||!row.Enabled||row.HasReceipt||row.Review||row.Replacement||
                    row.Upload!="pending"||row.Render!="done"||row.Throttled||row.RetryAt>DateTimeOffset.UtcNow||
                    row.CollectionEpisodes?.Contains(row.Episode)==true||
                    current.Queue.Items.Count(x=>x.Title==origin.Title||x.File==origin.File)!=1)
                    throw new InvalidDataException($"第 {origin.Episode} 话排片证据已变化。");
                return row;
            }
            return (item.PartOrigins??[item]).Select(CheckOriginal).ToArray();
        }
        var selected=CheckCandidate();
        var replaces=item.Revision is {} replacing?db.ReplacementOrigin(replacing,owner,subject,item.ContinuousReview?.Grant):null;
        if(item.Revision is {} replacement&&(replacement.RestartAid>0||replacement.Title!=item.Title)&&replaces==null)
            throw new InvalidDataException("本集换片后缺少原投稿关联，不会提交。");
        if(item.Revision?.Restricted==true&&replaces?.Kind!=NativeTrafficEdit.Linked)
            throw new InvalidDataException("缺少唯一原稿关联，保留旧稿。");
        using var reviewedInput=db.PinReviewedInput(item.Revision);
        using var upload=await NativePartUpload.OpenAsync(item,expectedDigest,db,selected,Guard,progress,ct);
        Guard();
        progress.Report(new($"核对第 {item.Episode} 话中文简介 · 查询及翻译最多等待 5 秒"));
        var synopsis=await BangumiSynopsis.UploadEpisodeAsync(subject,item.Episode,SynopsisLookup,ct);
        var description=synopsis.Text;
        Guard();
        progress.Report(new(synopsis.Note));
        // Only known transient transport errors and explicit directory-refresh
        // signals may defer before the durable final-submit boundary. Ordinary
        // validation and permission failures must retain their blocking behavior.
        bool Interrupted(Exception error)=>!ct.IsCancellationRequested&&Account?.Uid==uid&&ReferenceEquals(Directory,initial)&&
            RecoverablePreSubmit(error);
        PreSubmitInterruption Deferred(Exception error,NativePost? pending)=>
            new(uid,collection,subject,item.Episode,expectedDigest,pending,error);
        try{await Identity(ct);}
        catch(Exception error)when(Interrupted(error)){throw Deferred(error,null);}
        Guard();
        var receipt=new NativePost(uid,collection,item.Episode,item.Title,expectedDigest,0,"","传输中",DateTimeOffset.UtcNow);
        using var lifetime=NativeTransferLease.Begin(database,uid);
        db.ClaimPost(receipt,item.Revision,item.LinkedGrant??item.ContinuousReview?.Grant,item.Parts==null?null:item,
            item.ContinuousReview is {Grant.Continuous:true}&&item.HistoricalRepost==null?lifetime:null);
        reserved=true;
        using var turn=item.BatchGate?.CreateTurn(item);
        string[] filenames;
        string? videoCover=null;
        try{
            var journal=item.Parts is {Length:>1} manifest?new NativePartJournal(db,receipt,manifest):null;
            filenames=await upload.TransferAsync(this,BinaryGuard,progress,ct,journal);
            if(item.Parts is {Length:>1} parts)
                db.RecordPartCids(receipt,parts,upload.TransferredCids);
            if(cover!=null){
                BinaryGuard();
                progress.Report(new("正在上传选定的视频封面"));
                videoCover=await UploadCoverAsync(cover,ct);
            }
            if(turn!=null)await turn.EnterAsync(ct);
            if(parallel!=null){
                progress.Report(new("分 P 全部传完，等待核对目录和提交"));
                await parallel.AwaitCommit(ct).ConfigureAwait(false);
                BinaryGuard();
                // The foreground turn is now ours. Rebase only to a complete
                // index on this same account. Repeat the candidate, accepted
                // receipts, live archive and membership checks below.
                if(!parallel.Committing||RefreshingDirectory||Directory is not {} current||
                   !NativeRepairPlan.Complete(current)||current.Captured<initial.Captured||
                   item.ContinuousReview is not {} flow||!flow.Grant.SameScope(db,uid,DateTimeOffset.UtcNow)||
                   flow.Grant.SelectedCategory is not {} category||category.Tid!=tid||!Categories.Contains(category)||
                   !members.TryGetValue(collection,out var latest)||latest.OnlySection!=group.OnlySection||
                   latest.Title!=group.Title||latest.Members==null)
                    throw new ArchiveRefreshRequiredException(context:"分 P 传输后目录、分区或目标小节待复核");
                group=latest;
                initial=directory=current;
                item=item with{ContinuousReview=(flow.Grant,flow.Grant.AcceptedThisRun)};
                staged=false;
                Guard();
            }
            async Task Renew(){
                progress.Report(new("保留本次传输，重新核对完整稿件目录和目标合集"));
                directory=await RefreshUploadEvidence(initial,collection,BinaryGuard,ct,db,receipt,item);
                Guard();
            }
            if(renewable&&DateTimeOffset.UtcNow-directory.Captured>=TimeSpan.FromMinutes(38))await Renew();
            CheckCandidate();
            await Identity(ct);
            // Check for an intervening upload or changed status, not only membership.
            if(item.ContinuousReview!=null){
                progress.Report(new("正在核对近期稿件、本集回执与目标合集"));
                Task Confirm()=>RecheckContinuousArchives(directory,n=>Page("videos",n,0,ct),
                    p=>ReadOwnArchiveAsync(p,ct),Guard,db,receipt,item);
                try{await Confirm();}
                catch(ArchiveRefreshRequiredException ex)when(ex.CountDropped&&renewable&&ReferenceEquals(directory,initial)){
                    await Renew();
                    CheckCandidate();
                    await Confirm();
                }
            }else{
                progress.Report(new("正在逐页复核全部稿件，防止重复投稿"));
                if(item.BatchGate is {} batch)await batch.RecheckAsync(directory,n=>Page("videos",n,0,ct),Guard);
                else await RecheckArchives(directory,n=>Page("videos",n,0,ct),Guard,item.Revision?.Restricted==true?item.Revision:null);
            }
            var expectedMembers=group.Members!;
            if(item.ContinuousReview!=null&&Volatile.Read(ref inFlightMembership) is {} inFlight&&inFlight.SameUpload(item))
                expectedMembers=await inFlight.Seal(expectedMembers,ct);
            var fresh=item.ContinuousReview==null?await ReadMembers(collection,ct):
                await ReadUploadMembers(()=>ReadMembers(collection,ct),async ()=>{
                    Guard();
                    progress.Report(new("目标合集暂时不可读（21107），保留已传文件，30 秒后复核账号和稿件"));
                    await Task.Delay(TimeSpan.FromSeconds(30),ct);
                    Guard();
                    await Identity(ct);
                    Guard();
                    await RecheckContinuousArchives(directory,n=>Page("videos",n,0,ct),
                        p=>ReadOwnArchiveAsync(p,ct),Guard,db,receipt,item);
                    Guard();
                });
            if(fresh.OnlySection!=group.OnlySection||fresh.Title!=group.Title||fresh.Members==null||!fresh.Members.SequenceEqual(expectedMembers)){
                if(item.ContinuousReview!=null)throw new ArchiveRefreshRequiredException(context:$"合集 {collection} 的分区、标题或成员有变化");
                throw new InvalidDataException("上传期间合集发生变化，不提交。");
            }
            if(seriesGate&&item.ContinuousReview!=null)
                await CheckSeriesBeforeCommit(db,uid,collection,item.Episode,ct);
            if(item.Revision is {NewSplitSubmission:true} priorSplit){
                progress.Report(new("再次核对分 P 原稿、审核说明和视频顺序，确认只提交这一条新稿"));
                await ConfirmSplitSubmission(db,item,directory,priorSplit,Guard,ct);
            }else if(item.Revision is {ReviewedRestart:true} reviewedRow){
                progress.Report(new("再次确认原稿编辑权限、媒体编号和退回原因"));
                await ConfirmReviewedDenial(db,item,directory,reviewedRow,Guard,ct);
            }else if(item.Revision is {ManualSource:not null,SeriesRound:{} acceptedRound} correctedRow){
                Guard();
                if(item.ContinuousReview is not {} correctedRun||!correctedRun.Grant.IsEditUnavailable(correctedRow)||
                   db.PreviousForCleanup(uid).SingleOrDefault(p=>p.Aid==correctedRow.Aid) is not {} originalPost||
                   directory.Videos.SingleOrDefault(v=>v.Aid==correctedRow.Aid) is not {} oldVideo||
                   System.Text.Json.JsonSerializer.Deserialize<long[]>(acceptedRound.Cids) is not {Length:>1} originalIds)
                    throw new ArchiveRefreshRequiredException(context:"换片原稿或编辑权限待核");
                progress.Report(new("再次确认原稿仍不能换源，核对全部分 P 编号"));
                var data=await ReadForArchiveGuard(()=>Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(originalPost.Bvid),ct));
                if(ReadEditTarget(data,originalPost,correctedRow,oldVideo,out _,out _,seriesSource:originalIds)!=NativeEditOutcome.Unavailable)
                    throw new ArchiveRefreshRequiredException(context:"原稿编辑权限、分段或审核说明有变化，不提交新稿");
            }
            Guard();
            if(item.ContinuousReview is {} run&&(!run.Grant.OwnsClaim(item)||!run.Grant.SameScope(db,uid,DateTimeOffset.UtcNow)))
                throw new InvalidDataException("自动投稿授权已变化，未提交。");
            progress.Report(new("分片合并完成，正在提交"){Submitting=true});
            // Recheck under the write lock so a concurrent hold committed
            // before this claim crosses the POST boundary cannot be missed.
            receipt=db.AdvancePost(receipt,"提交待核",beforeAdvance:Guard);
        }catch(Exception refusal)when(DailyQuotaReached(refusal)&&ResponseEndpoint(refusal)!="/preupload"){
            db.ReleaseQuotaReservation(receipt,item.Revision,refusal,DateTimeOffset.UtcNow);
            throw;
        }catch(Exception failure){
            NativePost? pending=null;
            if(item.Revision is {NewSplitSubmission:true} split&&item.ContinuousReview is {Grant.Continuous:true})
                pending=db.InterruptSplitRevision(receipt,split);
            else if(item.Revision is {} revision)db.CancelRevisionTransfer(receipt,revision);
            else pending=db.AdvancePost(receipt,"未提交，待复核");
            if(failure is NativeTransferException{PreuploadRefused406:true} refused&&item.Parts is not {Length:>1})
                db.RememberPartRefusal(receipt,1,1,refused.RetryAfter);
            if(Interrupted(failure))throw Deferred(failure,pending);
            throw;
        }
        JsonElement result;
        try{
            result=await Post("/x/vu/web/add/v3",csrf=>BuildSubmission(item,Categories.Single(x=>x.Tid==tid),
                original,source,filenames,videoCover,csrf,description),ct);
        }catch(Exception refusal)when(SubmissionFrequencyRestricted(refusal)){
            db.RecordSubmissionFrequencyRefusal(receipt,refusal,item.Revision);
            throw;
        }catch(Exception refusal)when(DailyQuotaReached(refusal)){
            // Timeouts, transport errors and ambiguous replies stay fenced.
            db.ReleaseQuotaReservation(receipt,item.Revision,refusal,DateTimeOffset.UtcNow);
            throw;
        }
        var bv=S(result,"bvid");
        if(N(result,"aid") is not long aid||aid<=0||bv.Length!=12||!bv.StartsWith("BV")||!bv.All(char.IsAsciiLetterOrDigit))
            throw new InvalidDataException("未获得完整平台回执，已阻断重投。");
        var saved=db.AdvancePost(receipt,"已受理",aid,bv,item.Revision,replaces);
        turn?.Accepted(saved);
        return saved;
    }
    internal static bool RecoverablePreSubmit(Exception error)=>error is not NativePreuploadWait&&!RequiresPause(error)&&!NeedsLogin(error)&&
        (error is NativeTransferException {CanDefer:true} or ArchiveRefreshRequiredException||
         CreatorReadRecovery.Temporary(error)||LocalProxyRefused(error));
    internal static System.Text.Json.Nodes.JsonObject BuildSubmission(CreatorQueueItem item,NativeCategory category,
        bool original,string source,string filename,string? videoCover,string csrf,string description="")=>
        BuildSubmission(item,category,original,source,[filename],videoCover,csrf,description);
    internal static System.Text.Json.Nodes.JsonObject BuildSubmission(CreatorQueueItem item,NativeCategory category,
        bool original,string source,string[] filenames,string? videoCover,string csrf,string description=""){
        if(filenames.Length!=(item.Parts?.Length??1)||filenames.Length==0||filenames.Any(string.IsNullOrWhiteSpace)||
           filenames.Distinct(StringComparer.Ordinal).Count()!=filenames.Length)
            throw new InvalidDataException("上传回执中的分 P 数量或媒体编号不符，未提交。");
        var desc=BangumiSynopsis.CheckedEpisodeText(description);
        var videos=filenames.Select((filename,index)=>new{filename,title=item.Parts?[index].Title??item.Title,desc=""}).ToArray();
        var payload=JsonSerializer.SerializeToNode(new{
            copyright=original?1:2,source=original?"":source,tid=category.Tid,title=item.Title,desc,tag=CreatorTitles.DefaultTags(item.Show),
            videos,is_only_self=0,csrf
        })!.AsObject();
        if(videoCover!=null)payload["cover"]=videoCover;
        if(category.ModernId is int modern)payload["human_type2"]=modern;
        return payload;
    }
}
