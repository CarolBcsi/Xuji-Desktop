using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    CancellationTokenSource? concurrentRender;
    string concurrentEpisode="";
    bool ParallelReviewRunning=>concurrentRender!=null;
    string ParallelReviewLabel=>focusedLabel+(ParallelReviewRunning?" · 后台出片"+concurrentEpisode:"");

    void CancelParallelReview(){
        // The task owns disposal. Do not allow another render before it releases its files.
        try{concurrentRender?.Cancel();}catch(AggregateException){}
    }

    internal static bool EligibleForParallel(NativeReview row,CreatorQueueItem? uploading,CreatorDirectory directory)=>
        !row.Passed&&!row.Restricted&&row.Action is NativeReview.First or NativeReview.Second or NativeReview.ReplacedAction&&
        row.Output.Length==0&&row.Digest.Length==0&&row.CanEdit&&
        !(uploading!=null&&uploading.Collection==row.Collection.ToString()&&uploading.Episode==row.Episode)&&
        Store.AutomaticReview(row,directory);

    void BeginParallelReview(NativeAutoSlot permit,NativeIdentity owner,CreatorQueueItem? uploading){
        if(closed||ParallelReviewRunning||slot!=permit||!permit.Continuous||flowOwner?.PreparingFlow!=true||
            CreatorProfile.Paused||client?.Account!=owner||client.Directory is not {} directory||
            directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50)||rights.SelectedIndex!=0||
            follow.IsChecked!=true||!permit.ValidAt(DateTimeOffset.UtcNow))return;
        var run=new CancellationTokenSource();
        concurrentRender=run;
        concurrentEpisode="";
        _=PrepareInBackground(permit,owner,directory,uploading,run);
    }

    // Only the dispatcher touches the active account, controls or mutable grant scope.
    // The media worker never calls a publishing method and has a separate DB connection.
    async Task PrepareInBackground(NativeAutoSlot permit,NativeIdentity owner,CreatorDirectory directory,
        CreatorQueueItem? uploading,CancellationTokenSource run){
        var token=run.Token;
        bool Current()=>!closed&&run==concurrentRender&&slot==permit&&client?.Account==owner&&
            !token.IsCancellationRequested&&permit.ValidAt(DateTimeOffset.UtcNow);
        int episode=0;
        try{
            var approved=permit.Approved;
            var priority=queue.Priority;
            var ascending=queue.Ascending;
            var database=RuntimePaths.Database;
            IReadOnlySet<(long Collection,int Episode)> allowed;
            (string Intent,long Generation) generation;
            using(var db=new Store(database)){
                if(!permit.SameScope(db,owner.Uid,DateTimeOffset.UtcNow))return;
                generation=db.Control();
                allowed=db.ReviewScope(owner.Uid,permit,directory,false);
            }
            var notify=new Progress<NativeReview>(row=>{
                if(!Current())return;
                episode=row.Episode;
                concurrentEpisode=$" · 第 {episode} 集 · {row.Action}";
                reviewNote.Text=$"正在后台出片 · {row.Title} · {row.Action}，投稿队列独立运行。";
            });
            var result=await Task.Run(async ()=>{
                using var read=new Store(database);
                bool Valid()=>!token.IsCancellationRequested&&permit.ValidAt(DateTimeOffset.UtcNow)&&
                    !CreatorProfile.Paused&&read.Control()==generation;
                foreach(var row in read.ReviewCandidates(owner.Uid,allowed)){
                    token.ThrowIfCancellationRequested();
                    if(!EligibleForParallel(row,uploading,directory))continue;
                    if(!Valid())return null;
                    var tail=ResolveReviewTail(row.Tail);
                    if(tail.Length==0)continue;
                    ReviewMediaSource? available;
                    try{available=read.FindReviewMedia(row,token);}
                    catch(Exception error)when(CreatorFreshProof.Rejected(error)){available=null;}
                    if(available==null){
                        read.NoteReviewPreparation(row,"等待匹配的本地原片与成片凭据");
                        continue;
                    }
                    ((IProgress<NativeReview>)notify).Report(row);
                    read.NoteReviewPreparation(row,"开始");
                    var file=await NativeReviewMedia.RenderAsync(database,row,directory,tail,null,token,Valid).ConfigureAwait(false);
                    if(file==null){read.NoteReviewPreparation(row,"素材凭据在核对期间变化，等待重新核验");continue;}
                    read.NoteReviewPreparation(row,"完成");
                    return $"{row.Title} · {row.Action}";
                }
                if(!Valid()||!permit.IncludesLocal)return null;
                var plan=NativeLibraryQueue.Build(read,directory,owner.Uid,token,uploading);
                var now=DateTimeOffset.UtcNow;
                plan=plan with{Pending=plan.Pending.Where(x=>
                    approved.Contains((x.Raw.Show,x.Subject,x.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)))&&
                    permit.OriginReady(x.Subject,now)&&permit.SynopsisReady(x.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture),x.Raw.Episode,now)&&
                    !(uploading!=null&&uploading.Collection==x.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)&&uploading.Episode==x.Raw.Episode)).ToArray()};
                var task=plan.Next(priority,ascending);
                if(task==null)return null;
                var encoder=read.ConfiguredEncoder()??throw new InvalidOperationException("请先配置 FFmpeg 和 ffprobe。");
                void Guard(){
                    token.ThrowIfCancellationRequested();
                    var key=(task.Raw.Show,task.Subject,task.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if(!Valid()||read.Dispatch().Mode!=WorkMode.Prepare||!approved.Contains(key)||
                        !NativeAutoSlot.Preview(read,owner.Uid).Contains(key)||read.BangumiFor(task.Raw.Show)!=task.Subject||
                        read.ConfiguredEncoder()!=encoder||read.IsReviewBlocked(task.Raw.Show,task.Season,task.Raw.Episode)||
                        !read.ReceptionRule(task.Raw.Show,task.Season).Includes(task.Raw.Episode)||
                        read.NativePosts(owner.Uid).Any(x=>x.Collection==task.Collection&&x.Episode==task.Raw.Episode))
                        throw new InvalidDataException("账号回执、追踪名单或目录权限发生变化，停止后台出片。");
                }
                Guard();
                var japan=await readOrigin(task.Subject,token).ConfigureAwait(false);
                if(!japan.IsJapan||japan.Type is not (2 or 6)||japan.Entry.Id!=task.Subject)
                    throw new InvalidDataException("未核实为日本番剧或剧场版，不自动出片。");
                Guard();
                await Dispatcher.InvokeAsync(()=>{
                    if(!Current())return;
                    episode=task.Raw.Episode;
                    concurrentEpisode=$" · 第 {episode} 集";
                    reviewNote.Text=$"正在后台出片 · {task.Detail}，投稿队列独立运行。";
                });
                await LocalEpisodeRender.PrepareAsync(task.Raw.Path,task.Output,encoder,"",null,token,Guard).ConfigureAwait(false);
                Guard();
                return task.Detail;
            },token);
            if(!Current()||result==null)return;
            using var refreshed=new Store(database);
            UpdateReviews(refreshed,owner.Uid);
            reviewNote.Text=$"后台出片完成 · {result}，等待下一轮排片核对。";
            if(running==null&&!controlling&&NextReadAt==null)ScheduleDirectoryRetry(DateTimeOffset.UtcNow.AddSeconds(1));
        }catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception error)when(error is not OutOfMemoryException){
            if(!Current())return;
            var issue=new CreatorFlowIssue("后台出片",0,episode);
            try{using var report=new Store(RuntimePaths.Database);report.RecordCreatorIssue(issue,error,true);}catch(Exception){}
            reviewNote.Text=$"{issue.Where} · {issue.Explain(error)}，保留待办，当前上传继续。";
        }finally{
            if(concurrentRender==run){concurrentRender=null;concurrentEpisode="";}
            run.Dispose();
            if(!closed)UpdatePostingHoldControls();
        }
    }
}
