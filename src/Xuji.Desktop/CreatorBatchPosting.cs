using System.Collections.Concurrent;
using System.IO;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly CreatorBatchPostPanel batchPost=new();
    CreatorQueueItem[]? displayedBatch;
    bool batchPosting;
    void BindBatchPage(){
        batchPost.SubmitRequested+=SubmitBatch;
        batchPost.CancelRequested+=()=>{if(batchPosting)running?.Cancel();};
        IdentityChanged+=_=>{displayedBatch=null;batchPost.Works=WorkNames.Empty;batchPost.SetItems([]);};
    }
    string BatchBlock(){
        if(closed||client?.Account==null)return "请先登录投稿账号。";
        if(CreatorProfile.Paused)return "平台要求暂停，暂不能投稿。";
        if(CurrentQuota is {} due)return QuotaLabel(due);
        if(ManualTransferBlock is {} draining)return draining;
        if(slot!=null||waitingForFlow||ParallelReviewRunning||controlling)return "先停止自动投稿，再手动选择多集。";
        if(running!=null)return "工作台正在处理其他操作。";
        if(client.Directory is not {} data||!HasCurrentDirectory||DateTimeOffset.UtcNow-data.Captured>TimeSpan.FromMinutes(40))
            return "请先同步全部稿件，核对账号和合集。";
        if(rights.SelectedIndex!=0)return "批量投稿采用自制类型，请先核对投稿分区和自制权限。";
        return "";
    }
    void BatchControls(){
        if(!batchPosting&&!ReferenceEquals(displayedBatch,queue.BatchChoices)){
            displayedBatch=queue.BatchChoices;
            batchPost.Works=reviewWorks;
            batchPost.SetItems(displayedBatch);
        }
        var reason=BatchBlock();
        batchPost.SetState(reason.Length==0,batchPosting,reason);
    }

    async Task SubmitBatch(BatchPostRequest request){
        string reason=BatchBlock();
        if(reason!=""||client is not {Account:{} owner,Directory:{} directory} active){
            batchPost.Report(reason);return;
        }
        var items=request.Items;
        if(request.Parallelism is <1 or >3||!Enum.IsDefined(request.Mode)||items.Length==0||
           items.Any(x=>x.Fresh==null||!queue.BatchChoices.Contains(x))||
           items.DistinctBy(x=>(x.Collection,x.Episode)).Count()!=items.Length||
           request.Mode==BatchPostMode.Split&&(request.Split==null||items.Length!=1)||
           request.Mode==BatchPostMode.Combined&&(items.Length<2||items.Any(i=>i.Show!=items[0].Show||i.Collection!=items[0].Collection))){
            batchPost.Report("选择已变化，请同步并重新选择可投集。");return;
        }
        var groups=items.Select(x=>x.Collection).Distinct().ToDictionary(id=>id,id=>{
            var ids=directory.Seasons.SingleOrDefault(s=>s.Id.ToString()==id)?.Members.ToHashSet()??[];
            return active.Categories.FirstOrDefault(c=>c.Tid==overrides.GetValueOrDefault(id))??
                NativeCreator.Preferred(active.Categories,active.Details.Where(x=>ids.Contains(x.Aid)));
        });
        if(groups.Values.Any(c=>c==null)){
            batchPost.Report("有作品未能确定分区，请先在「排片与投稿」逐集核对分区。");return;
        }
        var preference=CaptureCoverPlan();
        var accepted=new ConcurrentQueue<NativePost>();
        var path=RuntimePaths.Database;
        bool success=false;
        batchPosting=true;
        try{
            await Run(async ct=>{
                step=new("批量投稿");
                var progress=new Progress<(string Message,double? Value)>(p=>{
                    if(!batchPosting||running?.Token!=ct)return;
                    status.Text=p.Message;batchPost.Report(p.Message,p.Value);
                });
                await Task.Run(()=>PostBatchAsync(request,path,active,owner,directory,groups,preference,accepted,progress,ct),ct);
                success=true;
            });
        }finally{
            batchPosting=false;
            if(!closed&&client?.Account==owner){
                foreach(var post in accepted){
                    acceptedThisSession.Add(post.Aid);
                    standaloneAccepted.Add(post.Aid);
                    lastAccepted=NativeReceiptView.From(post,active.Directory);
                }
                // The captured directory predates this batch. Even a completed
                // transfer cannot restore execution until receipts and account
                // state have been read back; Run may also have held on journal IO.
                success=success&&autoState!="held"&&!CreatorProfile.Paused;
                string note=success?"已提交，审核结果请看「回执与核序」。同步目录后继续排片。":status.Text;
                if(success&&!accepted.IsEmpty)await queue.BeginTargetedRecheck();
                else queue.BeginRecheck();
                Controls();
                string text=$"本批已受理 {accepted.Count} 条。"+note;
                status.Text=result.Text=text;
                batchPost.Report(text,success?1:null);
            }
        }
    }

    internal static async Task PostBatchAsync(BatchPostRequest request,string path,NativeCreator active,
        NativeIdentity owner,CreatorDirectory directory,Dictionary<string,NativeCategory?> groups,
        CoverPlan preference,ConcurrentQueue<NativePost> accepted,IProgress<(string,double?)> progress,CancellationToken ct){
        using var lease=new Store(path);
        var generation=lease.Control();
        var encoder=lease.ConfiguredEncoder()??throw new InvalidDataException("未配置 FFmpeg。");
        if(lease.UploadQuotaUntil(owner.Uid,DateTimeOffset.UtcNow) is {} due)throw new UploadQuotaWaitException(owner.Uid,due);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(active.Account!=owner||!ReferenceEquals(active.Directory,directory)||CreatorProfile.Paused||
               DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(40))
                throw new InvalidDataException("批量投稿的账号、目录或授权状态已变化。");
        }
        Guard();
        var original=request.Items;
        var names=CreatorLabels.Names(lease,directory);
        if(original.Any(x=>x.Fresh==null||active.SubmissionBlock(x,groups[x.Collection],x.FreshSha256,true,"")!=null))
            throw new InvalidDataException("存在不符合投稿条件的集，请核对合集、分区和文件。");
        using var gate=new PostingBatchGate(owner.Uid);
        CreatorQueueItem[] rows;
        if(request.Mode==BatchPostMode.Independent)rows=original.Select(x=>x with{BatchGate=gate}).ToArray();
        else{
            var sources=original.OrderBy(x=>x.Episode).ToArray();
            var head=sources[0];
            foreach(var x in sources){
                Guard();
                if(!x.Fresh!.Matches(x)||!x.Fresh.Verify(ct))throw new InvalidDataException("原集成片或素材发生变化。");
            }
            EpisodePart[] parts;
            if(request.Mode==BatchPostMode.Combined){
                parts=sources.Select((x,i)=>new EpisodePart(i+1,$"第 {x.Episode} 话",x.File,x.FreshSha256!,0,0)).ToArray();
            }else{
                var split=request.Split??throw new InvalidDataException("请指定分段参数。");
                split.Validate();
                var proof=head.Fresh!;
                string source,hash;
                if(proof.Local is {} local){
                    source=local.Raw.Path;
                    hash=LocalEpisodeRender.Read(source,head.File)?.SourceHash??throw new InvalidDataException("原片记录已变化。");
                }else{
                    using var raw=await lease.VerifyDeskClip(proof.ShowId,proof.Season,head.Episode,proof.Intake,false,ct);
                    source=raw.File;hash=raw.Sha256;
                }
                var review=new NativeReview(owner.Uid,long.Parse(head.Collection),head.Episode,0,"",head.Title,
                    0,false,NativeReview.ReplacedAction,""){Split=split,Input=new(source,0,0,hash)};
                parts=await NativePartRender.RenderAsync(path,review,source,hash,split,
                    new Progress<string>(s=>progress.Report((s,null))),ct,()=>{
                        Guard();
                        if(lease.Control()!=generation)throw new InvalidDataException("准备队列已变更。");
                    });
            }
            string title=head.Title;
            if(sources.Length>1)title+=$"【合辑 · 共{sources.Length}P】";
            rows=[head with{Fresh=null,File=parts[0].File,Title=title,Parts=parts,PartOrigins=sources}];
        }
        await NativeBatchTransfer.RunAsync(rows,request.Parallelism,async (row,index,token)=>{
            Guard();
            using var db=new Store(path);
            if(db.Control()!=generation)throw new InvalidDataException("本机任务已变化，已停止本批。");
            var hash=row.Parts?[0].Sha256??row.FreshSha256!;
            var command=active.PrepareSubmission(row,groups[row.Collection]!,hash,true,"");
            string label=$"{names.Resolve(row.Collection,row.Show,row.Title)} · 第 {row.Episode} 话";
            progress.Report(($"{label} · 核对正片并抽帧",null));
            var seconds=row.Parts!=null&&row.PartOrigins?.Length==1?row.Parts[0].Duration:
                await db.CoverProgrammeAsync(encoder,row.File,hash,token,(row.PartOrigins?[0]??row).Fresh?.Local?.Raw.Path);
            var images=await VideoCoverFrames.SampleAsync(encoder,row.File,token,seconds);
            var jpeg=PostingPreferences.SelectFrame(images,preference.For(row.Collection)).Jpeg;
            Guard();
            var meter=new Progress<NativeProgress>(x=>progress.Report((
                $"{label} · {x.Step} · 已受理 {accepted.Count}/{rows.Length}",x.Total>0?(double)x.Bytes/x.Total:null)));
            var receipt=await command.SubmitAsync(path,meter,token,jpeg);
            accepted.Enqueue(receipt);
            progress.Report(($"{label} · 已受理 {accepted.Count}/{rows.Length}",(double)accepted.Count/rows.Length));
        },ct);
    }
}
