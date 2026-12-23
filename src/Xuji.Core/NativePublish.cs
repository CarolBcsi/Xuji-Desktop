using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

public sealed record NativePost(long Uid,long Collection,int Episode,string Title,string Sha256,long Aid,string Bvid,
    string Stage,DateTimeOffset Updated);
public sealed record NativeProgress(string Step,long Bytes=0,long Total=0);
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
        if(item.Revision is {} revision){
            if(revision.Input is not {} input)
                throw new InvalidDataException("旧修订缺少 1080p 原片核验记录，请从原片重新出片。");
            ProgrammeQuality.Require(input.Width,input.Height);
            raw=NativeReviewMedia.SourceFile(input.File);
        }else if(item.Fresh?.Local is {} local){
            raw=local.Raw.Path;
            MediaEngine.RejectLinks(raw);
        }else if(item.Fresh is {} fresh){
            raw=DeskClipIdentity(fresh.ShowId,fresh.Season,item.Episode,fresh.Intake,false).Path;
        }else throw new InvalidDataException("缺少本集 1080p 原片核验依据，停止投稿。");
        using var pin=File.OpenRead(raw);
        await ProgrammeQuality.RequireFileAsync(raw,encoder,ct).ConfigureAwait(false);
        if(item.Revision?.Input?.Digest is {} expected&&await MirrorHash(pin,ct).ConfigureAwait(false)!=expected)
            throw new InvalidDataException("修订原片内容已变化，请重新核实本集素材。");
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
        CreatorQueueItem? multipart=null)=>Atomic(()=>{
        NativeTable();
        if(revision!=null)ArchivePrevious(revision,post,linked);
        CheckPartSlot(post);
        using(var duplicate=Cmd("SELECT 1 FROM native_posts WHERE uid=$0 AND ((season=$1 AND ep=$2) OR title=$3 OR digest=$4)",
            post.Uid,post.Collection,post.Episode,post.Title,post.Sha256))
            if(duplicate.ExecuteScalar()!=null)throw new InvalidDataException("本账号已有同集、同标题或相同成片的任务，请先核对回执。");
        Exec("INSERT INTO native_posts VALUES($0,$1,$2,$3,$4,0,'',$5,$6)",post.Uid,post.Collection,post.Episode,
            post.Title,post.Sha256,post.Stage,post.Updated.ToString("O"));
        if(multipart!=null)ReserveSubmissionParts(post,multipart);
        Event("NATIVE_RESERVED",$"{post.Uid} · {post.Collection} E{post.Episode}");return true;
    });
    internal NativePost AdvancePost(NativePost post,string next,long? aid=null,string? bv=null,NativeReview? revision=null,
        NativeReplacementOrigin? replaces=null)=>Atomic(()=>{
        var saved=post with{Stage=next,Aid=aid??post.Aid,Bvid=bv??post.Bvid,Updated=DateTimeOffset.UtcNow};
        using var c=Cmd("""
          UPDATE native_posts SET aid=$0,bvid=$1,stage=$2,updated=$3
          WHERE uid=$4 AND season=$5 AND ep=$6 AND digest=$7 AND stage=$8 AND aid=$9 AND updated=$10
          """,saved.Aid,saved.Bvid,next,saved.Updated.ToString("O"),post.Uid,post.Collection,post.Episode,
          post.Sha256,post.Stage,post.Aid,post.Updated.ToString("O"));
        if(c.ExecuteNonQuery()!=1)throw new InvalidDataException("任务版本已变化，请刷新回执。");
        if(next=="已受理"&&saved.Aid>0){
            ReviewTables();
            if(NativeReviews(saved.Uid).Any(x=>x.Aid==saved.Aid||x.Bvid==saved.Bvid))throw new InvalidDataException("平台回执重复，待复核。");
            WriteReview(new(saved.Uid,saved.Collection,saved.Episode,saved.Aid,saved.Bvid,saved.Title,
                revision==null||revision.Passed?0:revision.Attempt+1,false,"待回查",""){
                    Replaces=replaces,RestartAid=revision?.RestartAid??0});
        }
        Event("NATIVE_STATE",$"{post.Collection} E{post.Episode} · {next}");return saved;
    });
}

public sealed partial class NativeCreator {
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
                int read=0;
                while(read<slice.Length){
                    int n=await RandomAccess.ReadAsync(file.SafeFileHandle,slice[read..],position+read,ct).ConfigureAwait(false);
                    if(n<=0)throw new EndOfStreamException("分片源文件提前结束。");
                    read+=n;
                }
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
        using(request)
        using(var response=await client.SendAsync(request,ct).ConfigureAwait(false)){
            ct.ThrowIfCancellationRequested();
            if((int)response.StatusCode is 403 or 412 or 429)throw PlatformPause();
            if(!response.IsSuccessStatusCode)throw new NativeTransferException(stage,(int)response.StatusCode);
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
                new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=48});
            return json.RootElement.Clone();
        }
    }
    internal async Task<string> Transfer(FileStream stream,Action guard,IProgress<NativeProgress> progress,CancellationToken ct,
        bool verifiedParts=false){
        long total=stream.Length;
        if(total<=(verifiedParts?0:1024*1024)||stream.Position!=0)throw new NativeTransferException(NativeTransferFailure.InvalidSource);
        var name=Escape(Path.GetFileName(stream.Name));
        guard();
        var ticket=await TransferReply(site,new(HttpMethod.Get,Member+$"/preupload?r=upos&profile=ugcupos%2Fbup&ssl=1&name={name}&size={total}"),
            NativeTransferFailure.PreuploadNotConfirmed,ct);
        if(N(ticket,"code") is long status&&status!=0)Data(ticket);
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
        var start=await TransferReply(storage,Part(HttpMethod.Post,"uploads&output=json"),NativeTransferFailure.UploadStartNotConfirmed,ct);
        var upload=S(start,"upload_id");
        if(upload.Length is <1 or >2048)throw new NativeTransferException(NativeTransferFailure.MissingUploadId);
        var id=Escape(upload);
        var bytes=new byte[64*1024];
        int chunks=checked((int)((total+block-1)/block));
        var parts=new List<object>();
        for(int i=0;i<chunks;i++){
            ct.ThrowIfCancellationRequested();
            guard();
            long offset=i*block;
            int size=(int)Math.Min(total-offset,block);
            using var part=Part(HttpMethod.Put,$"uploadId={id}&partNumber={i+1}&chunk={i}&chunks={chunks}&size={size}&start={offset}&end={offset+size}&total={total}",
                new PartContent(stream,offset,size,bytes,ct));
            part.Content!.Headers.ContentType=new("application/octet-stream");
            using var res=await storage.SendAsync(part,ct);
            ct.ThrowIfCancellationRequested();
            if((int)res.StatusCode is 403 or 412 or 429)throw PlatformPause();
            if(!res.IsSuccessStatusCode)throw new NativeTransferException(NativeTransferFailure.ChunkNotConfirmed,(int)res.StatusCode,i+1);
            parts.Add(new{partNumber=i+1,eTag=res.Headers.ETag?.Tag?.Trim('"')??"etag"});
            progress.Report(new($"上传分片 {i+1} / {chunks}",offset+size,total));
        }
        guard();
        var merged=await TransferReply(storage,Part(HttpMethod.Post,$"name={name}&uploadId={id}&biz_id={biz}&output=json&profile=ugcupos%2Fbup",JsonContent.Create(new{parts})),
            NativeTransferFailure.MergeNotConfirmed,ct);
        if(N(merged,"OK")!=1)throw new NativeTransferException(NativeTransferFailure.MergeNotConfirmed);
        var filename=Path.GetFileNameWithoutExtension(new Uri(address).AbsolutePath);
        if(filename.Length==0)throw new NativeTransferException(NativeTransferFailure.MissingMediaId);
        return filename;
    }
    static ShowRow Permission(Store db,string collection,int episode=0){
        var owner=db.Shows().SingleOrDefault(s=>s.Season==collection);
        if(owner==null||!owner.Tracking||!owner.Download||!owner.Upload||db.IsShowRemoved(owner.Id)||
            db.MigrationExcluded(owner.Id)||db.BangumiFor(owner.Id) is not >0||
            db.ReviewBlocks().Any(h=>h.Show==owner.Id&&(h.Episode==0||h.Episode==episode))||
            db.Pauses().Any(x=>x.Paused&&(x.Scope=="upload"||x.Scope=="show"&&x.Key==owner.Id)))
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
        try{
            return await PublishOnce(database,item,uid,tid,original,source,expectedDigest,progress,ct,cover);
        }catch(Exception ex)when(Account?.Uid==uid&&uid>0&&DailyQuotaReached(ex)){
            using var db=new Store(database);
            var until=db.StartUploadQuota(uid,DateTimeOffset.UtcNow);
            throw new UploadQuotaWaitException(uid,until,ex);
        }
    }
    async Task<NativePost> PublishOnce(string database,CreatorQueueItem item,long uid,int tid,
        bool original,string source,string expectedDigest,IProgress<NativeProgress> progress,CancellationToken ct,byte[]? cover){
        item=NativePartUpload.Freeze(item);
        if(item.ContinuousReview is {} continuous){
            if(!continuous.Grant.OwnsClaim(item))throw new InvalidDataException("自动投稿领取记录已变化。");
            item=item with{ContinuousReview=(continuous.Grant,[..continuous.Accepted])};
        }
        if(NativePartUpload.Issue(item,expectedDigest) is {} issue)throw new InvalidDataException(issue);
        if(Account?.Uid!=uid||uid<=0||Directory is not {} directory||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||
            directory.Seasons.Length==0||!long.TryParse(item.Collection,out var collection)||collection<=0||
            !members.TryGetValue(collection,out var group)||group.OnlySection==null||
            tid<=0||tid>99999||!Categories.Any(c=>c.Tid==tid)||!File.Exists(database)||!original&&(!Uri.TryCreate(source,UriKind.Absolute,out var origin)||
            origin.Scheme!="https"||origin.UserInfo!=""||source.Length>200))
            throw new InvalidDataException("账号、来源、分区或单节合集未核实。");
        using var db=new Store(database);
        if(db.UploadQuotaUntil(uid,DateTimeOffset.UtcNow) is {} due)throw new UploadQuotaWaitException(uid,due);
        var generation=db.Control();
        var owner=Permission(db,item.Collection,item.Episode);
        int subject=db.NativeSubjectsFor(uid).GetValueOrDefault(owner.Id);
        if(subject<=0&&db.BangumiFor(owner.Id)>0)
            throw new InvalidDataException("历史投稿与当前 Bangumi 关联不一致，请核对原条目和合集，未上传。");
        if(subject<=0||item.Fresh is {} freshProof&&(freshProof.Subject!=subject||freshProof.ShowId!=owner.Id))
            throw new InvalidDataException("缺少与成片相符的 Bangumi 名单关联。");
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(db.Control()!=generation||Account?.Uid!=uid||Directory!=directory||DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40)||
               Permission(db,item.Collection,item.Episode)!=owner||db.BangumiFor(owner.Id)!=subject)
                throw new InvalidDataException("账号、目录时效或名单变化，停止提交。");
        }
        CreatorQueueItem[] CheckCandidate(){
            Guard();
            if(db.UploadQuotaUntil(uid,DateTimeOffset.UtcNow) is {} until)throw new UploadQuotaWaitException(uid,until);
            var check=directory;
            if(item.Revision is {} prior){
                if(prior.RestartAid>0&&!Store.AutomaticReview(prior,directory))
                    throw new InvalidDataException("换片后平台回执有变化，请先重新核对这一集。");
                if(prior.FinalSubmission&&!Store.AutomaticReview(prior,directory))
                    throw new InvalidDataException("第二档原稿未确认退回，停止末次投稿。");
                if(prior.Uid!=uid||prior.Collection!=collection||prior.Episode!=item.Episode||prior.Title!=item.Title||
                   prior.Output!=item.File||prior.Digest!=expectedDigest||!db.NativeReviews(uid).Contains(prior))
                    throw new InvalidDataException("修订成片与回执不匹配。");
                if(prior.CanSubmitLinked&&original&&item.LinkedGrant is {} linked&&linked.Includes(item)){
                    check=db.TrafficPreflight(prior,directory,linked);
                }else if(prior.CanSubmitRevision)check=db.RevisionDirectory(uid,directory,collection);
                else throw new InvalidDataException("缺少本次修订回执和授权。");
            }
            var aliases=NativeAlias.For(db,item.Collection);
            void Plan(CreatorQueueItem candidate){
                var plan=CreatorDirectoryPlan.Evaluate(check,candidate,aliases:aliases);
                if(plan.Action!="已匹配")throw new InvalidDataException(plan.Message);
            }
            Plan(item);
            if(item.Revision!=null)return [item];
            var current=NativeLibraryQueue.Build(db,directory,uid,ct,item).Snapshot;
            CreatorQueueItem CheckOriginal(CreatorQueueItem origin){
                if(item.Parts!=null){
                    if(Permission(db,item.Collection,origin.Episode)!=owner||origin.Fresh is not {} proof||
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
        var replaces=item.Revision is {} replacing?db.ReplacementOrigin(replacing,owner,subject):null;
        if(item.Revision is {RestartAid:>0}&&replaces==null)
            throw new InvalidDataException("本集换片后缺少原投稿关联，不会提交。");
        if(item.Revision?.Restricted==true&&replaces?.Kind!=NativeTrafficEdit.Linked)
            throw new InvalidDataException("缺少唯一原稿关联，保留旧稿。");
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
        bool Interrupted(Exception error)=>!ct.IsCancellationRequested&&Account?.Uid==uid&&ReferenceEquals(Directory,directory)&&
            RecoverablePreSubmit(error);
        PreSubmitInterruption Deferred(Exception error,NativePost? pending)=>
            new(uid,collection,subject,item.Episode,expectedDigest,pending,error);
        try{await Identity(ct);}
        catch(Exception error)when(Interrupted(error)){throw Deferred(error,null);}
        Guard();
        var receipt=new NativePost(uid,collection,item.Episode,item.Title,expectedDigest,0,"","传输中",DateTimeOffset.UtcNow);
        db.ClaimPost(receipt,item.Revision,item.LinkedGrant,item.Parts==null?null:item);
        using var turn=item.BatchGate?.CreateTurn(item);
        string[] filenames;
        string? videoCover=null;
        try{
            filenames=await upload.TransferAsync(this,Guard,progress,ct);
            if(cover!=null){
                Guard();
                progress.Report(new("正在上传选定的视频封面"));
                videoCover=await UploadCoverAsync(cover,ct);
            }
            if(turn!=null)await turn.EnterAsync(ct);
            CheckCandidate();
            await Identity(ct);
            // Check for an intervening upload or changed status, not only membership.
            if(item.ContinuousReview!=null){
                progress.Report(new("正在核对近期稿件、本集回执与目标合集"));
                await RecheckContinuousArchives(directory,n=>Page("videos",n,0,ct),
                    p=>ReadOwnArchiveAsync(p,ct),Guard,db,receipt,item);
            }else{
                progress.Report(new("正在逐页复核全部稿件，防止重复投稿"));
                if(item.BatchGate is {} batch)await batch.RecheckAsync(directory,n=>Page("videos",n,0,ct),Guard);
                else await RecheckArchives(directory,n=>Page("videos",n,0,ct),Guard,item.Revision?.Restricted==true?item.Revision:null);
            }
            var fresh=item.ContinuousReview==null?await ReadMembers(collection,ct):
                await ReadForArchiveGuard(()=>ReadMembers(collection,ct));
            if(fresh.OnlySection!=group.OnlySection||fresh.Title!=group.Title||fresh.Members==null||!fresh.Members.SequenceEqual(group.Members!)){
                if(item.ContinuousReview!=null)throw new ArchiveRefreshRequiredException(context:$"合集 {collection} 的分区、标题或成员有变化");
                throw new InvalidDataException("上传期间合集发生变化，不提交。");
            }
            Guard();
            if(item.ContinuousReview is {} run&&(!run.Grant.OwnsClaim(item)||!run.Grant.SameScope(db,uid,DateTimeOffset.UtcNow)))
                throw new InvalidDataException("自动投稿授权已变化，未提交。");
        }catch(Exception refusal)when(DailyQuotaReached(refusal)){
            db.ReleaseQuotaReservation(receipt,item.Revision,refusal,DateTimeOffset.UtcNow);
            throw;
        }catch(Exception failure){
            NativePost? pending=null;
            if(item.Revision is {} revision)db.CancelRevisionTransfer(receipt,revision);
            else pending=db.AdvancePost(receipt,"未提交，待复核");
            if(Interrupted(failure))throw Deferred(failure,pending);
            throw;
        }
        progress.Report(new("分片合并完成，正在提交"));
        receipt=db.AdvancePost(receipt,"提交待核");
        JsonElement result;
        try{
            result=await Post("/x/vu/web/add/v3",csrf=>BuildSubmission(item,Categories.Single(x=>x.Tid==tid),
                original,source,filenames,videoCover,csrf,description),ct);
        }catch(Exception refusal)when(DailyQuotaReached(refusal)){
            // A definitive daily refusal is the only response that permits releasing this
            // exact pending claim. Timeouts, transport errors and ambiguous replies stay fenced.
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
    internal static bool RecoverablePreSubmit(Exception error)=>!RequiresPause(error)&&!NeedsLogin(error)&&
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
