using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;

static void Require(bool ok,string name){
    if(!ok)throw new InvalidOperationException(name);
    Console.WriteLine("PASS "+name);
}
using var stop=new CancellationTokenSource(TimeSpan.FromMinutes(35));
var ct=stop.Token;
if(args is ["--duplicate-output-check"]){
    CreatorQueueItem Item(int index,int episode,string digest,string file){
        var row=new CreatorQueueItem(index,"72","星港",episode,$"第 {episode} 集",file,
            "done","pending",false,false,false,false,null,true,[]);
        return row with{Fresh=new CreatorFreshProof("unused","show-1",101,1,0,0,digest,row,"未知")};
    }
    var duplicateA=Item(1,2,new string('A',64),@"E:\source\星港 第2集.mp4");
    var duplicateB=Item(2,4,new string('a',64),@"E:\source\星港 第4集.mp4");
    var unique=new CreatorQueueItem(3,"72","星港",9,"第 9 集",@"E:\render\星港 第9集.mp4",
        "done","pending",false,false,false,false,null,true,[]);
    var result=NativeLibraryQueue.QuarantineDuplicateOutputs([duplicateA,duplicateB,unique],
        new Dictionary<string,string>{{"72","show-1"}});
    Require(result.Items.Length==1&&result.Items[0].Episode==9,"仅冲突成片移出执行队列");
    Require(result.Holds.Length==2&&result.Holds.Select(x=>x.Episode).Order().SequenceEqual([2,4])&&
        result.Holds.All(x=>x.Collection=="72"&&x.ShowId=="show-1"&&x.Stage=="成片指纹核对"&&
            x.Reason.Contains("指纹相同")&&Path.GetFileName(x.SourceFileName).StartsWith("星港")),
        "每个冲突集号和原因都进入可分页暂缓记录");
    var raw=new LocalEpisodeFile("show-1",9,"raw.mp4",2000000,DateTime.UtcNow);
    var job=new IntakeJob(22,"site",raw.Show,1,9,raw.Path,"tail",raw.Path,unique.File,"encoder",
        new string('C',64),new string('D',64),raw.Bytes,false,"ready",default,default,0,"",0,31);
    var source=unique with{Index=1000000031};
    var proof=new CreatorFreshProof("fixture",job.Show,101,job.Season,job.Id,job.RenderId,new string('F',64),source,"简中");
    var eligible=source with{Fresh=proof};
    bool Owned(IntakeJob[] intake,params CreatorQueueItem[] items)=>
        new NativeLibraryQueue.IntakeIndex(intake,items).Represented(raw,"72");
    Require(Owned([job],eligible),"核实后的收件成片使用真实排片行，避免收件提示再次占位");
    Require(!Owned([job])&&!Owned([job,job],eligible)&&!Owned([job],eligible,eligible)&&
        !Owned([job],eligible with{Enabled=false})&&!Owned([job],eligible with{Review=true})&&
        !Owned([job],eligible with{Fresh=proof with{Season=2}})&&
        !Owned([job],eligible with{Fresh=proof with{Render=42}})&&
        !Owned([job],eligible with{Fresh=proof with{Intake=11}})&&
        !Owned([job],eligible with{Collection="73"})&&!Owned([job],eligible with{Episode=8})&&
        !Owned([job with{Size=raw.Bytes+1}],eligible)&&!Owned([job with{Output="different.mp4"}],eligible)&&
        !Owned([job with{Local="different.mp4"}],eligible)&&!Owned([job with{State="retry"}],eligible)&&
        !Owned([job with{Bind=true}],eligible),
        "冲突或失配的收件任务留待核对，禁止按文件名移除保护");
    var same=job with{Id=23,Episode=11,Digest=job.Digest.ToLowerInvariant(),Local="another.mp4"};
    var index=new NativeLibraryQueue.IntakeIndex([job,same],[]);
    Require(index.Conflict(raw) is {} conflict&&conflict.Contains("第 11 话")&&conflict.Contains("原片")&&
        !index.Represented(raw,"72"),"不同集号指纹相同，展示冲突集号，不作为已完成收件");
    Require(new NativeLibraryQueue.IntakeIndex([job,same with{Episode=9}],[]).Conflict(raw)==null&&
        new NativeLibraryQueue.IntakeIndex([job,same with{Digest=new string('A',64)}],[]).Conflict(raw)==null&&
        new NativeLibraryQueue.IntakeIndex([job,same],[]).Conflict(raw with{Bytes=1})==null&&
        new NativeLibraryQueue.IntakeIndex([job,same],[]).Conflict(raw with{Path="manually-changed.mp4"})==null&&
        new NativeLibraryQueue.IntakeIndex([job with{Digest=""},same with{Digest=""}],[]).Conflict(raw)==null,
        "同集重读、同体积不同片、手工改动或空指纹不猜测重复");
    Require(new NativeLibraryQueue.IntakeIndex([job,same with{Show="show-2"}],[]).Conflict(raw) is {} otherConflict&&
        !otherConflict.Contains("第 11 话")&&!otherConflict.Contains(same.Local),"跨作品只提示其他剧集，避免误认同一部");
    Console.WriteLine("PASS duplicate output holds: 2 episodes, 1 executable");
    return;
}
if(args is ["--captions"] or ["--captions",_]){
    var encoder=args.Length==2?Path.GetFullPath(args[1]):
        (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)
            .Where(Path.IsPathFullyQualified).Select(x=>Path.Combine(x,"ffmpeg.exe")).First(EnvironmentCheck.Pair);
    await LibraryCaptionTests.Run(Require,encoder,ct);
    return;
}
if(args is ["--inspect",_] or ["--inspect",_,_]){
    if(!RuntimePaths.IsInstalled||!File.Exists(RuntimePaths.Database))throw new Exception("请使用已发布程序");
    using var json=JsonDocument.Parse(File.ReadAllBytes(args[1]));
    var uid=json.RootElement.GetProperty("Uid").GetInt64();
    var live=json.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    using var db=new Store(RuntimePaths.Database);
    var state=db.Control();
    var receipts=db.NativePosts(uid);
    Require(state.Intent=="stopped"&&uid>0&&receipts.Any(x=>x.Collection==9426626&&x.Episode==11&&x.Bvid=="BV1TmUpzJEGq"),"已核账号与第 11 集回执");
    Console.WriteLine("目录 "+MediaLibraryPaths.Read());
    var q=NativeLibraryQueue.Build(db,live,uid,ct);
    Console.WriteLine($"计数 · {q.Files} 本地 · {q.Occupied} 已有或在途 · {q.Pending.Length} 待出片 · {q.Held} 暂缓 · {q.Snapshot.Queue.Items.Length} 已出片");
    foreach(var row in q.Pending)Console.WriteLine("待出片 "+row.Detail);
    foreach(var reason in q.Notes.GroupBy(x=>x.Split(" · ").ElementAtOrDefault(2)))Console.WriteLine($"暂缓 {reason.Count()} {reason.Key}");
    foreach(var row in q.Snapshot.Queue.Items)Console.WriteLine($"已出片 {row.Show} 第{row.Episode}集");
    var missing=MissingSeasons.Preview(db,uid,live);
    foreach(var plan in missing){
        string allowed=string.Join("、",plan.Members.Select(m=>m.Episode));
        Console.WriteLine($"合集核对 · {plan.Label} · {(plan.Ready?"可供确认的公开集号 "+allowed:"不执行")}");
    }
    Require(missing.Where(x=>x.Ready).All(x=>x.Members.All(m=>
        live.Videos.Count(v=>v.Aid==m.Aid&&v.Bvid==m.Bvid&&v.Title==m.Title&&v.State==0)==1)),
        "恢复预览只包含当前唯一且公开的原稿");
    Require(q.Pending.All(item=>live.Seasons.Any(s=>s.Id==item.Collection&&s.Complete&&s.State==0))&&
        q.Snapshot.Queue.Items.All(item=>live.Seasons.Any(s=>s.Id.ToString()==item.Collection&&s.Complete&&s.State==0)),
        "未返回或状态异常的合集不产生本地出片和上传任务");
    if(args.Length==3){
        static string Cell(string s)=>"\""+s.Replace("\"","\"\"")+"\"";
        var report=new List<string>{"番名,集号,类型,原片,成片目标"};
        report.AddRange(q.Pending.Select(row=>string.Join(",",new[]{row.Name,row.Raw.Episode.ToString(),row.Kind,row.Raw.Path,row.Output}.Select(Cell))));
        File.WriteAllLines(args[2],report,Encoding.UTF8);
    }
    Require(q.Pending.All(x=>!receipts.Any(p=>x.Collection==p.Collection&&x.Raw.Episode==p.Episode)),"新旧账号回执防重");
    Require(db.Control()==state&&db.NativePosts(uid).SequenceEqual(receipts),"未变更运行状态或投稿回执");
    return;
}
if(args is not [var ff,var sample,var tail])throw new ArgumentException();
string home=Path.Combine(@"E:\Snow Output\.xuji-folder-check","queues-"+Guid.NewGuid().ToString("N"));
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(home,"state")).FullName;
const string show="星港",key="90312",group="72";const int uid0=99;
using var store=new Store(RuntimePaths.Database);
store.ConfigureEncoder(ff);
store.UpsertLibraryShow(key,show,show,[],group);
store.SaveBangumiCalendar([new(100,show,show,3,2026)]);
store.BindBangumi(key,100);
foreach(var flag in new[]{"tracking","download","upload"})store.SetPermission(key,flag,true);
var dirs=new MediaFolders(Path.Combine(home,"原片"),Path.Combine(home,"成片"));
MediaLibraryPaths.Save(store,MediaLibraryPaths.ReadForEdit(),dirs);
Directory.CreateDirectory(Path.Combine(dirs.Download,show));
string Raw(int ep)=>MediaLibraryPaths.EpisodePath(dirs.Download,show,ep);
foreach(int ep in new[]{1,2,3,4})File.Copy(sample,Raw(ep));
var bundle=new CreatorDirectory(DateTimeOffset.UtcNow,
    [new(1,"BV1234567801","第1话『星港』【简中字幕】",0,""),new(3,"BV1234567803","第3话『星港』【简中字幕】",0,"")],
    [new(72,"全12集【星港】【简中字幕】周三更新",0,2,[1,3],true)],1);
NativeQueuePlan Rebuild()=>NativeLibraryQueue.Build(store,bundle,uid0,ct);
var q0=Rebuild();
Console.WriteLine(string.Join("\n",q0.Notes.Take(4)));
Require(q0.Pending.Length==0&&q0.Holds.Count(x=>x.Stage=="字幕待核")==2,
    "来源未声明字幕时保留原片，不按简中直接排片");
foreach(int ep in new[]{2,4}){
    var raw=Raw(ep);
    File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",
        title=show,output=raw,playUrl=$"https://www.fsdm03.com/vodplay/90312-1-{ep}.html",media=new{duration=1440}}));
}
q0=Rebuild();
Require(q0.Files==4&&q0.Occupied==2&&q0.Pending.Select(p=>p.Raw.Episode).SequenceEqual([2,4]),"仅按账号与本地原片重建，识别跳集");
void Declare(int? total){
    using var sql=new SqliteConnection("Data Source="+RuntimePaths.Database);
    sql.Open();
    using var cmd=sql.CreateCommand();
    cmd.CommandText="""
        CREATE TABLE IF NOT EXISTS bangumi_episode_meta(subject INTEGER PRIMARY KEY,total INTEGER,checked INTEGER NOT NULL);
        INSERT OR REPLACE INTO bangumi_episode_meta VALUES(100,$total,unixepoch())
        """;
    cmd.Parameters.AddWithValue("$total",(object?)total??DBNull.Value);
    cmd.ExecuteNonQuery();
}
Declare(3);
var capped=Rebuild();
Require(capped.Pending is [{Raw.Episode:2}]&&capped.Holds.Any(h=>h.Episode==4&&h.Stage=="集数待核")&&File.Exists(Raw(4)),
    "本地超集数原片不入自动出片候选，保留原文件和其他正常集");
Declare(null);
Require(Rebuild().Pending.Length==2,"总集数未知不推断超界");
var target=q0.Next(PriorityMode.Gaps,true)!;
Require(target.Raw.Episode==2&&q0.Next(PriorityMode.Normal,false)?.Raw.Episode==4,"缺集优先与日常优先可切换");
Require(target.Caption=="简中"&&target.Title.EndsWith("【简中字幕】"),"已核实简中来源后标题沿用本集字幕");
var limited=NativeAutoSlot.Arm(store,uid0,null,true,DateTimeOffset.UtcNow);
Require(q0.Next(PriorityMode.Gaps,true,limited)==null,"仅新收件模式不混入本地待出片");
var other=bundle with{Videos=[..bundle.Videos,new(2,"BV1234567802","第2话『星港』",-30,"审核中")]};
Require(NativeLibraryQueue.Build(store,other,uid0,ct).Pending.All(x=>x.Raw.Episode!=2),"游离审核中稿件也占位");
store.SetPermission(key,"upload",false);
Require(Rebuild().Pending.Length==0,"取消投稿授权即从候选移除");
store.SetPermission(key,"upload",true);
var ending=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"test-tail")).FullName,"短片尾.mp4");
File.Copy(tail,ending,false);
var evidence=await LocalEpisodeRender.PrepareAsync(target.Raw.Path,target.Output,ff,ending,null,ct,()=>ct.ThrowIfCancellationRequested());
var q1=Rebuild();
var next=CreatorSelection.Pick(q1.Snapshot.Queue,q1.Snapshot.Titles.Plans,q1.Snapshot.Titles.History,DateTimeOffset.UtcNow,
    gapFirst:true,directory:bundle,cancellation:ct,byCollection:NativeAlias.Index(store),receipts:store.NativePosts(uid0));
Console.WriteLine(string.Join(" ",next.Excluded.Keys));
Require(next.Next is {Episode:2,Enabled:true}&&next.Kind=="缺口"&&next.Next.FreshSha256==evidence.OutputHash,"真实 GPU 出片和回读通过，可由原生投稿器接续");
Declare(1);
Require(Rebuild().Snapshot.Queue.Items.Length==0&&!next.Next!.Fresh!.Verify(ct)&&File.Exists(target.Output),
    "总集数变更后旧候选也须重新核验，保留成片");
Declare(null);
var post=new NativePost(uid0,72,2,target.Title,evidence.OutputHash,0,"","传输中",DateTimeOffset.UtcNow);
store.ClaimPost(post);
Require(Rebuild().Snapshot.Queue.Items.Length==0&&Rebuild().Pending.All(x=>x.Raw.Episode!=2),"传输中的回执不可再次领取");
Require(NativeLibraryQueue.Build(store,bundle,uid0,ct,next.Next).Snapshot.Queue.Items is [{Episode:2}],"同一传输提交前仍能检查自身原片与成片证据");
store.AdvancePost(post,"已受理",2,"BV1234567802");
Require(NativeLibraryQueue.Build(store,bundle,uid0,ct,next.Next).Snapshot.Queue.Items.Length==0,"回执已受理后连原传输也不能重投");
Require(store.Control().Intent=="stopped","未启动正式任务");

