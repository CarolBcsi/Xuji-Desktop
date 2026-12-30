using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Xuji.Core;

public sealed record NativeIdentity(long Uid,string Name);
public sealed record NativeScan(string? Code,string Message);
public sealed record NativeDetail(long Aid,string Bvid,string Title,int State,string Status,string Reason,
    int? Tid,string Category,int? Copyright,long? Duration,long? Created,long? Published,long? Scheduled,
    int? Parts,long? Views,long? Likes,string Description){
    public bool DescriptionReceived {get;init;}
    // A list can omit its per-file rows while still reporting a total.
    // Do not turn this into a CID or evidence of an accepted edit.
    internal bool PartListOmitted {get;init;}
    internal bool PartCountConflict {get;init;}
}

/// One app-owned client. Fresh sign-in is approved on the user's mobile device;
/// optional local continuity is handled by the desktop's current-user vault.
public sealed partial class NativeCreator : IDisposable {
    const string Member="https://member.bilibili.com";
    const string Api="https://api.bilibili.com/x/web-interface/";
    const string Passport="https://passport.bilibili.com/x/passport-login/web/qrcode/";
    readonly CookieContainer jar=new();
    readonly NativeCreatorTransport transport;
    NativeCreatorTransport.Endpoint site=>transport.Site;
    NativeCreatorTransport.Endpoint storage=>transport.Storage;
    Dictionary<long,NativeDetail> details=new();
    readonly Dictionary<long,long> detailPages=new();
    long latestPage;
    Dictionary<long,NativeMembers> members=new();
    public NativeIdentity? Account{get;private set;}
    static readonly object holdKey=new();
    static readonly object uploadQuotaKey=new();
    static readonly object responseCodeKey=new();
    static readonly object responseEndpointKey=new();
    static readonly object submissionFrequencyKey=new();
    internal static bool SubmissionFrequencyRestricted(Exception error)=>error.Data.Contains(submissionFrequencyKey);
    internal static long? ResponseCode(Exception error)=>error.Data[responseCodeKey] is long code?code:null;
    internal static string? ResponseEndpoint(Exception error)=>error.Data[responseEndpointKey] as string;
    internal static bool RequiresPause(Exception ex)=>ex.Data.Contains(holdKey);
    internal static bool RetryMembershipItem(Exception ex)=>!RequiresPause(ex)&&!NeedsLogin(ex)&&
        ex is InvalidDataException or IOException or InvalidOperationException or HttpRequestException or TimeoutException;
    internal static bool DailyQuotaReached(Exception ex)=>ex.Data.Contains(uploadQuotaKey);
    static InvalidDataException PlatformPause()=>AutomationPause("平台要求验证或限流，本次连接已停止，不自动重试。");
    internal static InvalidDataException AutomationPause(string reason)=>new(reason){Data={[holdKey]=true}};
    CreatorDirectory? directory;
    public CreatorDirectory? Directory{
        get=>Volatile.Read(ref directory);
        private set{
            lock(membershipGate){
                if(!ReferenceEquals(directory,value))Volatile.Write(ref membershipReadback,null);
                Volatile.Write(ref directory,value);
            }
        }
    }
    internal (int Read,int Reused)? MemberChecks{get;private set;}
    internal string DirectoryTiming {get;private set;}="";
    public NativeDetail[] Details=>details.Values.ToArray();
    public NativeCreator():this(null,null){}
    internal NativeCreator(HttpMessageHandler? service,HttpMessageHandler? upload){
        if(service!=null||upload!=null)SynopsisLookup=service is IBangumiSynopsis mock?mock.LookupAsync:null;
        transport=new(jar,service,upload);
    }
    public void Dispose(){Account=null;Directory=null;verifiedSlice=null;MemberChecks=null;details.Clear();detailPages.Clear();members.Clear();transport.Dispose();}
    static string S(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var x)&&x.ValueKind==JsonValueKind.String?x.GetString()??"":"";
    static long? N(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var x)&&x.ValueKind==JsonValueKind.Number&&x.TryGetInt64(out var n)?n:null;
    static JsonElement Field(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var x)?x:default;
    static async Task<JsonElement> Send(NativeCreatorTransport.Endpoint client,HttpRequestMessage request,CancellationToken ct,bool allowMissing=false){
        using(request)
        using(var response=await client.SendAsync(request,ct).ConfigureAwait(false)){
            if(Challenge(response))throw WithVerificationRoute(VerificationResponse(response),request.RequestUri?.AbsolutePath);
            if(allowMissing&&response.StatusCode==HttpStatusCode.NotFound)return default;
            if(!response.IsSuccessStatusCode&&await TemporaryGateway(response,ct).ConfigureAwait(false))
                throw new GatewayFailure(response.StatusCode,request.Method,SafeEndpoint(request.RequestUri?.AbsolutePath??""));
            if(!response.IsSuccessStatusCode)throw new InvalidDataException($"平台 HTTP {(int)response.StatusCode}，本次操作停止。");
            using var json=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),new JsonDocumentOptions{AllowDuplicateProperties=false,MaxDepth=48});
            return json.RootElement.Clone();
        }
    }
    static string SafeEndpoint(string endpoint){
        int end=endpoint.IndexOfAny(['?','#']);
        if(end>=0)endpoint=endpoint[..end];
        return endpoint.Length is >0 and <=192&&endpoint[0]=='/'&&
            endpoint.All(c=>char.IsAsciiLetterOrDigit(c)||c is '/' or '-' or '_' or '.')?endpoint:"未知接口";
    }
    static JsonElement Data(JsonElement root,string endpoint="未知接口"){
        endpoint=SafeEndpoint(endpoint);
        if(N(root,"code") is not long code)throw new InvalidDataException("响应缺少状态码。");
        if(code==-101)throw Expired();
        if(code is -352 or -412 or -429 or -509 or -702 or 403 or 412 or 429)throw WithVerificationRoute(Verification(code),endpoint);
        if(code!=0){
            var text=S(root,"message");
            if(string.IsNullOrWhiteSpace(text))text=S(root,"msg");
            if(code is not (-403 or -111 or 401 or 137022)&&
               (RequiresVerificationText(text)||RequiresVerificationText(S(root,"msg"))))throw WithVerificationRoute(Verification(code),endpoint);
            if(endpoint is EditRoute or "/x/vu/web/add/v3"&&code!=137022&&
               (IsSingleArchiveLimit(text)||IsSingleArchiveLimit(S(root,"msg")))){
                // An alternate message must not change a quota into an
                // explicit edit denial, or mask a challenge/account hold.
                if(code is -403 or -111 or 401||new[]{"message","msg"}.Any(k=>AmbiguousField(root,k)||
                    Field(root,k).ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.String)||
                    !string.IsNullOrWhiteSpace(S(root,k))&&!IsSingleArchiveLimit(S(root,k))))throw PlatformPause();
                throw new InvalidDataException("平台提示单稿操作次数达到上限，保留回执，等待核对。"){
                    Data={[archiveLimitKey]=true,[responseCodeKey]=code,[responseEndpointKey]=endpoint}};
            }
            // Frequency and daily gates are distinct. A refusal of the
            // exact final request can be reconciled when the hold expires.
            if(code==137022||IsSubmissionFrequencyLimit(text))
                throw new InvalidDataException($"平台返回投稿频率限制（{code}，{endpoint}）"+
                    (string.IsNullOrWhiteSpace(text)?"：投稿频率受限":"："+text)+"。仅暂停投稿，到期后会自动核对账号稿件和回执。"){
                    Data={[holdKey]=true,[responseCodeKey]=code,[responseEndpointKey]=endpoint,[submissionFrequencyKey]=true}};
            if(code is not (-403 or -111 or 401)&&IsDailyUploadLimit(text)){
                var refusal=new InvalidDataException($"平台提示今日投稿额度已满（{code}），已暂停投稿，请先回查已有稿件。"){
                    Data={[holdKey]=true,[uploadQuotaKey]=true,[responseCodeKey]=code,[responseEndpointKey]=endpoint}};
                if(DailyRetryAt(text,DateTimeOffset.UtcNow) is {} due)refusal.Data[quotaDeadlineKey]=due;
                throw refusal;
            }
            if(code is not (-403 or -111 or 401)&&
                (text.Contains("今日")||text.Contains("当天")||text.Contains("每日"))&&
                (text.Contains("上限")||text.Contains("用完")||text.Contains("已满")))
                throw WithVerificationRoute(Verification(code),endpoint);
        }
        if(code!=0){
            var text=S(root,"message");
            if(string.IsNullOrWhiteSpace(text))text=S(root,"msg");
            throw new InvalidDataException($"平台返回 {code}（{endpoint}）"+
                (string.IsNullOrWhiteSpace(text)?"，未提供原因":$"：{text}")+"，本次操作未确认成功。"){
                    Data={[responseCodeKey]=code,[responseEndpointKey]=endpoint}};
        }
        return Field(root,"data");
    }
    static bool IsSubmissionFrequencyLimit(string message){
        if(message.Length is 0 or >512)return false;
        var text=string.Concat(message.Where(c=>!char.IsWhiteSpace(c)));
        bool Has(params string[] words)=>words.Any(word=>text.Contains(word,StringComparison.OrdinalIgnoreCase));
        if(Has("验证","验证码","登录","权限","未受限","未限制","不受限","没有限制","未达到"))return false;
        bool direct=Has("过于频繁","太频繁","操作过快","操作频繁");
        return direct||Has("投稿","上传","提交稿件","发布视频")&&
            Has("频率受限","频率限制","频率过高","频率达到上限");
    }
    static bool IsDailyUploadLimit(string message){
        if(message.Length is 0 or >512)return false;
        var text=string.Concat(message.Where(c=>!char.IsWhiteSpace(c)));
        bool Has(params string[] words)=>words.Any(word=>text.Contains(word,StringComparison.Ordinal));
        if(!Has("今日","今天","当日","当天","每日","每天","本日","单日","24小时","一天内")||
           !Has("投稿","上传","投递稿件","提交稿件","发布视频"))return false;
        // The same endpoints report ownership, challenge, edit and per-video limits.
        // None of those is evidence that the account has exhausted its day's uploads.
        if(Has("验证","风控","登录","认证","权限","封禁","禁止","频繁","频率","限流","流量","单稿","单个","单条",
            "单次","该稿","此稿","本稿","该视频","本视频","此视频","修改","编辑","申诉","分区","合集","封面",
            "文件大小","容量","空间","时长","未达","没有达到","尚未","未满","未超","未用完","未耗尽"))return false;
        return Has("上限","限额")&&Has("已达","达到","超过","已超","超出","超限","已满","用完","耗尽","用尽")
            ||Has("次数","数量","额度","配额","投稿数","上传数","投稿量","上传量")&&Has("已满","用完","用尽","耗尽","已超限");
    }
    async Task<JsonElement> Get(string url,CancellationToken ct){
        using var request=new HttpRequestMessage(HttpMethod.Get,url);
        var endpoint=request.RequestUri?.AbsolutePath??"未知接口";
        var root=await Send(site,request,ct);
        return Data(root,endpoint);
    }
    public async Task<NativeIdentity> Login(IProgress<NativeScan> progress,CancellationToken ct){
        if(Account!=null)throw new InvalidOperationException("请先退出当前账号。");
        var data=await Get(Passport+"generate",ct);
        var link=S(data,"url");var key=S(data,"qrcode_key");
        if(link.Length==0)throw new InvalidDataException("登录服务未返回扫码地址（QR01）。");
        if(key.Length is <8 or >256)throw new InvalidDataException("登录服务未返回有效确认编号（QR02）。");
        if(!Uri.TryCreate(link,UriKind.Absolute,out var qr)||qr.Scheme!="https"||!qr.IsDefaultPort||
            !(qr.IdnHost=="passport.bilibili.com"||
              qr.IdnHost=="account.bilibili.com"&&qr.AbsolutePath=="/h5/account-h5/auth/scan-web")||
            qr.UserInfo!=""||link.Length>2048)
            throw new InvalidDataException("未识别的 B 站扫码地址，已阻止显示（QR03）。");
        progress.Report(new(link,"用哔哩哔哩手机客户端扫码，核对设备后确认。"));
        var timer=System.Diagnostics.Stopwatch.StartNew();
        while(timer.Elapsed<TimeSpan.FromSeconds(180)){
            await Task.Delay(TimeSpan.FromSeconds(2),ct);
            var state=await Get(Passport+"poll?qrcode_key="+Uri.EscapeDataString(key),ct);
            switch(N(state,"code")){
                case 86101:continue;
                case 86090:progress.Report(new(null,"扫码成功，等待手机确认。"));continue;
                case 0:
                    progress.Report(new(null,"正在核对账号…"));
                    return Account=await Identity(ct);
                case 86038:throw new InvalidDataException("二维码已过期，请重新获取。");
                default:throw new InvalidDataException("未完成授权，请重新登录。");
            }
        }
        throw new InvalidDataException("二维码已超时，请重新获取。");
    }
    async Task<NativeIdentity> Identity(CancellationToken ct){
        var d=await Get(Api+"nav",ct);
        if(Field(d,"isLogin").ValueKind==JsonValueKind.False)throw Expired();
        if(Field(d,"isLogin").ValueKind!=JsonValueKind.True||N(d,"mid") is not >0||S(d,"uname")=="")
            throw new InvalidDataException("无法核实登录账号。");
        var id=new NativeIdentity(N(d,"mid")!.Value,S(d,"uname"));
        if(Account!=null&&id.Uid!=Account.Uid)throw Expired();
        return id;
    }
    void Check(JsonElement item){
        if(N(item,"mid") is >0 and long uid&&uid!=Account!.Uid)throw new InvalidDataException("返回了不同账号的数据。");
    }
    static int? Count(JsonElement row)=>(int?)(N(row,"epCount")??N(row,"ep_count")??N(row,"episode_count"));
    static string ArchiveExplanation(JsonElement archive,JsonElement envelope){
        var audit=Field(archive,"audit");
        return string.Join(" · ",new[]{S(archive,"reject_reason"),S(envelope,"reject_reason"),S(archive,"reason"),
            S(audit,"reject_reason"),S(audit,"reason")}.Select(t=>t.Trim()).Where(t=>t.Length>0).Distinct());
    }
    internal static string ArchiveReason(string status,string explanation)=>
        status.Length==0&&explanation.Length>0?"平台说明："+explanation:
        string.Join(" · ",new[]{status,explanation}.Where(t=>t.Length>0).Distinct());
    internal string ProjectVideos(JsonElement data)=>ProjectArchivePage(data,true);
    string ProjectArchivePage(JsonElement data,bool cache){
        long page=cache?Interlocked.Increment(ref latestPage):0;
        var rows=new List<object>();
        int total=data.GetProperty("page").GetProperty("count").GetInt32();
        if(total==0&&Field(data,"arc_audits").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return JsonSerializer.Serialize(new{code=0,total,rows});
        foreach(var x in data.GetProperty("arc_audits").EnumerateArray()){
            var v=x.GetProperty("Archive");Check(v);
            var stat=Field(x,"stat");
            var aid=v.GetProperty("aid").GetInt64();
            var parts=Field(x,"Videos");
            var totalParts=N(v,"videos");
            int? listed=parts.ValueKind==JsonValueKind.Array?parts.GetArrayLength():null;
            bool conflict=AmbiguousField(v,"videos")||AmbiguousField(x,"Videos")||
                Field(v,"videos").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)&&totalParts is not (>0 and <=10000)||
                listed>0&&totalParts!=null&&listed!=totalParts;
            var reason=ArchiveExplanation(v,x);
            var description=S(v,"state_desc").Trim();
            var combined=ArchiveReason(description,reason);
            if(description.Length==0)reason=combined;
            var detail=new NativeDetail(aid,S(v,"bvid"),S(v,"title"),v.GetProperty("state").GetInt32(),
                description,reason,(int?)N(v,"tid"),S(v,"typename") is {Length:>0} category?category:S(v,"tname"),ArchiveCopyright(v).Code,N(v,"duration"),
                N(v,"ctime"),N(v,"ptime"),N(v,"dtime"),listed??(int?)totalParts,
                N(stat,"view"),N(stat,"like"),S(v,"desc")){
                    DescriptionReceived=Field(v,"desc").ValueKind==JsonValueKind.String,
                    PartCountConflict=conflict,
                    PartListOmitted=listed==0&&!conflict&&totalParts is null or 1&&Account is {} user&&N(v,"mid")==user.Uid
                };
            if(cache){
                if(Account is {} owner)ObservePartOutline(owner.Uid,detail,v,parts);
                details[aid]=detail;
                detailPages[aid]=page;
            }
            rows.Add(new{aid,bvid=detail.Bvid,title=detail.Title,state=detail.State,reason=combined});
        }
        return JsonSerializer.Serialize(new{code=0,total,rows});
    }
    async Task<JsonElement> Section(long id,CancellationToken ct){
        await Task.Delay(400,ct);
        return await Get(Member+"/x2/creative/web/season/section?id="+id,ct);
    }
    async Task<NativeMembers> ReadMembers(long id,CancellationToken ct)=>
        await NativeMembers.ReadAsync(id,Account!.Uid,await Get(Member+"/x2/creative/web/season?id="+id,ct),Section,ct);
    // A read-only directory scan is serial. Count time on the wire toward
    // the spacing budget while still leaving a quiet interval after a reply.
    internal static int DirectoryPause(double sinceLastStartMs)=>double.IsFinite(sinceLastStartMs)&&sinceLastStartMs>=0
        ?(int)Math.Clamp(Math.Ceiling(500-sinceLastStartMs),150,500):500;
    sealed class DirectoryClock {
        long last;
        internal int Requests {get;private set;}
        internal async Task Wait(CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            double ms=last==0?0:System.Diagnostics.Stopwatch.GetElapsedTime(last).TotalMilliseconds;
            await Task.Delay(DirectoryPause(ms),ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            last=System.Diagnostics.Stopwatch.GetTimestamp();
            Requests++;
        }
    }
    async Task<string> Page(string kind,int page,long id,CancellationToken ct,Dictionary<long,NativeMembers>? recent=null,DirectoryClock? clock=null,bool cache=true){
        if(clock==null)await Task.Delay(450,ct);
        else await clock.Wait(ct);
        if(kind=="videos"){
            var dataPage=await Get(Member+$"/x/web/archives?status=all&pn={page}&ps=50&coop=1&interactive=1",ct);
            // Deleting the last item on a page can make that page disappear
            // mid-scan. Surface its new count so the whole observation is rejected.
            if(page>1&&N(Field(dataPage,"page"),"count") is long total&&total>=0&&total<=(page-1)*50&&
               Field(dataPage,"arc_audits").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                return JsonSerializer.Serialize(new{code=0,total,rows=Array.Empty<object>()});
            return ProjectArchivePage(dataPage,cache);
        }
        if(kind=="members"){
            async Task<JsonElement> ReadSection(long key,CancellationToken token){
                if(clock==null)return await Section(key,token);
                await clock.Wait(token);
                return await Get(Member+"/x2/creative/web/season/section?id="+key,token);
            }
            var group=await NativeMembers.ReadAsync(id,Account!.Uid,await Get(Member+"/x2/creative/web/season?id="+id,ct),ReadSection,ct);
            if(cache)members[id]=group;
            return group.Project();
        }
        if(kind!="seasons")throw new InvalidOperationException();
        var data=await Get(Member+$"/x2/creative/web/seasons?pn={page}&ps=100&order=mtime&sort=desc&draft=1&source=0",ct);
        var rows=new List<object>();
        if(N(data,"total")==0&&Field(data,"seasons").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return JsonSerializer.Serialize(new{code=0,total=0,rows});
        foreach(var x in data.GetProperty("seasons").EnumerateArray()){
            var s=x.GetProperty("season");Check(s);
            if(recent!=null&&N(s,"id") is long key&&recent.TryGetValue(key,out var previous)&&
                (previous.Title!=S(s,"title")||previous.Count!=Count(s)||N(s,"state")!=0))
                recent.Remove(key);
            rows.Add(new{id=N(s,"id"),title=S(s,"title"),state=N(s,"state"),count=Count(s)});
        }
        return JsonSerializer.Serialize(new{code=0,total=N(data,"total"),rows});
    }
    public Task<CreatorDirectory> Sync(IProgress<string>? progress,CancellationToken ct)=>
        ReadDirectory(progress,ct,null,default);

    // First turn only. Re-read both archive and season lists, both identity checks,
    // the selected season and every season with a receipt. Never extend the lifetime
    // of previously verified member lists, or carry them over to a second pass.
    internal Task<CreatorDirectory> SyncForStart(CreatorDirectory expected,long owner,long target,
        IReadOnlySet<long> receiptSeasons,IProgress<string>? progress,CancellationToken ct){
        if(Account?.Uid!=owner||owner<=0||!ReferenceEquals(Directory,expected))throw Expired();
        var age=DateTimeOffset.UtcNow-expected.Captured;
        if(target<=0||age<TimeSpan.Zero||age>TimeSpan.FromMinutes(5)||
            !expected.Seasons.Any(s=>s.Id==target&&s.Complete&&s.State==0))return Sync(progress,ct);
        var recent=new Dictionary<long,NativeMembers>();
        var updated=ObservedCollections;
        foreach(var row in expected.Seasons){
            if(row.Id==target||receiptSeasons.Contains(row.Id)||updated.Contains(row.Id)||!row.Complete||row.State!=0||
                row.Count!=row.Members.Length||!members.TryGetValue(row.Id,out var group)||
                group.Title!=row.Title||group.Count!=row.Count||group.Members==null||
                !group.Members.SequenceEqual(row.Members))continue;
            recent.Add(row.Id,group);
        }
        return ReadDirectory(progress,ct,recent,expected.Captured);
    }
    // A full read temporarily withdraws the old directory. Only a pre-checked
    // parallel media transfer can continue in that interval. A submission must
    // still acquire the new, verified snapshot and validate the exact target.
    int directoryReads;
    internal bool RefreshingDirectory=>Volatile.Read(ref directoryReads)>0;
    async Task<CreatorDirectory> ReadDirectory(IProgress<string>? progress,CancellationToken ct,
        Dictionary<long,NativeMembers>? recent,DateTimeOffset captured){
        Interlocked.Increment(ref directoryReads);
        try{return await ReadDirectoryCore(progress,ct,recent,captured);}
        finally{Interlocked.Decrement(ref directoryReads);}
    }
    async Task<CreatorDirectory> ReadDirectoryCore(IProgress<string>? progress,CancellationToken ct,
        Dictionary<long,NativeMembers>? recent,DateTimeOffset captured){
        var account=Account??throw new InvalidDataException("请先扫码登录。");
        var clock=new DirectoryClock();
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        int candidates=recent?.Count??0;
        DirectoryTiming="";
        for(int pass=0;;pass++){
            Directory=null;verifiedSlice=null;MemberChecks=null;details.Clear();detailPages.Clear();members.Clear();Categories=[];CategoryStatus="";
            ct.ThrowIfCancellationRequested();
            if(Account!=account)throw Expired();
            try{
                await Identity(ct);
                int retries=0,reused=0;
                async Task<string> ReadPage(string kind,int page,long id,CancellationToken token){
                    token.ThrowIfCancellationRequested();
                    if(kind=="members"&&recent!=null&&DateTimeOffset.UtcNow-captured<=TimeSpan.FromMinutes(5)&&
                        recent.TryGetValue(id,out var member)){
                        members[id]=member;
                        reused++;
                        return member.Project();
                    }
                    try{return await Page(kind,page,id,token,recent,clock);}
                    catch(Exception error)when(!token.IsCancellationRequested&&retries<3&&
                        !RequiresPause(error)&&!NeedsLogin(error)&&CreatorReadRecovery.Temporary(error)){
                        retries++;
                        progress?.Report("目录读取短暂中断，正在重读当前页…");
                        await Task.Delay(1200,token);
                        if(Account!=account)throw Expired();
                        return await Page(kind,page,id,token,recent,clock);
                    }
                }
                var result=await CreatorDirectory.ReadAsync(ReadPage,progress,ct).ConfigureAwait(false);
                await Identity(ct);
                ct.ThrowIfCancellationRequested();
                if(Account!=account)throw Expired();
                MemberChecks=(result.Seasons.Length-reused,reused);
                DirectoryTiming=$"目录读取 {elapsed.Elapsed.TotalSeconds:F1} 秒 · 列表和详情 {clock.Requests} 次"+
                    (pass>0?" · 首次核对不完整，已重新全量核对":candidates>0?
                        $" · 可复用 {candidates} 个，清单信息不符或过期 {candidates-reused} 个":" · 全量核对");
                progress?.Report($"合集成员 · 实查 {result.Seasons.Length-reused} 个 · 复用 {reused} 个");
                var verified=reused==0?result:result with{Captured=captured};
                ExistingPartOutline.Bind(verified,account.Uid,details,members);
                return Directory=verified;
            }catch(Exception ex)when(pass==0&&!ct.IsCancellationRequested&&!RequiresPause(ex)&&!NeedsLogin(ex)&&
                CreatorReadRecovery.Temporary(ex)){
                recent=null;
                progress?.Report("目录状态更新或网络中断，丢弃本次不完整结果，重新只读同步一次。");
                await Task.Delay(2500,ct).ConfigureAwait(false);
            }
        }
    }
}
