using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class RepairCheck {
    sealed class UploadReport:IProgress<NativeProgress>{
        string last="";
        public void Report(NativeProgress p){
            string value=p.Total>0?$"上传 {p.Bytes*10/p.Total*10}%":p.Step;
            if(value!=last){Log(value);last=value;}
        }
    }

    static async Task<int> Deliver(string mode,string source,string target,int ep,CancellationToken ct){
        Require(CreatorProfile.Exists&&!CreatorProfile.Paused,"账号不可用或平台已请求暂停");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(source));
        var uid=doc.RootElement.GetProperty("Uid").GetInt64();
        var previous=doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        using var db=new Store(RuntimePaths.Database);
        var state=db.Control();
        var owner=db.Shows().Single(s=>s.Id==target);
        var id=long.Parse(owner.Season);
        var subject=db.BangumiFor(target)??0;
        Require(state.Intent=="stopped"&&uid>0&&db.NativePosts(uid).Any(p=>p.Bvid=="BV1TmUpzJEGq")&&
            (target,id,subject) is ("g3sJJJJk",9855976,617273) or ("3rsJJJJk",9855959,636023) or ("ersJJJJk",9774130,530104)&&
            ep is >0 and <=12,"账号、范围或回执不符");
        using var profile=new CreatorProfile();
        using var client=new NativeCreator();
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(db.Control()!=state||client.Account?.Uid!=uid||CreatorProfile.Paused||
                !NativeAutoSlot.Preview(db).Contains((target,subject,id.ToString()))||
                db.Shows().Single(s=>s.Id==target)!=owner||db.IsReviewBlocked(target,db.LocalOrdinal(owner,db.BangumiEntries().Single(s=>s.Id==subject)),ep))
                throw new InvalidOperationException("账号、运行状态、授权或绑定变化");
        }
        try{
            await client.RestoreRemembered(profile,ct);
            Guard();
            var old=previous.Seasons.Single(s=>s.Id==id&&s.Complete&&s.State==0);
            if(mode=="--verify-archive"){
                var post=db.NativePosts(uid).Single(p=>p.Collection==id&&p.Episode==ep);
                var v=previous.Videos.Single(v=>v.Aid==post.Aid&&v.Bvid==post.Bvid&&v.Title==post.Title);
                Log($"核对 {owner.Site} E{ep} · {v.Bvid} · 目录 {v.State} {v.Reason}");
                var detail=await client.ReadOwnArchiveAsync(post,ct);
                Guard();
                Log($"单稿 {detail.Bvid} · {detail.State} {detail.Status} {detail.Explanation} · 分P {detail.Parts} · 时长 {detail.Duration} · 分区 {detail.Category} · 自制 {detail.Copyright==1} · 有CID {detail.Cid>0} · 编辑标记 {detail.CanEdit?.ToString()??"未提供"} · 限流 {detail.Affected}");
                return 0;
            }
            Log($"核对 {owner.Site} E{ep} · 原预览 {old.Count} 个成员 · 同步中");
            var live=await client.Sync(null,ct);
            Guard();
            var group=live.Seasons.Single(g=>g.Id==id&&g.State==0&&g.Complete&&g.Count==g.Members.Length&&g.Title==old.Title);
            var posts=db.NativePosts(uid).Where(p=>p.Episode==ep&&p.Collection==id).ToArray();
            if(mode=="--sync-follow"){
                GrantSnapshot(live,uid);
                db.ObserveReviews(uid,live);
                foreach(var existingPost in db.NativePosts(uid).Where(p=>p.Collection is 9855976 or 9855959 or 9774130&&p.Aid>0)){
                    var row=live.Videos.SingleOrDefault(v=>v.Aid==existingPost.Aid&&v.Bvid==existingPost.Bvid&&v.Title==existingPost.Title);
                    var review=db.NativeReviews(uid).SingleOrDefault(r=>r.Aid==existingPost.Aid);
                    Log($"{existingPost.Bvid} · 第{existingPost.Episode}话 · 目录 {row?.State} {row?.Reason} · 审核流 {review?.Summary}");
                }
            }
            if(mode is "--follow" or "--sync-follow"){
                foreach(var restored in db.RepairBindings(uid).Where(x=>x.Done&&x.Target is 9855959 or 9855976)){
                    var targetGroup=live.Seasons.Single(x=>x.Id==restored.Target&&x.Complete&&x.State==0);
                    var info=await client.ReadSeasonInfoAsync(targetGroup.Id,ct);
                    var names=targetGroup.Members.Select(aid=>live.Videos.Single(x=>x.Aid==aid).Title).ToArray();
                    var summary=BangumiSynopsis.ReviewedSeason(restored.Plan.Subject);
                    var sameCover=NativeCreator.CoverLeaf(info.Cover)==NativeCreator.CoverLeaf(restored.Cover);
                    Log($"合集 {targetGroup.Id} · 标题一致 {targetGroup.Title==restored.Plan.Title&&info.Title==targetGroup.Title} · 封面一致 {sameCover} · 简中正文一致 {summary.Length>0&&summary==info.Description} · {string.Join("、",names)}");
                }
                var post=posts.Single();
                var video=live.Videos.SingleOrDefault(v=>post.Aid==v.Aid&&post.Title==v.Title&&post.Bvid==v.Bvid);
                Require(video!=null,"稿件回执待回读，未重投");
                Log($"{video!.Bvid} 平台状态 {video.State} · {video.Reason} · 本地 {post.Stage} · 已入集 {group.Members.Contains(video.Aid)}");
                if(video.State==0&&post.Stage!="已公开入集并核序"){
                    Guard();
                    Log(await client.Reconcile(RuntimePaths.Database,post,ct));
                    Log("回查后 "+db.NativePosts(uid).Single(x=>x.Aid==post.Aid).Stage);
                }
                return 0;
            }
            Require(mode=="--post-missing"&&posts.Length==0&&group.Members.SequenceEqual(old.Members),"已有或在途稿件，或合集成员变化，未提交");
            var items=NativeLibraryQueue.Build(db,live,uid,ct).Snapshot.Queue.Items.Where(x=>x.Collection==owner.Season&&x.Episode==ep).ToArray();
            Require(items.Length==1,"当前账号下不具备唯一的本地待投成片");
            var item=items[0];
            var proof=item.Fresh!;
            Require(proof?.Local is {Caption:"简中"}&&proof.Subject==subject&&proof.ShowId==target&&proof.Verify(ct)&&
                item.Title.Contains("简中字幕")&&item.Title.Contains(owner.Site)&&item.Revision==null&&
                !item.Replacement&&!item.Throttled&&!item.HasReceipt&&item.Enabled&&!item.Review&&
                !live.Videos.Any(v=>v.Title==item.Title)&&CreatorDirectoryPlan.Evaluate(live,item,aliases:NativeAlias.For(db,item.Collection)).Action=="已匹配",
                "成片、字幕、授权或同集查重未通过");
            var japan=await JapanSeason.VerifyAsync(subject,ct);
            Require(japan.Id==subject&&japan.IsJapan&&japan.Title==owner.Site,"Bangumi 作品身份待核");
            var air=await TrackingCalendar.FetchAsync(subject,ct);
            Require(air.Count(a=>a.Episode==ep&&DateOnly.TryParse(a.Airdate,out var d)&&d<=DateOnly.FromDateTime(DateTime.Now))==1,"缺少已播排期依据");
            await client.LoadCategories(ct);
            var category=NativeCreator.Preferred(client.Categories,client.Details);
            Require(category is {Animation:true,Tid:27},"分区待核");
            var encoder=db.ConfiguredEncoder()!;
            var duration=await db.CoverProgrammeAsync(encoder,item.File,proof!.Digest,ct);
            Require(duration is >0,"没有原片边界");
            var covers=await VideoCoverFrames.SampleAsync(encoder,item.File,ct,duration);
            Require(covers.Length>0&&covers.All(x=>x.Seconds>0&&x.Seconds<duration),"封面待核");
            Guard();
            Log($"已核对 {live.Videos.Length} 稿 / {live.Seasons.Length} 个合集 · 缺集 {item.Title} · 公开自制 · {category!.Label} · {covers.Length} 张正片候选中选取 {covers[0].Seconds:F2} 秒 · 合集 {id}");
            var submission=client.PrepareSubmission(item,category,proof.Digest,true,"");
            var receipt=await submission.SubmitAsync(RuntimePaths.Database,new UploadReport(),ct,covers[0].Jpeg);
            Log($"PASS 已受理 {receipt.Bvid} · {receipt.Stage} · 需回查平台状态和入集顺序");
            return 0;
        }catch(Exception ex){
            if(NativeCreator.RequiresPause(ex)){profile.Pause();Log("平台要求暂停，停止后续请求。");}
            if(NativeCreator.NeedsLogin(ex))Log("登录已失效");
            throw;
        }
    }
}
