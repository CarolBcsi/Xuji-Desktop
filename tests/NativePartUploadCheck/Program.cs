using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;

if(args is ["--progress-only",var progressRoot]){PartProgressReadChecks.Run(progressRoot);return;}
bool parallel=args is [_,_,"--parallel-series" or "--parallel-series-conflict"];
if((parallel?args[..2]:args) is not [var encoder,var sandbox]||!Path.GetFullPath(sandbox).StartsWith(@"E:\",StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("需要本机 FFmpeg 和 E 盘隔离目录。");
string root=Directory.CreateDirectory(Path.Combine(Path.GetFullPath(sandbox),"parts-"+Guid.NewGuid().ToString("N"))).FullName;
MediaEngine.RejectLinks(root);
RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"db")).FullName;
Console.WriteLine(root);
using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
var ct=timeout.Token;
const string show="星港",id="90312";
void Check(bool ok,string text){
    if(!ok)throw new InvalidOperationException(text);
    Console.WriteLine("PASS "+text);
}
async Task Clip(string path,string filter,int seconds=4){
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",filter,
        "-f","lavfi","-i","sine=frequency=333:sample_rate=48000","-t",seconds.ToString(),
        ..NvencPipeline.Encode(16),"-c:a","aac","-ac","2",path],ct);
}
var dirs=new MediaFolders(Path.Combine(root,"原片"),Path.Combine(root,"成片"));
using var db=new Store(RuntimePaths.Database);
db.ConfigureEncoder(encoder);
db.UpsertLibraryShow(id,show,show,[],"72");
db.SaveBangumiCalendar([new(100,show,show,3,2026)]);
db.BindBangumi(id,100);
foreach(var flag in new[]{"tracking","download","upload"})db.SetPermission(id,flag,true);
MediaLibraryPaths.Save(db,MediaLibraryPaths.ReadForEdit(),dirs);
var tail=Path.Combine(root,"快速上传.mp4");
await Clip(tail,"color=c=red:size=640x360:rate=24",1);
var low=Path.Combine(root,"720.mp4");
await Clip(low,"testsrc2=size=1280x720:rate=24");
foreach(var ep in new[]{2,3}){
    if(parallel&&ep==3)break;
    var raw=MediaLibraryPaths.EpisodePath(dirs.Download,show,ep);
    var output=MediaLibraryPaths.EpisodePath(dirs.Output,show,ep);
    await Clip(raw,"testsrc2=size=1920x1080:rate=24"+(ep==2?"":",negate"));
    File.WriteAllText(raw+".download.json",JsonSerializer.Serialize(new{ok=true,status="downloaded-validated",title=show,
        output=raw,playUrl=$"https://www.fsdm03.com/vodplay/90312-1-{ep}.html",media=new{duration=1440}}));
    await LocalEpisodeRender.PrepareAsync(raw,output,encoder,tail,null,ct,ct.ThrowIfCancellationRequested);
}
if(parallel){
    await Clip(MediaLibraryPaths.EpisodePath(dirs.Download,"蓝鲸",3),"testsrc2=size=1920x1080:rate=24,negate");
    await ParallelSeriesCheck.Run(db,dirs,encoder,tail,Check,ct,args[2]=="--parallel-series-conflict");
    return;
}
using var mock=new Fixture();
// Both handlers are in memory and use only synthetic test data.
static NativeCreator Offline(Fixture mock,int uid){
    var client=new NativeCreator(mock,mock){FixtureSchedule=VirtualPreuploadSchedule.Clock};
    typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(client,new NativeIdentity(uid,"offline"));
    var fixtureForm=new CookieContainer();
    fixtureForm.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","fixture-only"));
    typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(client,fixtureForm);
    return client;
}
using var client=Offline(mock,99);
var directory=await client.Sync(null,ct);
await client.LoadCategories(ct);
var category=client.Categories.Single();
var origins=NativeLibraryQueue.Build(db,directory,99,ct).Snapshot.Queue.Items.OrderBy(x=>x.Episode).ToArray();
Check(origins.Select(x=>x.Episode).SequenceEqual([2,3]),"两集原件通过名单、合集、原片和成片检查");
var parts=origins.Select((x,n)=>new EpisodePart(n+1,$"第{x.Episode}话",x.File,x.FreshSha256!,0,0)).ToArray();
var group=origins[0] with{Fresh=null,Title=origins[0].Title+"【合辑 · 共2P】",Parts=parts,PartOrigins=origins};
var split=group with{PartOrigins=[origins[0]],Parts=[parts[0] with{Title="第1部分",Duration=2},
    parts[1] with{Title="第2部分",Start=2,Duration=2}]};
string digest=parts[0].Sha256;
string? Block(CreatorQueueItem x,string? expected=null)=>client.SubmissionBlock(x,category,expected??digest,true,"");
Check(Block(origins[0])==null&&NativeCreator.BuildSubmission(origins[0],category,true,"","one",null,"fixture")["videos"]!.AsArray().Count==1,
    "普通独立投稿保持单视频");
Check(Block(group)==null&&Block(split)==null,"按集合并和单集分段均可通过首 P 检查");
Check(Block(split with{Parts=[split.Parts[0]]})==null&&
    NativeCreator.BuildSubmission(split with{Parts=[split.Parts[0]]},category,true,"","one",null,"fixture")["videos"]![0]!["title"]!.GetValue<string>()=="第1部分",
    "只有一个 P 仍使用独立标题");
Check(Block(group,parts[1].Sha256)!=null&&Block(group with{File=parts[1].File})!=null,"拒绝首 P 文件或确认摘要被替换");
Check(Block(group with{Parts=[parts[1],parts[0]]})!=null&&Block(group with{PartOrigins=[origins[1],origins[0]]})!=null,
    "拒绝颠倒分 P 或原集关联");
Check(Block(split with{Parts=[split.Parts[0],split.Parts[1] with{Start=1}]})!=null&&
    Block(split with{Parts=[split.Parts[0],split.Parts[1] with{File=parts[0].File}]})!=null,
    "拒绝重叠区间和重复文件");
var progress=new Recorder();
async Task RefusePart(EpisodePart second,string message){
    var bad=split with{Parts=[split.Parts![0],second]};
    try{
        using var upload=await NativePartUpload.OpenAsync(bad,digest,db,[origins[0]],()=>{},progress,ct);
        throw new Exception("未拦截异常分 P");
    }catch(InvalidDataException e){
        Check(e.Message.Contains(message)&&mock.Tickets==0&&db.NativePosts(99).Length==0,$"第 2 P {message} 异常在传输和领取前拦截");
    }
}
await RefusePart(split.Parts[1] with{Sha256=new string('F',64)},"指纹");
await RefusePart(split.Parts[1] with{File=low},"1080p");
var command=client.PrepareSubmission(group,category,digest,true,"");
var intact=NativePartUpload.Freeze(group);
mock.Expected=parts.Select(p=>p.File).ToArray();
parts[1]=parts[1] with{Title="修改后",File="无效"};
origins[1]=origins[0];
var receipt=await command.SubmitAsync(RuntimePaths.Database,progress,ct);
Check(mock.Writes==1&&mock.Tickets==2&&mock.Merges==2&&receipt.Aid==201&&receipt.Stage=="已受理"&&
    db.NativePosts(99).Single()==receipt&&receipt.Sha256==digest,"两个 P 分别上传并合并，一次提交只保存一份首 P 回执");
Check(mock.Preuploads==2&&mock.EarlyGets==1&&mock.Sessions==2,
    "第二 P 在首段合并前取址一次，逐段确认后才创建下一个存储会话");
Check(db.ReadPartProgress(receipt) is {Total:2,MergedCount:2,PendingCount:0,Checkpoint:"none"}&&
    db.ReadPartProgress(receipt with{Aid=202})==null&&db.ReadPartProgress(receipt with{Bvid="BV0000000202"})==null,
    "已受理合辑使用完整媒体清单，拒绝其他 AID、BV 的回执");
Check(mock.Titles.SequenceEqual(["第2话","第3话"])&&mock.Files.SequenceEqual(["store1","store2"]),
    "确认后冻结清单，实际字节、远端编号和分 P 标题顺序一致");
Check(progress.Bytes.Count>=2&&progress.Bytes.SequenceEqual(progress.Bytes.OrderBy(x=>x))&&
    progress.Bytes.Last()==mock.Expected.Sum(path=>new FileInfo(path).Length),"分 P 总进度单调且总字节精确");
Check(db.PartCoverage(99).Contains((72L,3))&&db.PartCoverage(77).Count==0,"同一账号的非首集防重，不影响其他账号");
try{await command.SubmitAsync(RuntimePaths.Database,progress,ct);throw new Exception("重复受理");}
catch(InvalidOperationException){Check(mock.Writes==1,"同一授权对象不可二次提交");}
try{db.ClaimPost(receipt with{Episode=3,Title="其他标题",Aid=0,Bvid="",Sha256=new string('A',64),Stage="传输中"});
    throw new Exception("其他 P 重复");}
catch(InvalidDataException){Check(db.NativePosts(99).Length==1,"拒绝用新标题再次领取已合并的非首集");}
// Reopen independently of the publishing connection, including after a
// failed or acknowledged final submission. No storage credentials are saved.
(long Cid,bool Merged)[] ReadMerges(int uid){
    using var connection=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{
        DataSource=RuntimePaths.Database,Mode=Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly}.ToString());
    connection.Open();
    using var query=connection.CreateCommand();
    query.CommandText="""
        SELECT cid,merged IS NOT NULL FROM native_part_transfers
        WHERE uid=$uid AND season=72 AND ep=2 AND head_digest=$digest AND length(media_hash)=64 ORDER BY part
        """;
    query.Parameters.AddWithValue("$uid",uid);
    query.Parameters.AddWithValue("$digest",digest);
    using var rows=query.ExecuteReader();
    List<(long,bool)> items=[];
    while(rows.Read())items.Add((rows.GetInt64(0),rows.GetBoolean(1)));
    return [..items];
}
async Task Scenario(int uid,string scenario){
    using var sink=new Fixture(uid,scenario){Expected=mock.Expected};
    using var test=Offline(sink,uid);
    await test.Sync(null,ct);
    await test.LoadCategories(ct);
    var submission=test.PrepareSubmission(intact,test.Categories.Single(),digest,true,"");
    var updates=new Recorder();
    if(scenario=="gate")updates.BeforeSubmit=()=>db.StartSubmissionFrequencyHold(uid,DateTimeOffset.UtcNow);
    try{
        var result=await submission.SubmitAsync(RuntimePaths.Database,updates,ct);
        if(scenario!="resume")throw new Exception("意外受理");
        Check(result.Aid==201&&sink.Preuploads==3&&sink.EarlyGets==1&&sink.Sessions==2&&sink.Tickets==2&&sink.Merges==2&&sink.Writes==1&&
            sink.Files.SequenceEqual(["store1","store2"])&&ReadMerges(uid).SequenceEqual([(1L,true),(2L,true)]),
            "第二 P 预上传连接中断后仅补读该段参数，第一 P 不重传，分段合并证据持久化");
    }
    catch(InvalidDataException error)when(scenario=="gate"){
        Check(NativeCreator.SubmissionFrequencyRestricted(error)&&NativeCreator.ResponseEndpoint(error)==null&&
            sink.Writes==0&&db.NativePosts(uid).Single().Stage=="未提交，待复核"&&ReadMerges(uid).Length==2,
            "并行限频在最终提交前生效，未发送请求，不能充当 add 拒绝证明");
    }
    catch(NativeTransferException error)when(scenario=="406"){
        Check(error.PreuploadRefused406&&sink.Preuploads==2&&sink.EarlyGets==1&&sink.Sessions==1&&sink.Writes==0&&sink.Merges==1&&
            ReadMerges(uid).SequenceEqual([(1L,true)])&&db.NativePosts(uid).Single().Stage=="未提交，待复核",
            "第二 P 的 HTTP 406 不重试，保留首段合并证据");
        var held=db.NativePosts(uid).Single();
        Check(db.PartRefusalUntil(held)>DateTimeOffset.UtcNow.AddMinutes(9)&&
            db.PartRefusalUntil(held with{Uid=uid+1})==null,"分 P 拒绝退避跨同步保留且账号隔离");
        var deadline=DateTimeOffset.UtcNow.AddHours(4);
        db.RememberPartRefusal(held,2,2,deadline);
        Check(db.PartRefusalUntil(held)==deadline,"平台要求更晚时不提前复查");
        Check(db.NextPartRecheck(uid,DateTimeOffset.UtcNow)==deadline&&db.NextPartRecheck(uid,deadline)==null&&
            db.NextPartRecheck(uid+1,DateTimeOffset.UtcNow)==null,"仅当前账号未提交分 P 到期需要一次新目录");
        long other=uid+100000;
        var moment=DateTimeOffset.UtcNow;
        Check(db.HoldPreupload(other,moment,null)==null&&!db.PostingHoldActive(other,moment)&&
            db.SubmissionFrequencyUntil(other,moment)==null&&db.UploadQuotaUntil(other,moment)==null&&
            db.PreuploadUntil(uid,moment)==null&&db.HoldPreupload(other,moment.AddMinutes(11),deadline)==deadline&&
            db.PreuploadUntil(other,deadline)==null,"单次 406 只暂缓原稿，明确的上传地址等待跨稿生效，到期恢复");
    }
    catch(IOException)when(scenario=="lost-merge"){
        Check(sink.Preuploads==1&&sink.Sessions==1&&sink.Merges==1&&sink.Writes==0&&ReadMerges(uid).SequenceEqual([(1L,false)]),
            "合并响应丢失仅有意图记录，不当作成功，不重发合并");
    }
    catch(UploadQuotaWaitException)when(scenario=="quota"){
        Check(sink.Writes==1&&db.NativePosts(uid).Length==0&&db.PartCoverage(uid).Count==0&&
            db.UploadQuotaUntil(uid,DateTimeOffset.UtcNow)>DateTimeOffset.UtcNow,"明确额度拒绝才释放占位和分 P 映射");
    }
    catch(UploadQuotaWaitException)when(scenario=="preupload-day"){
        Check(sink.Writes==0&&sink.Preuploads==2&&sink.Merges==1&&
            db.NativePosts(uid).Single().Stage=="未提交，待复核"&&db.PartCoverage(uid).Contains((72L,3))&&
            ReadMerges(uid).SequenceEqual([(1L,true)])&&db.UploadQuotaUntil(uid,DateTimeOffset.UtcNow)>DateTimeOffset.UtcNow,
            "预上传日限保留原占位、集号与已合并首段，不冒充最终投稿拒绝");
    }
    catch(IOException)when(scenario=="interrupt"){
        Check(sink.Merges==1&&sink.Writes==0&&db.NativePosts(uid).Single().Stage=="未提交，待复核",
            "第二 P 中断没有发出提交请求");
    }
    catch(InvalidDataException)when(scenario=="ambiguous"){
        Check(sink.Writes==1&&db.NativePosts(uid).Single().Stage=="提交待核"&&db.PartCoverage(uid).Contains((72L,3)),
            "平台回执不完整保留所有 P 的占位");
        Check(db.ReadPartProgress(db.NativePosts(uid).Single()) is {Total:2,MergedCount:2,Checkpoint:"none"}&&sink.Writes==1,
            "提交待核仍可查看本机合并记录，不能领取断点或补发");
    }
    catch(PreSubmitInterruption failure)when(scenario=="storage-500"){
        var saved=db.NativePosts(uid).Single();
        Check(failure.InnerException is NativeTransferException {CanDefer:true,DiagnosticCode:"chunkNotConfirmed"}&&
            !NativeCreator.RequiresPause(failure)&&failure.Reservation==saved&&saved.Stage=="未提交，待复核"&&
            sink.Tickets==1&&sink.Sessions==1&&sink.Puts==1&&sink.Merges==0&&sink.Writes==0&&
            ReadMerges(uid).Length==0&&db.PartCoverage(uid).Contains((72L,3)),
            "含具体业务响应的 500 仅延期复核，保留原占位和全部 P 关联，不提交、不重发");
    }
    catch(PreSubmitInterruption failure)when(scenario=="storage-empty-500"){
        var saved=db.NativePosts(uid).Single();
        Check(failure.InnerException is NativeTransferException {CanDefer:true,DiagnosticCode:"chunkNotConfirmed"}&&
            !NativeCreator.RequiresPause(failure)&&failure.Reservation==saved&&saved.Stage=="未提交，待复核"&&
            sink.Preuploads==1&&sink.Tickets==1&&sink.Sessions==1&&sink.Puts==3&&sink.Merges==0&&sink.Writes==0&&
            ReadMerges(uid).Length==0&&db.PartCoverage(uid).Contains((72L,3)),
            "空 500 仅重试原会话同一范围两次，保留首 P 占位，不重建会话、不合并、不提交");
    }
    catch(InvalidDataException failure)when(scenario is "storage-403" or "storage-412" or "storage-429"){
        Check(NativeCreator.RequiresPause(failure)&&sink.Tickets==1&&sink.Puts==1&&sink.Merges==0&&sink.Writes==0&&
            db.NativePosts(uid).Single().Stage=="未提交，待复核"&&db.PartCoverage(uid).Contains((72L,3)),
            $"{scenario} 分片拒绝明确要求暂停，保留全部 P 占位，不重试、不合并、不提交");
    }
    catch(Exception failure)when(scenario is "disconnect" or "lost-response"){
        var saved=db.NativePosts(uid).Single();
        if(scenario=="disconnect")
            Check(sink.Writes==0&&saved.Stage=="未提交，待复核"&&failure is PreSubmitInterruption prior&&prior.Reservation==saved&&
                prior.Uid==uid&&prior.Collection==72&&prior.Episode==2&&prior.Subject==100&&prior.Digest==digest&&
                failure.InnerException is HttpRequestException,"最终提交之前连接重置，携带仅可先复核目录的明确凭据");
        else Check(sink.Writes==1&&saved.Stage=="提交待核"&&failure is HttpRequestException&&ReadMerges(uid).Length==2&&
            db.PartCoverage(uid).Contains((72L,3)),"最终提交后同一网络错误不得视为未提交，保留所有分 P");
    }
}
await Scenario(100,"interrupt");
await Scenario(101,"quota");
await Scenario(102,"ambiguous");
await Scenario(103,"lost-response");
await Scenario(104,"disconnect");
await Scenario(105,"storage-403");
await Scenario(106,"storage-412");
await Scenario(107,"storage-429");
await Scenario(108,"storage-500");
await Scenario(109,"resume");
await Scenario(110,"406");
await Scenario(111,"lost-merge");
await Scenario(112,"gate");
await Scenario(113,"preupload-day");
await Scenario(114,"storage-empty-500");

sealed class Recorder:IProgress<NativeProgress>{
    internal List<long> Bytes=[];
    internal Action? BeforeSubmit;
    public void Report(NativeProgress update){
        if(update.Step=="分片合并完成，正在提交")BeforeSubmit?.Invoke();
        if(update.Total>0)Bytes.Add(update.Bytes);
    }
}
