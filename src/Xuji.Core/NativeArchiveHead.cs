using System.Text.Json;

namespace Xuji.Core;

internal sealed class ArchiveRefreshRequiredException(Exception? cause=null,string context=""):
    IOException("近期稿件、原稿或合集与已核实目录不符，请重新同步后核对。",cause){
    // Generated labels and numeric IDs only. Do not propagate a server message.
    internal string Explanation {get;}=context;
}

public sealed partial class NativeCreator {
    static int HeadPages(int oldCount,int growth)=>Math.Max(1,(growth+Math.Min(20,oldCount)+49)/50);
    static async Task<T> ReadForArchiveGuard<T>(Func<Task<T>> fetch){
        try{return await fetch().ConfigureAwait(false);}
        catch(Exception ex)when((ex is InvalidDataException or JsonException or KeyNotFoundException or FormatException)&&
            !NeedsLogin(ex)&&!RequiresPause(ex)&&!DailyQuotaReached(ex)){
            throw new ArchiveRefreshRequiredException(ex,"稿件或合集响应无法核实");
        }
    }

    internal static async Task RecheckContinuousArchives(CreatorDirectory directory,
        Func<int,Task<string>> fetch,Func<NativePost,Task<NativeArchiveReadback>> read,Action guard,
        Store db,NativePost pending,CreatorQueueItem item){
        if(item.ContinuousReview is not {} run||run.Accepted==null||
           pending is not {Stage:"传输中",Aid:0,Bvid:""}||pending.Episode!=item.Episode||
           pending.Collection.ToString(System.Globalization.CultureInfo.InvariantCulture)!=item.Collection||
           pending.Title!=item.Title||pending.Sha256!=NativePartUpload.ReceiptDigest(item))
            throw new ArchiveRefreshRequiredException();
        long uid=pending.Uid;
        var accepted=run.Accepted.ToArray();
        void CheckClaim(){
            guard();
            if(!run.Grant.OwnsClaim(item)||!run.Grant.SameScope(db,uid,DateTimeOffset.UtcNow)||
               accepted.Length!=run.Grant.Accepted||accepted.Any(p=>p.Uid!=uid||!run.Grant.AcceptedHere(p)))
                throw new ArchiveRefreshRequiredException();
        }
        CheckClaim();
        var revisions=db.NativeReviews(uid).Where(r=>r.Collection==pending.Collection&&r.Episode==item.Episode).ToArray();
        var previous=db.PreviousForCleanup(uid);
        var protectedAids=revisions.Select(r=>r.Aid).Concat(previous.Where(p=>p.Collection==pending.Collection&&
            p.Episode==pending.Episode).Select(p=>p.Aid)).ToHashSet();
        if(item.Revision is {} prior&&!revisions.Contains(prior))throw new ArchiveRefreshRequiredException();
        var added=await RecheckArchiveHead(directory,fetch,guard,accepted,protectedAids).ConfigureAwait(false);
        // ClaimPost moves the prior receipt to native_previous before transfer.
        // Compare older drafts outside the observed prefix by their exact BV.
        int checkedRows=HeadPages(directory.Videos.Length,added.Length)*50-added.Length;
        foreach(var old in directory.Videos.Skip(checkedRows).Where(v=>protectedAids.Contains(v.Aid))){
            if(previous.Where(p=>p.Aid==old.Aid&&p.Collection==pending.Collection&&p.Episode==item.Episode&&
               p.Bvid==old.Bvid&&p.Title==old.Title).ToArray() is not [var receipt])throw new ArchiveRefreshRequiredException();
            guard();
            var detail=await ReadForArchiveGuard(()=>read(receipt)).ConfigureAwait(false);
            string reason=ArchiveReason(detail.Status,detail.Explanation);
            if(detail.Uid!=uid||detail.State==0&&detail.Pending||
               old!=new DirectoryVideo(detail.Aid,detail.Bvid,detail.Title,detail.State,reason))
                throw new ArchiveRefreshRequiredException();
        }
        CheckClaim();
        var current=db.NativePosts(uid);
        if(!current.Contains(pending))throw new ArchiveRefreshRequiredException();
        if(added.Length==0)return;
        foreach(var video in added){
            var receipt=accepted.Single(p=>p.Aid==video.Aid);
            if(receipt.Collection==pending.Collection&&receipt.Episode==pending.Episode||receipt.Title==item.Title||
               !run.Grant.HasCollection(receipt.Collection)||!current.Concat(previous).Contains(receipt))
                throw new ArchiveRefreshRequiredException();
        }
        // Check the extra identities against the same aliases and episode
        // rules, retaining the original directory's age and memberships.
        var check=directory with{Videos=[..added,..directory.Videos],Pages=(added.Length+directory.Videos.Length+49)/50};
        if(item.Revision is {} revision)
            check=revision.Restricted?db.TrafficPreflight(revision,check,run.Grant):
                db.RevisionDirectory(uid,check,pending.Collection);
        if(CreatorDirectoryPlan.Evaluate(check,item,aliases:NativeAlias.For(db,item.Collection)).Action!="已匹配")
            throw new ArchiveRefreshRequiredException();
    }

    // This is a guard for a write against an existing verified directory. A
    // first page is never a replacement directory or proof that a post is gone.
    internal static async Task<DirectoryVideo[]> RecheckArchiveHead(CreatorDirectory directory,
        Func<int,Task<string>> fetch,Action guard,IReadOnlyCollection<NativePost> accepted,IReadOnlySet<long> protectedAids){
        if(!NativeRepairPlan.Complete(directory))throw new ArchiveRefreshRequiredException(context:"原目录已过期或不完整");
        var old=directory.Videos;
        var expected=old.ToDictionary(v=>v.Aid);
        var bvids=old.Select(v=>v.Bvid).ToHashSet(StringComparer.Ordinal);
        var receipts=new Dictionary<long,NativePost>();
        foreach(var p in accepted){
            if(p.Stage!="已受理"||p.Aid<=0||p.Bvid is not {Length:12}||!p.Bvid.StartsWith("BV",StringComparison.Ordinal)||
               !p.Bvid.All(char.IsAsciiLetterOrDigit)||string.IsNullOrWhiteSpace(p.Title)||!receipts.TryAdd(p.Aid,p)||
               expected.TryGetValue(p.Aid,out var prior)&&(prior.Bvid!=p.Bvid||prior.Title!=p.Title))
                throw new ArchiveRefreshRequiredException(context:"本轮受理回执有重复或身份不一致");
        }
        var seen=new HashSet<long>();
        var additions=new List<DirectoryVideo>();
        int pages=1,total=-1;
        for(int index=1;index<=pages;index++){
            ArchiveRefreshRequiredException Mismatch(string note)=>new(context:$"近期稿件第 {index} 页 · {note}");
            guard();
            var json=await ReadForArchiveGuard(()=>fetch(index)).ConfigureAwait(false);
            try{
                using var doc=JsonDocument.Parse(json,new JsonDocumentOptions{AllowDuplicateProperties=false});
                var body=doc.RootElement;
                if(N(body,"code")!=0||N(body,"total") is not long reported||reported<old.Length||reported>10000)
                    throw Mismatch($"总数减少或响应异常，原有 {old.Length} 条");
                if(index==1){
                    total=(int)reported;
                    int growth=total-old.Length;
                    // Leave enough old identities to check the boundary even
                    // when a burst of verified posts fills the first page.
                    if(growth>receipts.Count||growth>100)throw Mismatch($"增加 {growth} 条，本轮回执 {receipts.Count} 条");
                    pages=HeadPages(old.Length,growth);
                }
                var rows=Field(body,"rows");
                if(reported!=total||rows.ValueKind!=JsonValueKind.Array||rows.GetArrayLength()!=Math.Min(50,total-50*(index-1)))
                    throw Mismatch("分页总数变化或缺行");
                foreach(var row in rows.EnumerateArray()){
                    if(N(row,"aid") is not long aid||aid is <=0 or >9007199254740991||!seen.Add(aid)||
                       N(row,"state") is not long state||state is <int.MinValue or >int.MaxValue||
                       Field(row,"reason").ValueKind is not (JsonValueKind.String or JsonValueKind.Undefined))
                        throw Mismatch("稿件编号重复或状态字段无效");
                    var current=new DirectoryVideo(aid,S(row,"bvid"),S(row,"title"),(int)state,S(row,"reason"));
                    if(expected.TryGetValue(aid,out var previous)){
                        if(previous==current)continue;
                        if(previous.Bvid!=current.Bvid||previous.Title!=current.Title)
                            throw Mismatch($"稿件 {aid} 的 BV 号或标题变动");
                        if(protectedAids.Contains(aid)||!OrdinaryReviewProgress(previous,current)){
                            var who=protectedAids.Contains(aid)?"本集原稿":"其他稿件";
                            var change=previous.State==current.State?$"状态 {current.State} 的说明有变动":
                                $"状态 {previous.State} → {current.State}";
                            throw Mismatch($"{who} {aid} · {change}");
                        }
                    }else{
                        if(!receipts.TryGetValue(aid,out var receipt)||receipt.Bvid!=current.Bvid||receipt.Title!=current.Title||
                           protectedAids.Contains(aid)||!bvids.Add(current.Bvid)||!OrdinaryReviewProgress(null,current))
                            throw Mismatch($"新增稿件 {aid} 与回执不符或状态异常");
                        additions.Add(current);
                    }
                }
            }catch(JsonException ex){throw new ArchiveRefreshRequiredException(ex,$"稿件第 {index} 页格式异常");}
        }
        // All growth must be explained by this run. Permit reordering inside
        // the observed prefix, never a missing old row filled by an extra AID.
        if(additions.Count!=total-old.Length||old.Take(seen.Count-additions.Count).Any(v=>!seen.Contains(v.Aid)))
            throw new ArchiveRefreshRequiredException(context:"近期稿件缺失或新增数量与回执不一致");
        guard();
        return additions.ToArray();
    }

    static bool OrdinaryReviewProgress(DirectoryVideo? before,DirectoryVideo now){
        static int Step(DirectoryVideo video){
            string reason=video.Reason.Trim().TrimEnd('。');
            return video.State switch{
                -60 when reason is "" or "转码中"=>1,
                -6 when reason is "" or "处理中"=>2,
                -30 when reason is "" or "审核中" or "待审核"=>3,
                -1 when reason is "" or "审核中" or "待审核"=>4,
                0 when reason is "" or "开放浏览" or "已开放浏览" or "公开" or "已公开"=>5,
                -2 when reason is "" or "退回" or "已退回" or "退回仅自见" or "稿件中发现问题" or
                    "退回仅自见 · 稿件中发现问题"=>5,
                _=>0
            };
        }
        int next=Step(now);
        if(before==null)return next>0;
        int start=Step(before);
        // A detail read can omit the generic explanation supplied by the
        // list. Keep the allowlist on BOTH sides and never exchange 0 and -2.
        return start>0&&(start<next||start==next&&before.State==now.State);
    }
}
