using System.Text.Json;
using System.Security.Cryptography;
using Xuji.Core;
using Xuji.Desktop;

// One explicit manual submission. The production queue must stay stopped. Native
// receipts go back to the desktop so a later automatic run cannot post it again.
if(args.Length is not (2 or 3)||args.Length==3&&args[2]!="--gap-7")return 2;
var mode=args[0];var directoryFile=args[1];
int ep=args.Length==2?11:7;
if(mode is not ("--stage" or "--read" or "--reconcile")&&mode!=$"--submit-BGM613256-E{ep}")return 2;
const string home=@"E:\Snow Output\序集桌面版",name="恐怖收集者";
const int subject=613256;
string source=$@"E:\Snow Output\下载\恐怖收集者\《恐怖收集者》第{ep}集.mp4";
string file=$@"E:\Snow Output\出片\恐怖收集者\《恐怖收集者》第{ep}集.mp4";
string digest=ep==11?"296058C81D36D3BBAF20925FEECC78E34436E44C248CB230041E53ED7535A836":"562219D344C10DCE8550C55A4C9E21BDC1777C33AFC0D42E637D6F674CEAEEA4";
string title=$"第{ep}话『恐怖收集者』【简中字幕】";
int coverIndex=ep==11?2:3;
const long season=9426626;
static void Check(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
static void Log(string message)=>Console.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
static async Task<string> ReadDigest(string path,CancellationToken ct){
    using var file=File.OpenRead(ShelfFiles.Sample(Path.GetDirectoryName(path)!,Path.GetFileName(path)));
    return Convert.ToHexString(await SHA256.HashDataAsync(file,ct));
}
try{
    using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(45));
    var ct=deadline.Token;
    Check(RuntimePaths.TestDirectory==null&&Path.GetFileName(RuntimePaths.Data)=="Studio"&&File.Exists(RuntimePaths.Database),"桌面资料库不可用");
    using var reference=JsonDocument.Parse(File.ReadAllBytes(directoryFile));
    var uid=reference.RootElement.GetProperty("Uid").GetInt64();
    var before=reference.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
    var baseline=before.Seasons.Single(g=>g.Id==season);
    Check(uid>0&&baseline.State==0&&baseline.Complete&&baseline.Members.Length==(ep==11?7:8)&&baseline.Title.Contains("恐怖收集者"),"预核目录变化");
    using var db=new Store(RuntimePaths.Database);
    var owner=db.Shows().Single(s=>s.Season==season.ToString());
    var generation=db.Control();
    void Guard(){
        Check(generation.Intent=="stopped"&&db.Control()==generation&&owner.Site==name&&owner.Id=="23sJJJJk"&&
            db.BangumiFor(owner.Id)==subject&&owner.Tracking&&owner.Upload&&owner.Download&&!db.MigrationExcluded(owner.Id)&&
            db.Shows().Single(s=>s.Season==season.ToString())==owner&&!db.IsShowRemoved(owner.Id)&&
            db.ReviewBlocks().All(h=>h.Show!=owner.Id||h.Episode!=0&&h.Episode!=ep)&&
            !db.Pauses().Any(x=>x.Paused&&(x.Scope=="upload"||x.Scope=="show"&&x.Key==owner.Id)),"授权、绑定或队列状态不符");
    }
    Guard();
    var posts=db.NativePosts(uid);
    var existing=posts.SingleOrDefault(p=>p.Collection==season&&p.Episode==ep);
    var follow=mode is "--read" or "--reconcile";
    if(follow)Check(existing is {Aid:>0}&&existing.Title==title&&existing.Sha256==digest,"无此集已受理回执");
    else Check(existing==null&&posts.All(p=>p.Sha256!=digest&&p.Title!=title),"已有任务或相同成片，禁止再次投稿");
    var catalog=CreatorAutoSnapshot.Load(Path.Combine(home,"artifacts","Creator-0.55.7"));
    var migrated=catalog.Queue.Items.SingleOrDefault(x=>x.Collection==season.ToString()&&x.Episode==ep);
    if(ep==7){
        Check(migrated is {Index:198,HasReceipt:false,Enabled:true,Throttled:false,Review:false,Replacement:false,
            Upload:"pending",Render:"done",RetryAt:null}&&migrated.Title==title,"待投索引 198 状态或标题变化");
        Check(posts.Any(x=>x.Collection==season&&x.Episode==11&&x.Bvid=="BV1TmUpzJEGq"&&x.Stage=="已公开入集并核序"),"上一集未闭环");
    }else Check(migrated==null,"已有迁入任务");
    // The imported title list contains the pending queue item's own reservation.
    // Require exactly one identity match. CreatorSelection verifies the original list again before submit.
    var history=catalog.Titles.History;
    if(migrated!=null){
        var self=new TitlePrior(migrated.Collection,migrated.Show,migrated.Episode,migrated.Title);
        Check(history.Count(x=>x==self)==1&&migrated.Show==name,"待投项与标题记录不唯一");
        history=history.Where(x=>x!=self).ToArray();
    }
    var suggestion=CreatorTitles.Suggest(season.ToString(),name,ep,catalog.Titles.Plans,history);
    Check(!suggestion.Duplicate&&suggestion.Title==title,"计划有重名或集号冲突");
    int[] Episodes(CreatorDirectory data){
        Check(data.Pages==Math.Max(1,(data.Videos.Length+49)/50)&&data.Seasons.All(g=>g.Complete&&g.Members.Length==g.Count),"回读目录不完整");
        var group=data.Seasons.Single(g=>g.Id==season);
        Check(group.Title==baseline.Title&&group.State==0,"合集身份变化");
        return group.Members.Select(id=>{
            var v=data.Videos.Single(v=>v.Aid==id);
            Check(v.State==0&&v.Title.Contains(name),"合集成员归属或状态异常");
            var labels=NativeOrder.Labels.Matches(v.Title);
            if(labels.Count!=1||!NativeOrder.TryNumber(labels[0],out int n))throw new InvalidDataException("无法核实集号");
            return n;
        }).ToArray();
    }
    var prior=Episodes(before);
    Check(prior.SequenceEqual(ep==11?new[]{1,2,3,4,8,9,10}:[1,2,3,4,8,9,10,11]),"基准集号不符");
    var work=Path.Combine(home,"tests","GapTrial558","local");
    if(ep==7)work=Path.Combine(work,"E7");
    var mediaFolder=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file)!)!,".序集工作区","手动投稿",$"BGM613256-E{ep}");
    var staged=Path.Combine(mediaFolder,title+".mp4");
    CreatorQueueItem Pick(CreatorDirectory data){
        Guard();
        var members=Episodes(data);
        Check(members.SequenceEqual(prior)&&baseline.Members.SequenceEqual(data.Seasons.Single(g=>g.Id==season).Members),"合集发生变化，停止提交");
        Check(data.Videos.All(x=>x.Title!=title)&&data.Videos.Where(x=>x.Title.Contains(name)).All(x=>baseline.Members.Contains(x.Aid)),"存在同番游离稿，禁止重复");
        var snapshot=CreatorAutoSnapshot.Load(AppContext.BaseDirectory).WithFresh(db).ApplyLibrary(db);
        var candidate=CreatorSelection.Pick(snapshot.Queue,snapshot.Titles.Plans,snapshot.Titles.History,DateTimeOffset.UtcNow,
            directory:data,cancellation:ct,byCollection:NativeAlias.Index(db),receipts:db.NativePosts(uid));
        var item=candidate.Next??throw new InvalidDataException("无可投条目 "+string.Join(" ",candidate.Excluded.Keys));
        Check((ep!=7||candidate.Kind=="缺口"&&item.Index==198)&&candidate.Eligible==1&&item.Title==title&&item.Episode==ep&&item.File==staged&&item.Enabled&&item.Collection==season.ToString()&&
              item.Upload=="pending"&&item.Render=="done"&&!item.Review&&!item.Replacement&&!item.HasReceipt,"和候选不符");
        Log($"PASS 全部 {data.Videos.Length} 稿与 {data.Seasons.Length} 合集 · {season} 顺序 [{string.Join(",",members)}] · 唯一候选 {item.Title}");
        return item;
    }
    if(!follow){
        var evidence=JsonSerializer.Deserialize<RenderEvidence>(File.ReadAllBytes(Path.Combine(work,"evidence.json")))!;
        if(ep==7&&mode=="--stage"){
            Check(evidence.OutputHash==digest&&evidence.Route==RenderRoute.Nvenc&&
                evidence.Output==Path.Combine(work,Path.GetFileName(file))&&evidence.SourceHash==await ReadDigest(source,ct),
                "原片或出片记录有变化");
            MediaEngine.RejectLinks(evidence.Output);MediaEngine.RejectLinks(file);
            using var pin=File.OpenRead(evidence.Output);
            Check(Convert.ToHexString(await SHA256.HashDataAsync(pin,ct))==digest,"出片内容与交接不符");
            if(!File.Exists(file))File.Copy(evidence.Output,file,false);
            var times=JsonSerializer.Deserialize<double[]>(File.ReadAllBytes(Path.Combine(work,"cover-times.json")))!;
            Check(times.Length==6&&times.All(x=>x>0&&x<1503.146667),"封面取样范围变化");
            var covers=times.Select((time,i)=>{
                string path=Path.Combine(work,$"E7-{i+1}.jpg");
                MediaEngine.RejectLinks(path);
                var image=File.ReadAllBytes(path);
                Check(image.Length is >1024 and <2000000&&image[0]==255&&image[1]==216,"封面待复核");
                return new{File=path,Seconds=time,Sha256=Convert.ToHexString(SHA256.HashData(image))};
            }).ToArray();
            var manifest=Path.Combine(work,"handoff.json");
            if(!File.Exists(manifest)){
                using var f=new FileStream(manifest,FileMode.CreateNew,FileAccess.Write);
                JsonSerializer.Serialize(f,new{Subject=subject,Season=1,Item=migrated! with{File=file,CollectionEpisodes=prior},
                    RawFile=source,Sha256=digest,Render=evidence with{Output=file},Covers=covers});
            }
        }
        Check(evidence.OutputHash==digest&&evidence.Output==(ep==11?file:Path.Combine(work,Path.GetFileName(file)))&&evidence.Route==RenderRoute.Nvenc&&
            evidence.SourceHash==await ReadDigest(source,ct)&&await ReadDigest(file,ct)==digest,"原件、NVENC 或成片证据不一致");
        MediaEngine.RejectLinks(staged);
        if(mode=="--stage"){
            Directory.CreateDirectory(mediaFolder);ShelfFiles.Folder(mediaFolder);
            if(!File.Exists(staged))File.Copy(file,staged,false);
            var item=migrated!=null?migrated with{File=staged,CollectionEpisodes=prior}:new CreatorQueueItem(1,season.ToString(),name,ep,title,staged,"done","pending",false,false,false,false,null,true,prior);
            var local=new CreatorAutoSnapshot(DateTimeOffset.UtcNow,new([item]),catalog.Titles);
            if(!File.Exists(Path.Combine(AppContext.BaseDirectory,CreatorAutoSnapshot.Name)))local.Export(AppContext.BaseDirectory);
        }
        Check(await ReadDigest(staged,ct)==digest,"投稿副本变化");
        Pick(before);
        if(mode=="--stage"){Log("PASS 计划标题、简中字幕原件、成片和上传副本已核对，尚未提交。");return 0;}
    }
    Check(CreatorProfile.Exists&&!CreatorProfile.Paused,"登录不可用或平台暂停");
    using var profile=new CreatorProfile();
    using var creator=new NativeCreator();
    try{
        var account=await creator.RestoreRemembered(profile,ct);
        Check(account.Uid==uid,"账号变化");
        var current=await creator.Sync(null,ct);
        Guard();
        var numbers=Episodes(current);
        if(follow){
            var video=current.Videos.SingleOrDefault(v=>v.Aid==existing!.Aid);
            Check(video!=null&&video.Title==title&&video.Bvid==existing!.Bvid,"回执身份尚未核实，不重复写入");
            var member=current.Seasons.Single(g=>g.Id==season).Members.Contains(existing!.Aid);
            Log($"账号 {current.Videos.Length} 稿 · {existing.Bvid} · 平台状态 {video!.State} · 回执 {existing.Stage} · 已入集 {member} · [{string.Join(",",numbers)}]");
            Check(current.Videos.Count(v=>v.Title==title)==1&&numbers.Distinct().Count()==numbers.Length&&
                numbers.Where(n=>n!=ep).Order().SequenceEqual(prior.Order()),"合集存在重复或其他成员变化，停止");
            if(mode=="--reconcile"&&video.State==0&&existing.Stage!="已公开入集并核序"){
                Guard();Log(await creator.Reconcile(RuntimePaths.Database,existing,ct));
                Log("处理后回执 "+db.NativePosts(uid).Single(x=>x.Aid==existing.Aid).Stage);
            }
            return 0;
        }
        var next=Pick(current);
        var japan=await JapanSeason.VerifyAsync(subject,ct);
        Check(japan.IsJapan&&japan.Entry.Id==subject&&japan.Entry.Chinese==name,"Bangumi 条目与产地待核");
        await creator.LoadCategories(ct);
        var category=NativeCreator.Preferred(creator.Categories,creator.Details);
        Check(category is {Animation:true,Tid:27},"分区变化");
        var cover=File.ReadAllBytes(Path.Combine(work,$"E{ep}-{coverIndex}.jpg"));
        using var handoff=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work,"handoff.json")));
        var root=handoff.RootElement;
        Check(root.GetProperty("Sha256").GetString()==digest&&root.GetProperty("Covers")[coverIndex-1].GetProperty("Sha256").GetString()==
            Convert.ToHexString(SHA256.HashData(cover)),"封面证据不一致");
        Guard();
        Log($"确认 {name} 第 {ep} 话 · {category!.Label} {category.Tid} · 默认自制 · 第 {coverIndex} 张封面 · 仅此一集");
        var submission=creator.PrepareSubmission(next,category,digest,true,"");
        var receipt=await submission.SubmitAsync(RuntimePaths.Database,new ProgressLog(),ct,cover);
        Log($"PASS 受理 {receipt.Bvid} · AID {receipt.Aid} · {receipt.Stage} · 尚待平台状态与入集回读");
        return 0;
    }catch(Exception ex){
        if(NativeCreator.RequiresPause(ex)){profile.Pause();Log("平台要求暂停，终止本轮。");}
        if(NativeCreator.NeedsLogin(ex))Log("登录失效。");
        throw;
    }
}catch(Exception ex){
    string reason=ex is InvalidDataException or InvalidOperationException&&!ex.Message.Contains("://")&&ex.Message.Length<200?ex.Message:"";
    Log("STOP "+ex.GetType().Name+" "+ex.InnerException?.GetType().Name+" "+reason);
    Console.WriteLine(ex.StackTrace?.Split('\n').FirstOrDefault(x=>x.Contains("Program."))?.Trim());
    return 1;
}
sealed class ProgressLog:IProgress<NativeProgress>{
    string last="";
    public void Report(NativeProgress p){
        var text=p.Total>0?$"上传 {p.Bytes*10/p.Total*10}%":p.Step;
        if(last==text||text.Contains("://")||text.Length>110)return;
        last=text;Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
    }
}
