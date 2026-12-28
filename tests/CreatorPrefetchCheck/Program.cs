using System.Net;
using System.Text.Json;
using Xuji.Core;

if(!Path.GetFullPath(Path.GetTempPath()).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("请使用 E 盘隔离临时目录。");
int count=0;
void Check(bool ok,string message){
    if(!ok)throw new InvalidOperationException(message);
    Console.WriteLine($"PASS {++count} {message}");
}
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
var ct=timeout.Token;
using var fixture=new Fixture();
using var client=new NativeCreator(fixture,fixture);
void Set(string member,object value)=>typeof(NativeCreator).GetProperty(member)!.SetValue(client,value);
var account=new NativeIdentity(99,"offline");
Set(nameof(NativeCreator.Account),account);
var before=await client.Sync(null,ct);
await client.LoadCategories(ct,true);
var original=client.Details;
var categories=client.Categories;
Check(client.MemberChecks==(2,0)&&before.Videos.Length==50&&before.Pages==1&&before.Seasons.Length==2&&categories.Length==1,
    "基线包含一整页 50 份稿件、两个合集和已核实分区");
fixture.Reset();
using var file=new FileStream(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".fixture"),FileMode.CreateNew,
    FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose);
file.SetLength(1024*1024+1);
void Guard(){
    if(!ReferenceEquals(client.Directory,before)||client.Account!=account||!client.Details.SequenceEqual(original))
        throw new Exception("并行回查污染正在传输的目录");
}
var upload=client.Transfer(file,Guard,new Progress<NativeProgress>(),ct);
await fixture.Sending.Task.WaitAsync(ct);
var since=DateTimeOffset.UtcNow;
var focus=new HashSet<long>{71};
var goals=new List<NativePost>{Fixture.Post(101),Fixture.Post(102)};
fixture.Active=true;
var loading=client.PrefetchDirectoryAsync(before,99,focus,goals,null,ct);
focus.Add(72);goals.Clear();
Check(ReferenceEquals(client.Directory,before)&&client.Details.SequenceEqual(original),
    "回查开始后不清空在途投稿正在保护的目录和稿件详情");
var preview=await loading;
Check(preview.Directory.Videos.First().Aid==102&&preview.Directory.Videos.Skip(1).Select(v=>v.Aid).SequenceEqual(before.Videos.Select(v=>v.Aid)),
    "首屏保护可见新增回执，旧目录顺序不变");
Check(fixture.Lists==0&&fixture.Identities==2&&fixture.Members.SequenceEqual([71L])&&
    fixture.Archives.SequenceEqual([101L,102L])&&fixture.Writes==2,
    "仅查指定的本人稿件与合集，首尾核验账号，不分页拉目录，调用后修改目标名单不影响本轮");
Check(!preview.NeedsFullSync&&preview.CheckedAids.SequenceEqual([101L,102L])&&preview.PendingAids.Count==0&&
    preview.Directory.Videos.Single(v=>v.Aid==101).Reason=="审核退回 · 说明 · 补充"&&
    preview.Directory.Videos.Single(v=>v.Aid==102).State==0&&preview.Directory.Seasons[0].Members.SequenceEqual([101L,102L]),
    "可预览真实审核状态和新增稿件，及已核实的合集成员");
var copy=preview.Directory;
copy.Videos[0]=copy.Videos[0] with{Title="改动外部展示副本"};
copy.Seasons[0].Members[0]=888;
copy.Seasons[1].Members[0]=999;
preview.Groups[71].Members![0]=888;
Check(preview.Groups[71].Members![0]==101,"分节成员公开给调用方的副本不能篡改待接收的结果");
Guard();
Check(!upload.IsCompleted&&before.Seasons[1].Members[0]==201&&client.MemberChecks==(2,0)&&
    ReferenceEquals(client.Categories,categories),"暂存和修改预览副本不污染活动成员、详情、分区，不释放传输");
fixture.Release.SetResult();
Check(await upload=="one"&&fixture.Writes==3&&fixture.Disposals==0,"分片与合并各执行一次，共用连接没有被预取释放");
Check(client.AdoptPrefetch(preview,ct)&&client.MemberChecks==null&&ReferenceEquals(client.Categories,categories),
    "写入完成后一次接收，保留分区，定点结果不会当成全量核对");
var current=client.Directory!;
static bool Evidence(CreatorDirectory snapshot,string state="first_cid_match")=>
    ExistingPartOutline.For(snapshot,99,snapshot.Seasons[1]).GetValueOrDefault(201) is {Count:2} item&&item.State==state&&
    NativeMemberTitles.Read(snapshot,snapshot.Seasons[1],snapshot.Videos.Single(v=>v.Aid==201),99)==Fixture.Title(201);
Check(Evidence(before)&&Evidence(current)&&!Evidence(preview.Directory)&&
    ExistingPartOutline.For(current,100,current.Seasons[1]).Count==0&&
    NativeMemberTitles.Read(current,current.Seasons[1],current.Videos.Single(v=>v.Aid==201),100)==null,
    "定点接收保留其他合集的首 P 和展示标题凭据，不授予预览副本和其他账号");
Check(!ReferenceEquals(current,before)&&current.Captured==before.Captured&&current.Videos.Length==51&&current.Pages==2&&
    current.Seasons[0].Members.SequenceEqual([101L,102L])&&current.Seasons[1].Members.SequenceEqual([201L])&&
    current.Videos.Single(v=>v.Aid==101).Title==Fixture.Title(101)&&current.Videos.Single(v=>v.Aid==201)==before.Videos[1],
    "新增一份至 51 份、两页，全量时间和未指定状态不变，展示副本无法篡改结果");
Check(client.Details.Single(d=>d.Aid==101) is {State:-2,Reason:"说明 · 补充",Description:"基线简介",DescriptionReceived:true}&&
    client.Details.Single(d=>d.Aid==102) is {State:0,Status:"开放浏览"}&&client.Details.Single(d=>d.Aid==201)==original[1],
    "新旧详情匹配审核状态，不抹去未返回的详情字段");
Check(client.VerifiedSince(current,102,since,71)&&!client.VerifiedSince(current,201,since,72)&&
    !client.VerifiedSince(current,102,since,72)&&!client.VerifiedSince(before,101,since,71)&&
    !client.VerifiedSince(current,101,DateTimeOffset.UtcNow.AddMinutes(1),71)&&!client.AdoptPrefetch(preview,ct),
    "只有本次实际核实的稿件和目标合集获得局部时效，旧批次及重复接收被拒绝");

async Task<NativeDirectoryPrefetch> Read(string mode,long aid=102,bool group=false,CancellationToken? token=null){
    fixture.Reset();fixture.Mode=mode;
    return await client.PrefetchDirectoryAsync(current,99,group?new HashSet<long>{71}:new HashSet<long>(),
        aid==0?[]:[Fixture.Post(aid)],null,token??ct);
}
var duplicate=await Read("same-reason");
Check(duplicate.Directory.Videos[0].Reason=="开放浏览","审核说明与状态相同时保留一份，与分页口径一致");
var removed=await Read("deleted",103);
Check(!removed.NeedsFullSync&&removed.PendingAids.SequenceEqual([103L])&&removed.CheckedAids.Count==0&&
    removed.Directory.Videos.All(v=>v.Aid!=103)&&client.AdoptPrefetch(removed,ct)&&ReferenceEquals(current,client.Directory),
    "已从目录移除的稿件仍能查询到详情，不把已删除详情加回目录");
var disappeared=await Read("deleted",102);
Check(disappeared.NeedsFullSync&&!client.AdoptPrefetch(disappeared,ct)&&ReferenceEquals(current,client.Directory),
    "已在目录内的稿件若详情突然显示已删除，先重新核实目录");
var limited=current with{Videos=current.Videos.Select(v=>v.Aid==102?v with{Reason="稿件流量受影响"}:v).ToArray()};
Set(nameof(NativeCreator.Directory),limited);
fixture.Mode="";
var conflict=await client.PrefetchDirectoryAsync(limited,99,new HashSet<long>{71},[Fixture.Post(102)],null,ct);
Check(!conflict.NeedsFullSync&&conflict.CheckedGroup(71)&&conflict.CheckedAids.SequenceEqual([102L])&&
    conflict.Directory.Videos[0].Reason=="稿件流量受影响"&&client.AdoptPrefetch(conflict,ct)&&
    client.Directory!.Captured==limited.Captured&&client.Directory.Videos[0].Reason=="稿件流量受影响"&&
    client.Details.Single(v=>v.Aid==102).Status=="稿件流量受影响"&&fixture.Lists==0,
    "已核实本人公开单稿可定点回查合集，保留目录和详情的限流提示，不提前全量刷新");
Set(nameof(NativeCreator.Directory),limited);
foreach(var mode in new[]{"bad-title","bad-review","sensitive"}){
    fixture.Mode=mode;
    var unsafeChange=await client.PrefetchDirectoryAsync(limited,99,new HashSet<long>{71},[Fixture.Post(102)],null,ct);
    Check(unsafeChange.NeedsFullSync&&!client.AdoptPrefetch(unsafeChange,ct)&&ReferenceEquals(client.Directory,limited),
        mode+" 限流后身份、审核状态或敏感说明不符，仍需完整回查");
}
Set(nameof(NativeCreator.Directory),current);
foreach(var mode in new[]{"bad-mid","bad-status","bad-state"}){
    var fresh=await Read(mode,103,true);
    Check(!fresh.NeedsFullSync&&fresh.CheckedAids.Count==0&&fresh.PendingAids.SequenceEqual([103L])&&fixture.Lists==0&&
        fresh.Directory.Videos.All(v=>v.Aid!=103),mode+" 新受理身份字段或状态未齐，只延后该稿，不拉整批目录");
}
var wrong=await Read("bad-title",103);
Check(wrong.NeedsFullSync&&wrong.PendingAids.Count==0&&!client.AdoptPrefetch(wrong,ct),
    "新稿标题与回执冲突不是延迟可见，必须先完整核对");
var newer=await Read("");
client.ProjectVideos(JsonSerializer.SerializeToElement(new{page=new{count=1},arc_audits=new[]{
    new{Archive=new{aid=102,mid=99,bvid=Fixture.Bv(102),title=Fixture.Title(102),state=-2,state_desc="审核退回"}}
}}));
Check(!client.AdoptPrefetch(newer,ct)&&ReferenceEquals(current,client.Directory)&&
    client.Details.Single(d=>d.Aid==102).State==-2,"前台提交前查到的新状态不会被较早的后台结果覆盖");
foreach(var mode in new[]{"missing","404"}){
    var unseen=await Read(mode,103);
    Check(!unseen.NeedsFullSync&&unseen.PendingAids.SequenceEqual([103L])&&unseen.CheckedAids.Count==0&&
        client.AdoptPrefetch(unseen,ct)&&ReferenceEquals(current,client.Directory)&&current.Videos.Length==51,
        mode+" 新受理暂不可见，不据此推断删除或伪造稿件");
}
foreach(var mode in new[]{"missing","bad-title","bad-mid","bad-state","bad-review","member-unknown","member-conflict","member-owner","renamed"}){
    var result=await Read(mode,mode.StartsWith("member")||mode=="renamed"?0:102,true);
    Check(result.NeedsFullSync&&result.Reason!=""&&result.CheckedAids.Count==0&&!client.AdoptPrefetch(result,ct)&&
        ReferenceEquals(client.Directory,current)&&fixture.Lists==0,mode+" 不安全合并交回上层核对，本层不主动发起整批查询");
}
var section=await Read("section",0,true);
Check(!section.NeedsFullSync&&fixture.Sections==1&&fixture.Lists==0&&fixture.Archives.Count==0&&
    section.Groups[71].Members!.SequenceEqual([101L,102L]),"仅针对缺少成员的目标分节补读，不访问稿件或合集目录");
foreach(var mode in new[]{"change-user","foreign","pause","login","member-pause","section-pause"}){
    try{await Read(mode,mode is "member-pause" or "section-pause"?0:102,true);throw new Exception("漏报拒绝或账号变化");}
    catch(InvalidDataException e)when(mode is "pause" or "member-pause" or "section-pause"?NativeCreator.RequiresPause(e):NativeCreator.NeedsLogin(e)){
        Check(ReferenceEquals(current,client.Directory)&&fixture.Writes==0&&fixture.Lists==0,mode+" 账号变化或平台拒绝直接上报，不重放");
    }
}
fixture.Reset();
var stale=await client.PrefetchDirectoryAsync(before,99,new HashSet<long>{71},[Fixture.Post(102)],null,ct);
Check(stale.NeedsFullSync&&fixture.Identities==0&&!client.AdoptPrefetch(stale,ct),"传入旧目录立即停止，不请求平台");
using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(ct)){
    var cancelled=await Read("",102,false,cancel.Token);
    cancel.Cancel();
    try{client.AdoptPrefetch(cancelled,ct);throw new Exception("未拒绝已取消的结果");}
    catch(OperationCanceledException){Check(ReferenceEquals(current,client.Directory),"预取后取消仍阻止接收");}
    try{await Read("",102,false,cancel.Token);throw new Exception("未拒绝已取消的预取");}
    catch(OperationCanceledException){Check(fixture.Identities==0,"预取前取消不请求平台");}
}
var changed=await Read("");
Set(nameof(NativeCreator.Directory),current with{});
Check(!client.AdoptPrefetch(changed,ct),"同值的新目录也使旧预取失效");
Set(nameof(NativeCreator.Directory),current);
changed=await Read("");
Set(nameof(NativeCreator.Account),new NativeIdentity(100,"changed"));
try{client.AdoptPrefetch(changed,ct);throw new Exception("跨账号接收");}
catch(InvalidDataException e)when(NativeCreator.NeedsLogin(e)){Check(ReferenceEquals(current,client.Directory),"账号切换后禁止接收");}
Set(nameof(NativeCreator.Account),account);
fixture.Reset();fixture.Mode="different-cid";
var refresh=await client.PrefetchDirectoryAsync(current,99,new HashSet<long>{72},[],null,ct);
Check(client.AdoptPrefetch(refresh,ct)&&Evidence(client.Directory!,"different_cid")&&Evidence(current),
    "新分节指向不同 CID 必须显示真实差异，不能丢失或沿用旧首 P");
var basis=client.Directory!;
var details=client.Details.ToDictionary(d=>d.Aid);
CreatorDirectory Rebind(CreatorDirectory source,NativeDirectoryPrefetch update){
    var next=update.Directory;
    ExistingPartOutline.BindPrefetch(source,next,99,details,update.Groups.ToDictionary(p=>p.Key,p=>p.Value),update);
    return next;
}
fixture.Mode="missing-cid";
var incomplete=await client.PrefetchDirectoryAsync(basis,99,new HashSet<long>{72},[],null,ct);
var noCid=Rebind(basis,incomplete);
Check(!incomplete.NeedsFullSync&&incomplete.CheckedGroup(72)&&ExistingPartOutline.For(noCid,99,noCid.Seasons[1]).Count==0&&
    NativeMemberTitles.Read(noCid,noCid.Seasons[1],noCid.Videos.Single(v=>v.Aid==201),99)==Fixture.Title(201),
    "复查仅返回真实标题而缺少有效 CID 时，不沿用旧首 P 或旧差异");
var detached=Rebind(basis with{},refresh);
Check(ExistingPartOutline.For(detached,99,detached.Seasons[1]).Count==0,
    "原始目录已失效，旧详情和新合集成员也不能拼出分 P 证据");
var observe=typeof(NativeCreator).GetMethod("ObserveMembers",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
observe.Invoke(client,[basis,99L,71L,new long[]{101}]);
var overlay=client.ObservedDirectory!;
Check(!ReferenceEquals(overlay,basis)&&Evidence(overlay,"different_cid")&&ReferenceEquals(client.Directory,basis),
    "单独观察另一合集成员删减不抹去未变合集的凭据，不污染上传目录");
observe.Invoke(client,[basis,99L,72L,Array.Empty<long>()]);
observe.Invoke(client,[basis,99L,72L,new long[]{201}]);
var readded=client.ObservedDirectory!;
fixture.Mode="";
await Task.Delay(20,ct); // The next prefetch must start strictly after the readback.
var again=await client.PrefetchDirectoryAsync(basis,99,new HashSet<long>{71,72},[],null,ct);
Check(client.AdoptPrefetch(again,ct),"后续复查核对全部发生变动的合集，允许合并");
var rechecked=client.Directory!;
Check(readded.Seasons[1].Members.SequenceEqual([201L])&&ExistingPartOutline.For(readded,99,readded.Seasons[1]).Count==0&&
    ExistingPartOutline.For(rechecked,99,rechecked.Seasons[1]).Count==0&&
    NativeMemberTitles.Read(readded,readded.Seasons[1],readded.Videos.Single(v=>v.Aid==201),99)==null&&Evidence(basis,"different_cid"),
    "成员消失后仅凭相同稿件编号重新出现，不能复用原展示标题或分 P 凭据");
var patched=refresh.Directory;
ExistingPartOutline.Bind(patched,99,client.Details.ToDictionary(d=>d.Aid,d=>d with{}),
    refresh.Groups.ToDictionary(p=>p.Key,p=>p.Value));
Check(ExistingPartOutline.For(patched,99,patched.Seasons[1]).Count==0,
    "同值的新详情没有完整分 P 响应，不能继承旧详情凭据");
await TrafficPrefetchTests.Run(Check);
Console.WriteLine($"TOTAL {count} checks passed");

sealed class Fixture:HttpMessageHandler {
    internal TaskCompletionSource Sending=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal int Identities,Lists,Writes,Disposals,Sections;
    internal bool Active;
    internal string Mode="";
    protected override void Dispose(bool disposing){if(disposing)Disposals++;base.Dispose(disposing);}
    internal readonly List<long> Members=[],Archives=[];
    internal void Reset(){Identities=Lists=Writes=Sections=0;Members.Clear();Archives.Clear();}
    internal static string Bv(long aid)=>$"BV{aid:D10}";
    internal static string Title(long aid)=>$"回归第 {aid} 话";
    internal static NativePost Post(long aid)=>new(99,aid>=200?72:71,(int)aid,Title(aid),"",aid,Bv(aid),"已受理",DateTimeOffset.UtcNow);
    static object Archive(long aid)=>new{aid,bvid=Bv(aid),mid=99,title=Title(aid),state=-30,state_desc="审核中",desc="基线简介",tid=27};
    static object ArchiveRow(int aid)=>aid==201?
        new{Archive=new{aid,bvid=Bv(aid),mid=99,title=Title(aid),state=0,state_desc="开放浏览",desc="基线简介",tid=27,season_id=72,videos=2},
            Videos=new[]{new{cid=20101,page=1},new{cid=20102,page=2}}}:
        new{Archive=Archive(aid)};
    object Season(long id)=>new{id,title=Mode=="renamed"?"不同合集":$"合集{id}",mid=Mode=="member-owner"?(int?)null:99,state=0,epCount=Active&&id==71?2:1};
    object Group(Uri uri){
        long id=long.Parse(uri.Query.Split('=')[1]);
        Members.Add(id);
        int[] ids=id==72?[201]:!Active?[101]:[101,Mode=="member-unknown"?777:Mode=="member-conflict"?201:102];
        if(Mode.StartsWith("section"))return new{season=Season(id),sections=new[]{
            new{section=new{id=id+1000,seasonId=id,mid=99,state=0,epCount=ids.Length}}}};
        return new{season=Season(id),sections=new[]{new{section=new{id=id+1000,seasonId=id,mid=99,state=0,epCount=ids.Length},
            episodes=ids.Select(aid=>new{aid,title=Title(aid),cid=aid==201?(Mode switch{
                "different-cid"=>20109,"missing-cid"=>0,_=>20101}):aid})}}};
    }
    static HttpResponseMessage Reply(object body)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var uri=request.RequestUri!;
        if(uri.AbsolutePath=="/preupload")return Reply(new{endpoint="//offline.bilivideo.com",upos_uri="upos://offline/one.mp4",
            auth="fixture",chunk_size=2*1024*1024,biz_id=2});
        if(uri.IdnHost=="offline.bilivideo.com"){
            Writes++;
            if(request.Method==HttpMethod.Put){
                Sending.SetResult();
                await Release.Task.WaitAsync(token);
                await request.Content!.CopyToAsync(Stream.Null,token);
                return Reply(new{OK=1});
            }
            if(request.Method!=HttpMethod.Post)throw new Exception("意外传输请求");
            return uri.Query.StartsWith("?uploads=&output=json&")?Reply(new{upload_id="offline"}):Reply(new{OK=1});
        }
        if(request.Method!=HttpMethod.Get||request.Content!=null)throw new Exception("不允许写平台");
        if(uri.AbsolutePath=="/x/web-interface/nav")Identities++;
        if(uri.AbsolutePath is "/x/web/archives" or "/x2/creative/web/seasons")Lists++;
        if(uri.AbsolutePath=="/x/vupre/web/archive/view"){
            long aid=long.Parse(uri.Query.Split('=')[1][2..]);
            Archives.Add(aid);
            if(Mode=="missing")return Reply(new{code=-404});
            if(Mode=="404")return new(HttpStatusCode.NotFound);
            if(Mode=="pause")return new(HttpStatusCode.TooManyRequests);
            if(Mode=="login")return Reply(new{code=-101});
            return Reply(new{code=0,data=new{archive=new{
                aid,bvid=Bv(aid),mid=Mode=="bad-mid"?(int?)null:Mode=="foreign"?100:99,
                title=Mode=="bad-title"?"不同稿件":Title(aid),
                state=Mode=="bad-state"?(int?)null:Mode=="deleted"?-100:aid==101?-2:0,
                state_desc=Mode=="bad-status"?" ":Mode=="deleted"?"已删除":aid==101?"审核退回":"开放浏览",
                is_auditing=Mode=="bad-review"?1:0,reject_reason=Mode=="sensitive"?"账号操作受限":Mode=="same-reason"?"开放浏览":aid==101?"说明":"",audit=new{reason=aid==101?"补充":""}
            },videos=new[]{new{cid=12}}}});
        }
        if(uri.AbsolutePath=="/x2/creative/web/season"&&Mode=="member-pause")return Reply(new{code=-412});
        if(uri.AbsolutePath=="/x2/creative/web/season/section"&&uri.Query=="?id=1071"){
            Sections++;
            if(Mode=="section-pause")return new(HttpStatusCode.Forbidden);
            return Reply(new{code=0,data=new{section=new{id=1071,seasonId=71,mid=99,state=0,epCount=2},
                episodes=new[]{new{aid=101},new{aid=102}}}});
        }
        object data=uri.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=Mode=="change-user"&&Identities==2?100:99,uname="offline"},
            "/x/web/archives"=>new{page=new{count=50},arc_audits=new[]{101,201}.Concat(Enumerable.Range(1001,48)).Select(ArchiveRow)},
            "/x2/creative/web/seasons"=>new{total=2,seasons=new[]{new{season=Season(71)},new{season=Season(72)}}},
            "/x2/creative/web/season"=>Group(uri),
            "/x/vupre/web/archive/pre"=>new{typelist=new[]{new{id=27,name="动画"}}},
            "/x/vupre/web/archive/human/type2/list"=>new{type_list=new[]{new{id=127,name="动画"}}},
            _=>throw new Exception("未声明的网络请求")
        };
        return Reply(new{code=0,data});
    }
}
