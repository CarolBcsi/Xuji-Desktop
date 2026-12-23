using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    DateTimeOffset? trafficReadAt;
    readonly Dictionary<(long Owner,long Aid),DateTimeOffset> trafficDeferred=new();

    void TrafficNotice(string message){
        autoState="waiting";
        status.Text=reviewNote.Text=automaticHint.Text=result.Text=message;
    }
    static bool ReadTrouble(Exception error)=>!NativeCreator.RequiresPause(error)&&!NativeCreator.NeedsLogin(error)&&
        error is HttpRequestException or TimeoutException or InvalidDataException or TaskCanceledException or System.Text.Json.JsonException;
    async Task ObserveTraffic(NativeCreator active,NativeIdentity user,CreatorDirectory directory,NativeAutoSlot permit,CancellationToken ct){
        if(permit!=cleanupGrant||!permit.Continuous)return;
        using var db=new Store(RuntimePaths.Database);
        trafficReadAt=null;
        void Schedule(DateTimeOffset time){
            if(trafficReadAt==null||time<trafficReadAt)trafficReadAt=time;
        }
        var posts=db.NativePosts(user.Uid);
        bool read=false;
        foreach(var row in db.NativeReviews(user.Uid).Where(x=>x.Edit?.Phase is NativeTrafficEdit.Editing or NativeTrafficEdit.Waiting)){
            if(!permit.HasCollection(row.Collection)||!row.Restricted)continue;
            var post=posts.SingleOrDefault(p=>p.Aid==row.Aid&&p.Bvid==row.Bvid&&p.Title==row.Title&&
                p.Collection==row.Collection&&p.Episode==row.Episode);
            if(post==null)continue;
            var edit=row.Edit!;
            var due=edit.Accepted+NativeTrafficEdit.Delay??edit.Started.AddMinutes(5);
            if(directory.Captured<due){Schedule(due);continue;}
            if(read||!Store.TrafficDirectoryMatches(row,directory,DateTimeOffset.UtcNow,true)){
                Schedule(DateTimeOffset.UtcNow.AddMinutes(5));continue;
            }
            read=true;
            try{
                var detail=await active.ReadOwnArchiveAsync(post,ct);
                ct.ThrowIfCancellationRequested();
                if(closed||active!=client||active.Account!=user||active.Directory!=directory||
                   slot!=permit||!permit.SameScope(db,user.Uid,DateTimeOffset.UtcNow))return;
                var next=db.CheckTrafficEdit(row,directory,detail);
                if(next.Edit?.Monitoring==true)Schedule(next.Edit.Accepted is {} stamp&&stamp+NativeTrafficEdit.Delay>directory.Captured?
                    stamp+NativeTrafficEdit.Delay:DateTimeOffset.UtcNow.AddMinutes(5));
                if(next!=row){
                    UpdateReviews(db,user.Uid);
                    result.Text=$"第 {row.Episode} 集 · {row.Bvid} · {next.Summary}";
                }
            }catch(Exception error)when(!ct.IsCancellationRequested&&ReadTrouble(error)){
                Schedule(DateTimeOffset.UtcNow.AddMinutes(5));
                reviewNote.Text=$"{post.Bvid} · 单稿状态未核实，仅延期回读。";
            }
        }
    }

    // null lets the regular queue proceed. true selects the sole linked
    // revision for the existing upload service. false completes this turn.
    async Task<bool?> PrepareTraffic(NativeCreator active,NativeIdentity user,CreatorDirectory directory,
        NativeAutoSlot permit,Action guard,CancellationToken ct){
        if(permit!=cleanupGrant||!permit.Continuous||Window.GetWindow(this) is not {} owner)return null;
        using var db=new Store(RuntimePaths.Database);
        var posts=db.NativePosts(user.Uid).Where(p=>p.Aid>0&&p.Stage=="已公开入集并核序").ToDictionary(p=>p.Aid);
        var rows=db.NativeReviews(user.Uid).Where(r=>r.Restricted&&r.CanEdit&&permit.HasCollection(r.Collection)&&
            posts.ContainsKey(r.Aid)&&(r.Action==NativeReview.First&&r.Edit==null||r.Edit?.Phase==NativeTrafficEdit.Alternate)&&
            trafficDeferred.GetValueOrDefault((user.Uid,r.Aid))<=DateTimeOffset.UtcNow&&
            Store.TrafficDirectoryMatches(r,directory,DateTimeOffset.UtcNow)&&Store.AutomaticReview(r,directory))
            .OrderByDescending(r=>r.Edit!=null).ThenBy(r=>r.Episode).ToArray();
        foreach(var row in rows){
            guard();
            var post=posts[row.Aid];
            step=new("回读及核对流量受影响的稿件",0,row.Episode);
            if(post.Episode!=row.Episode||post.Collection!=row.Collection||post.Bvid!=row.Bvid||post.Title!=row.Title)continue;
            if(row.Output==""){
                if(!await RenderNextReview(ct,user.Uid,new HashSet<(long,int)>{(row.Collection,row.Episode)}))continue;
                guard();
                TrafficNotice($"{row.Bvid} · {row.Action}已出片，重新读取完整账号目录后再处理。");
                fullReadRequired=true;
                nextAfterReceipt=DateTimeOffset.UtcNow;
                return false;
            }
            if(!row.CanSubmitLinked&&!ArchiveRemovalWindow.HasManagerProfile(user.Uid)){
                reviewNote.Text=$"{row.Bvid} · 已保留第一档成片。当前没有可用的原稿编辑授权，未提交修改。";
                continue;
            }
            if(DateTimeOffset.UtcNow-directory.Captured>TimeSpan.FromMinutes(5)){
                fullReadRequired=true;
                nextAfterReceipt=DateTimeOffset.UtcNow;
                TrafficNotice("正在更新限流稿的状态，未使用旧目录执行操作。");
                return false;
            }
            CreatorQueueItem? item;
            try{item=db.TrafficItem(row,directory,permit);}
            catch(InvalidDataException e){
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(10);
                reviewNote.Text=e.Message;continue;
            }
            if(item==null)continue;
            if(row.CanSubmitLinked){
                if(!permit.SynopsisReady(item.Collection,item.Episode,DateTimeOffset.UtcNow))continue;
                guard();
                queue.SelectRevision(item);
                await inspection;
                guard();
                if(!permit.Includes(item)||media.Verified(item)!=row.Digest)
                    throw new InvalidDataException("第二档修订的授权或成片发生变化，保留原稿。");
                return true;
            }
            var target=new ArchiveRemoval(user.Uid,NativeArchive.Directory(directory).Videos.Single(x=>x.Aid==row.Aid));
            if(!ArchiveRemoval.MatchesBatch([target],user.Uid,directory))continue;
            var encoder=db.ConfiguredEncoder()??throw new InvalidDataException("未配置视频探测器。");
            var path=ShelfFiles.Sample(Path.GetDirectoryName(row.Output)!,Path.GetFileName(row.Output));
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous);
            await db.RequirePublishQualityAsync(item,ct);
            var video=await LocalProgrammeQuality.ProbeAsync(path,encoder,ct,true);
            if(!video.Audio||!double.IsFinite(video.Duration)||
               Convert.ToHexString(await SHA256.HashDataAsync(file,ct))!=row.Digest)
                throw new InvalidDataException("换源成片校验失败，保留原稿。");
            guard();
            NativeArchiveReadback detail;
            try{detail=await active.ReadOwnArchiveAsync(post,ct);}
            catch(Exception e)when(!ct.IsCancellationRequested&&ReadTrouble(e)){
                trafficDeferred[(user.Uid,row.Aid)]=DateTimeOffset.UtcNow.AddMinutes(10);
                reviewNote.Text="未核实单稿身份，本次保留，其他作品继续。";continue;
            }
            guard();
            if(detail.Category!=permit.SelectedCategory?.Tid||detail.Copyright!=1||detail.Parts!=1||
               detail.Duration is not >0||detail.Cid is not >0||!detail.Normal&&!detail.Affected)continue;
            var reserved=db.ReserveTrafficEdit(row,detail,checked((long)Math.Round(video.Duration)),directory,permit);
            status.Text=$"{row.Bvid} · 正在核对创作中心的原稿换源入口。";
            void BeforeAction(){
                guard();
                if(active.Directory!=directory||!ArchiveRemoval.MatchesBatch([target],user.Uid,directory)||
                   !db.NativeReviews(user.Uid).Contains(reserved)||!db.NativePosts(user.Uid).Contains(post)||
                   !Store.TrafficDirectoryMatches(reserved,directory,DateTimeOffset.UtcNow)||
                   db.ProtectedForCleanup(user.Uid).Contains(row.Aid))
                    throw new InvalidDataException("原稿、回执或本次授权变化，停止换源。");
            }
            NativeEditOutcome outcome;
            try{outcome=await ArchiveRemovalWindow.ReplaceMatchedAsync(this,target,path,BeforeAction,ct);}
            catch(Exception e)when(!ct.IsCancellationRequested&&ReadTrouble(e)){outcome=NativeEditOutcome.Unconfirmed;}
            guard();
            var after=db.RecordTrafficOutcome(reserved,outcome);
            if(after.Edit?.Monitoring==true&&after.Edit.Phase!=NativeTrafficEdit.Held){
                var due=after.Edit.Accepted+NativeTrafficEdit.Delay??DateTimeOffset.UtcNow.AddMinutes(5);
                if(trafficReadAt==null||due<trafficReadAt)trafficReadAt=due;
            }
            nextAfterReceipt=DateTimeOffset.UtcNow.AddMinutes(2);
            UpdateReviews(db,user.Uid);
            TrafficNotice($"{row.Bvid} · {after.Summary}。其他任务继续排片。");
            return false;
        }
        return null;
    }
}
