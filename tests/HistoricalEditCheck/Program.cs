using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

if(args is not [var ff,..]||!File.Exists(ff))throw new ArgumentException("需要本机 FFmpeg");
var scenario=args.Length==2?args[1]:"edit";
if(!Path.GetTempPath().StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("需要隔离的 E 盘临时目录");
var root=Directory.CreateTempSubdirectory("Xuji-HistoryEdit-");
const string show="星港巡旅",id="test";
var session=new object();
int checks=0;
void Check(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);Console.WriteLine($"PASS {++checks} {msg}");}
try{
    RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root.FullName,"state")).FullName;
    using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(4));
    var ct=stop.Token;
    using var db=new Store(RuntimePaths.Database);
    db.ConfigureEncoder(ff);
    db.UpsertLibraryShow(id,show,show,[],"73");
    db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
    db.BindBangumi(id,100);
    foreach(var p in new[]{"tracking","download","upload"})db.SetPermission(id,p,true);
    var folders=new MediaFolders(Path.Combine(root.FullName,"原片"),Path.Combine(root.FullName,"成片"));
    MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),folders);
    var original=new DirectoryVideo(17,"BV0000000017",$"第1话【{show}】【简中字幕】",
        scenario=="lock"?-4:-2,scenario switch{"edit"=>"已退回","lock"=>"已锁定 · 允许重新投稿",_=>"已退回 · 音量不符"});
    if(scenario is "traffic" or "neutral")original=original with{State=0,Reason="稿件流量受影响 · 稿件中发现问题。"};
    if(scenario=="generic")original=original with{State=-2,Reason="退回仅自见 · 稿件中发现问题。"};
    var group=new DirectorySeason(73,show+" 周三更新",0,1,[17],true);
    var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[original],[group],1);
    var history=directory with{Captured=directory.Captured.AddDays(-1),Videos=[original with{State=0,Reason="公开"}]};
    var folder=Directory.CreateDirectory(Path.Combine(RuntimePaths.TestDirectory,"CreatorReports"));
    File.WriteAllText(Path.Combine(folder.FullName,$"99-{Guid.NewGuid():N}.json"),JsonSerializer.Serialize(new{Uid=99,Snapshot=history}));
    var plan=NativeRepairPlan.Build(db,99,directory).Single();
    db.IndexPublished(session,99,directory);
    db.IndexRepairPlan(session,99,directory,[plan]);
    if(scenario is "traffic" or "neutral")Check(!plan.Ready&&plan.CanInspect&&db.HistoricalInspectionTargets(99,directory).SequenceEqual([plan])&&
        db.HistoricalRepairTargets(99,directory).Length==0&&db.ReadVerifiedPublished(id,1,1),
        "历史限流稿先查属主和 CID，仍按原已公开稿保留");
    else if(scenario=="generic")Check(plan is {Ready:false,CanInspect:true,MemberProbe:true}&&
        db.HistoricalRepairTargets(99,directory).Length==0,"历史公开证据和目录通用提示只授权定点核对");
    else Check(plan.Ready&&plan.LocalOnly&&db.HistoricalRepairTargets(99,directory).SequenceEqual([plan]),
        "同账号历史目录确认原稿公开，计划自身只可本地备片");
    var raw=MediaLibraryPaths.EpisodePath(folders.Download,show,1);
    string tail=Path.Combine(root.FullName,"片尾","快速上传.mp4");
    async Task Clip(string path,int tone){
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await MediaEngine.Run(ff,["-nostdin","-v","error","-n","-f","lavfi","-i","testsrc2=size=1920x1080:rate=24",
            "-f","lavfi","-i",$"sine=frequency={tone}:sample_rate=48000","-t","5",..NvencPipeline.Encode(19),"-c:a","aac","-ac","2",path],ct);
    }
    await Clip(raw,400);
    await Clip(tail,820);
    string digest=MediaEngine.Hash(raw);
    string language=scenario=="neutral"?"繁中":"简中";
    using(var connection=new SqliteConnection("Data Source="+RuntimePaths.Database)){
        connection.Open();
        using var sql=connection.CreateCommand();
        sql.CommandText="""
            CREATE TABLE IF NOT EXISTS watch_play(show TEXT NOT NULL,season INTEGER NOT NULL,episode INTEGER NOT NULL,
                receipt TEXT NOT NULL,intake INTEGER UNIQUE,PRIMARY KEY(show,season,episode));
            INSERT INTO watch_play(show,season,episode,receipt) VALUES('test',1,1,$0)
            """;
        sql.Parameters.AddWithValue("$0",JsonSerializer.Serialize(new{
            Gap=new DiscoveryEpisode("AniCh",id,1,1,"日历接力",DateTimeOffset.UtcNow),Subject=100,
            Route=new SourceRoute(id,1,1,"AniCh","AniCh",show,"r1",1,false){Original=1,Line="AniCh · "+language},
            Source=raw,Digest=digest,Size=new FileInfo(raw).Length,Line="AniCh #1 · "+language}));
        sql.ExecuteNonQuery();
    }
    NativeQueuePlan Queue()=>NativeLibraryQueue.Build(db,directory,99,ct);
    if(scenario is "traffic" or "neutral"){
        await Traffic.Run(db,plan,directory,ff,tail,ct,Check,scenario=="neutral");
        Console.WriteLine($"TOTAL {checks} checks passed · {scenario}");
        return;
    }
    if(scenario=="generic"){
        await GenericReturn.Run(db,plan,directory,ff,tail,ct,Check);
        Console.WriteLine($"TOTAL {checks} checks passed · {scenario}");
        return;
    }
    if(scenario!="edit"){
        await Reposts.Run(db,plan,directory,ff,tail,scenario,ct,Check);
        Console.WriteLine($"TOTAL {checks} checks passed · {scenario}");
        return;
    }
    NativeEditStatus Journal(NativeEditLive live=default)=>db.ReadEditJournal(99,17,73,directory,_=>live,DateTimeOffset.UtcNow).Rows.Single();
    var detail=new NativeCreator.EditInspection("EligibleForAttempt","edit_allowed",-2,true,true,true,true,true,
        true,true,true,true,true,true,11);
    Check(Queue().HistoricalEdits.Length==0,"仅凭目录及本地原片不授权编辑");
    bool Save(NativeCreator.EditInspection value)=>db.SaveHistoricalInspection(plan,directory,value);
    foreach(string why in new[]{"rights_complaint","copyright_restricted","publication_restricted","sexual_hold"}){
        Check(Save(detail with{Decision="NeedsAttention",ReasonCode=why})&&Queue() is {Pending.Length:0,HistoricalEdits.Length:0},
            "明确限制无短版任务和编辑候选 · "+why);
        var expected=why=="sexual_hold"?"review_hold":why=="publication_restricted"?"permission_restricted":"rights_restricted";
        Check(Journal() is {ManualOrigin:true,Executable:false,ConfirmedCid:null} block&&block.State==expected,
            "本地编辑回执显示明确限制 · "+expected);
    }
    Check(Save(detail with{Decision="Unavailable",ReasonCode="edit_disabled"})&&Queue().HistoricalEdits.Length==0,
        "明确禁编不能作为可编辑依据");
    Check(Save(detail),"当前账号、原稿、正文、单 P 和编辑权限已核对");
    var q=Queue();
    Check(q.Pending is [{Kind:"补档"}]&&q.HistoricalEdits.Length==0&&q.Snapshot.Queue.Items.Length==0,
        "集内同一历史退回稿先排短版出片，不提前按新投稿处理");
    var task=q.Pending[0];
    using(var changed=new SqliteConnection("Data Source="+RuntimePaths.Database)){
        changed.Open();
        using var readCaption=changed.CreateCommand();
        readCaption.CommandText="SELECT receipt FROM watch_play WHERE show='test' AND season=1 AND episode=1";
        var baseline=(string)readCaption.ExecuteScalar()!;
        using var writeCaption=changed.CreateCommand();
        writeCaption.CommandText="UPDATE watch_play SET receipt=$r WHERE show='test' AND season=1 AND episode=1";
        var param=writeCaption.Parameters.AddWithValue("$r",baseline);
        void ChangeCaption(string? value){
            var data=System.Text.Json.Nodes.JsonNode.Parse(baseline)!;
            data["InspectedCaption"]=value;
            param.Value=value==null?baseline:data.ToJsonString();
            writeCaption.ExecuteNonQuery();
        }
        ChangeCaption("无字幕");
        Check(Queue() is {Pending.Length:0,HistoricalEdits.Length:0},"实片明确无字幕时，简中线路仍禁止排片和提交");
        ChangeCaption("繁中");
        Check(Queue().Pending.Single().Title==original.Title.Replace("简中字幕","繁中字幕"),"同一原片的识别结果优先于旧稿与线路简中标记");
        ChangeCaption(null);
    }
    var render=await LocalEpisodeRender.PrepareAsync(task.Raw.Path,task.Output,ff,tail,null,ct,ct.ThrowIfCancellationRequested);
    db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));db.StartDrill();
    var category=new NativeCategory(27,"动画","综合动画");
    var grant=NativeAutoSlot.Arm(db,99,category,true,DateTimeOffset.UtcNow,true);
    q=Queue();
    Check(q.HistoricalEdits is [{Revision.Action:NativeReview.Repair,Historical:not null}]&&
        q.Pending.Length==0&&q.Snapshot.Queue.Items.Length==0&&grant.Includes(q.HistoricalEdits[0]),
        "短版成片只进入专用历史修订候选，未混入首投");
    var item=q.HistoricalEdits[0];
    Check(Journal(new(null,false,true,false,false,4)) is {ManualOrigin:true,State:"queued",Executable:true,EditSequence:4}&&
        Journal(new("transmitting",false,false,false,false,4)) is {ManualOrigin:true,State:"transmitting",Active:true,EditSequence:null},
        "编辑监控区分短版排队和真实传输");
    db.SaveManualUploadQueueState(99,[],"73",1,true,item,grant,directory);
    var parked=Queue().HistoricalEdits.Single();
    Check(parked==item&&Journal() is {State:"user_hold",Executable:false}&&db.HistoricalRepairTargets(99,directory).Length==0,
        "手工移出保留可恢复的短版，同时撤回发送授权");
    db.SaveManualUploadQueueState(99,[("73",1)],"73",1,false,parked,grant,directory);
    Check(db.HistoricalRepairTargets(99,directory).Length==1&&Queue().HistoricalEdits.Contains(item),
        "已移出原稿可按同一身份恢复");
    Check(item.Revision!.Digest==render.OutputHash&&db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0,
        "源和成片凭据来自当前实物，不预建已投稿或已通过回执");
    using var fixture=new ArchiveFixture(original);
    using var creator=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
    typeof(NativeCreator).GetProperty("Account")!.SetValue(creator,new NativeIdentity(99,"测试"));
    typeof(NativeCreator).GetProperty("Directory")!.SetValue(creator,directory);
    typeof(NativeCreator).GetProperty("Categories")!.SetValue(creator,new[]{category});
    var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(creator)!;
    jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
    fixture.BeforeEdit=()=>db.PendingHistoricalEdits(99) is [{Receipt.Cid:22,Receipt.BeforeCid:11}];
    Task<NativeEditOutcome> Run()=>db.RunHistoricalEditAsync(creator,grant,item,ct.ThrowIfCancellationRequested,new Progress<NativeProgress>(),ct);
    fixture.Cid=88;
    Check(await Run()==NativeEditOutcome.NeedsAttention&&fixture.Edits==0&&fixture.Transfers==0,
        "点查旧 CID 在传输前变化，拒绝上传和修改");
    fixture.Cid=11;
    Check(Queue().HistoricalEdits.Length==0&&Save(detail),"旧 CID 变化后必须重新核对原稿");
    item=Queue().HistoricalEdits.Single();
    Check(await Run()==NativeEditOutcome.Submitted&&fixture.Edits==1&&fixture.Transfers==1,
        "复用原生编辑端点，最终请求发出前有精确持久占位");
    Check(db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0&&Queue().HistoricalEdits.Length==0,
        "平台受理尚未证实新视频，不提前接管也不再排片");
    using var restarted=new Store(RuntimePaths.Database);
    var pending=restarted.PendingHistoricalEdits(99).Single();
    var genericTarget=plan with{Original=original with{Title="『星港巡旅』第1话【中文字幕】"}};
    var older=pending with{Target=genericTarget,ExactCaptionTitle=false};
    var modern=older with{ExactCaptionTitle=true};
    var oldRepost=new NativeHistoricalRepost(genericTarget,pending.Digest,digest,27,11,22,DateTimeOffset.UtcNow){Caption="简中"};
    Check(pending.ExactCaptionTitle&&older.SubmittedTitle==genericTarget.Original.Title&&
        oldRepost.SubmittedTitle==genericTarget.Original.Title&&modern.SubmittedTitle=="『星港巡旅』第1话【简中字幕】"&&
        (oldRepost with{ExactCaptionTitle=true}).SubmittedTitle==modern.SubmittedTitle,
        "旧版编辑及另投回执保留原题，当前提交专门标注已核实字幕");
    NativeEditStatus Observed(string title)=>db.ReadEditJournal(99,17,73,
        directory with{Videos=directory.Videos.Select(v=>v.Aid==17?v with{Title=title}:v).ToArray()},
        _=>default,DateTimeOffset.UtcNow).Rows.Single();
    Check(Observed(pending.SubmittedTitle) is {OriginalStatus:"matched",ConfirmedCid:null,Executable:false}&&
        Observed(pending.SubmittedTitle+"改名").OriginalStatus=="conflict","仅识别原题与已提交的字幕改题，仍需回读 CID");
    Check(Journal() is {ManualOrigin:true,State:"accepted",BeforeCid:11,ExpectedCid:22,ConfirmedCid:null,Executable:false},
        "编辑监控显示已受理待回读，不视为已核验");
    bool blocked=false;
    try{db.SaveManualUploadQueueState(99,[],"73",1,true,item,grant,directory);}
    catch(InvalidOperationException){blocked=true;}
    Check(blocked,"已提交未回读不可移出");
    bool refused=false;
    try{db.ClaimPost(pending.Post with{Sha256=render.OutputHash,Stage="传输中",Updated=DateTimeOffset.UtcNow});}
    catch(InvalidDataException){refused=true;}
    Check(refused,"历史稿登记回查占位期间，普通投稿通道不得重复领取");
    Check(pending.Receipt.Accepted&&pending.Post.Sha256==""&&restarted.PendingHistoricalEdits(100).Length==0,
        "隔离重启按账号恢复编辑回执，无伪造旧散列");
    var initial=await creator.ReadOwnArchiveAsync(pending.Post,ct);
    Check(!restarted.MatchHistoricalEdit(pending,initial)&&!restarted.MatchHistoricalEdit(pending,initial with{Cid=22,Parts=2})&&
        !restarted.MatchHistoricalEdit(pending,initial with{Cid=22,Aid=88})&&!restarted.MatchHistoricalEdit(pending,initial with{Cid=22,Uid=100})&&
        !restarted.MatchHistoricalEdit(pending,initial with{Cid=22,Bvid="BV0000000111"}),
        "旧 CID、多 P、错 AID、账号、BV 都不能接管");
    fixture.Cid=22;
    var confirmed=await creator.ReadOwnArchiveAsync(pending.Post,ct);
    Check(!restarted.MatchHistoricalEdit(pending,confirmed with{OwnerConfirmed=false})&&
        !restarted.MatchHistoricalEdit(pending,confirmed with{Category=42})&&
        !restarted.MatchHistoricalEdit(pending,confirmed with{Copyright=2})&&
        !restarted.MatchHistoricalEdit(pending,confirmed with{Auditing=true}),
        "缺少本人标识、分区版权变化或仍在复审都不接管");
    Check(restarted.MatchHistoricalEdit(pending,confirmed)&&!restarted.MatchHistoricalEdit(pending,confirmed),
        "同稿新 CID 独立回查后仅接管一次");
    Check(restarted.PendingHistoricalEdits(99).Length==0&&restarted.NativePosts(99) is [{Aid:17,Stage:"已受理"} accepted]&&
        accepted.Sha256==render.OutputHash&&restarted.NativeReviews(99) is [{PreviouslyPublic:true,Passed:false,Attempt:0}],
        "接管使用当前真实短版指纹，历史公开与新一轮审核分开");
    Check(Queue().HistoricalEdits.Length==0&&fixture.Edits==1,"没有第二条首投或重试");
    Check(Journal() is {ManualOrigin:true,State:"confirmed",ConfirmedCid:22,Executable:false} last&&
        !JsonSerializer.Serialize(last).Contains(root.Name),"编辑监控只返回核验结论和公开标识，不暴露路径或凭据");
    Console.WriteLine($"TOTAL {checks} checks passed");
}finally{
    Store.ClearPublished(session);RuntimePaths.TestDirectory=null;SqliteConnection.ClearAllPools();
    if(root.Parent?.FullName.TrimEnd('\\')==Path.GetTempPath().TrimEnd('\\')&&root.Name.StartsWith("Xuji-HistoryEdit-")&&
        !root.Attributes.HasFlag(FileAttributes.ReparsePoint))root.Delete(true);
}

sealed class ArchiveFixture(DirectoryVideo original):HttpMessageHandler {
    internal long Cid=11;
    internal long Duration=1200;
    internal string? Status;
    internal string? Explanation;
    internal bool? HadPassed;
    internal int ExpectedStatement=-1;
    internal object? Copyright=1;
    internal object? Statement,ReplaceCheck,Attrs;
    internal bool Neutral,Political,Coauthored;
    internal string? Source;
    internal string? ExpectedTitle;
    internal int ReplyState;
    internal Action? Transferred;
    internal Func<CancellationToken,Task>? BeforeMergeReply;
    internal int Transfers,Edits,Adds,EditFlag=1,Category=27;
    internal bool LoseAnswer,Quota,ChangeMembers,RestoreAfterTransfer;
    internal Func<bool>? BeforeEdit;
    internal Func<bool>? BeforeNew;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
        static HttpResponseMessage Answer(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value))};
        var uri=request.RequestUri!;
        if(uri.Host=="fixture.bilivideo.com"){
            if(uri.Query.StartsWith("?uploads=&output=json&"))return Answer(new{upload_id="offline"});
            if(request.Method==HttpMethod.Put){
                if((await request.Content!.ReadAsByteArrayAsync(token)).Length==0)throw new InvalidDataException("empty chunk");
                return Answer(new{});
            }
            if(BeforeMergeReply!=null)await BeforeMergeReply(token);
            return Answer(new{OK=1});
        }
        if(uri.AbsolutePath=="/x/web-interface/nav")return Answer(new{code=0,data=new{isLogin=true,mid=99,uname="测试"}});
        if(uri.Host!="member.bilibili.com")throw new InvalidOperationException("Unexpected service");
        if(uri.AbsolutePath=="/preupload"){
            Transfers++;
            Transferred?.Invoke();
            return Answer(new{endpoint="//fixture.bilivideo.com",upos_uri="upos://fixture/replacement.mp4",
                auth="offline",chunk_size=2_000_000,biz_id=22});
        }
        if(uri.AbsolutePath=="/x/vupre/web/archive/view"){
            bool next=uri.Query.Contains("BV0000000117");
            int aid=next?117:17;
            return Answer(new{code=0,data=new{
                archive=new{aid,mid=99,bvid=next?"BV0000000117":original.Bvid,title=next||Cid==22?ExpectedTitle??original.Title:original.Title,state=next?0:original.State,
                    state_desc=next?"开放浏览":Status??original.Reason,tid=Category,copyright=Copyright,tag="样片",duration=Duration,
                    reject_reason=Explanation,had_passed=HadPassed,
                    cover="https://example.test/c",desc="原简介",is_edit=Neutral?null:(object)(RestoreAfterTransfer&&Transfers>0?1:EditFlag),
                    creation_statement=Statement,source=Source,attrs=Attrs,political_media=Political,
                    is_only_self=0,no_reprint=0},
                replace_check=ReplaceCheck,staffs=Coauthored?new[]{new{mid=654}}:null,
                space_hidden=1,reply=new{state=ReplyState,up_selection=false},
                subtitle=new{allow=true,lan="zh-CN"},no_disturbance=1,
                videos=new[]{new{aid,cid=next?22:Cid,filename="existing",title="P1",desc="原始说明"}}
            }});
        }
        if(uri.AbsolutePath=="/x/web/archives")return Answer(new{code=0,data=new{page=new{count=1},
            arc_audits=new[]{new{Archive=new{aid=17,mid=99,bvid=original.Bvid,title=original.Title,state=original.State,state_desc=original.Reason}}}}});
        if(uri.AbsolutePath=="/x2/creative/web/season"){
            var season=new{id=73,mid=99,title="星港巡旅 周三更新",epCount=1,state=0};
            var section=new{id=74,mid=99,seasonId=73,epCount=1,state=0};
            var episodes=new[]{new{aid=ChangeMembers?88:17}};
            return Answer(new{code=0,data=new{season,sections=new[]{new{section,episodes}}}});
        }
        if(uri.AbsolutePath=="/x/vu/web/add/v3"&&request.Method==HttpMethod.Post&&BeforeNew?.Invoke()==true){
            Adds++;
            using var added=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if(added.RootElement.GetProperty("title").GetString()!=(ExpectedTitle??original.Title)||
                added.RootElement.GetProperty("copyright").GetInt32()!=1||added.RootElement.GetProperty("tid").GetInt32()!=27||
                added.RootElement.TryGetProperty("aid",out _))throw new InvalidDataException("wrong new submission");
            if(LoseAnswer)throw new HttpRequestException("离线模拟提交后断线");
            if(Quota)return Answer(new{code=2025,message="今日投稿次数已达上限"});
            return Answer(new{code=0,data=new{aid=117,bvid="BV0000000117",cid=22}});
        }
        if(uri.AbsolutePath!="/x/vu/web/edit"||request.Method!=HttpMethod.Post||BeforeEdit?.Invoke()!=true)
            throw new InvalidOperationException("未登记的网络请求");
        Edits++;
        using var payload=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        if(Neutral){
            var p=payload.RootElement;
            var statement=p.GetProperty("creation_statement");
            if(p.GetProperty("copyright").GetInt32()!=3||statement.GetProperty("id").GetInt32()!=ExpectedStatement||
                statement.EnumerateObject().Count()!=1||p.GetProperty("source").GetString()!=Source||
                p.GetProperty("new_web_edit").GetInt32()!=1||p.GetProperty("space_hidden").GetInt32()!=1||
                p.GetProperty("subtitle").GetProperty("open").GetInt32()!=1||
                p.GetProperty("subtitle").GetProperty("lan").GetString()!="zh-CN"||
                p.GetProperty("no_disturbance").GetInt32()!=1||p.GetProperty("up_selection_reply").GetBoolean()||
                p.TryGetProperty("replace_check",out _)||p.TryGetProperty("attrs",out _)||
                p.GetProperty("tid").GetInt32()!=27)throw new InvalidDataException("更改了原稿的未选择类型或声明");
        }
        if(payload.RootElement.GetProperty("aid").GetInt64()!=17||
            payload.RootElement.GetProperty("title").GetString()!=(ExpectedTitle??original.Title)||
            payload.RootElement.GetProperty("copyright").GetRawText()!=JsonSerializer.Serialize(Copyright)||
            payload.RootElement.GetProperty("videos")[0].GetProperty("cid").GetInt64()!=22)
            throw new InvalidDataException("wrong edit target");
        return Answer(new{code=0,data=new{aid=17,bvid=original.Bvid}});
    }
}
