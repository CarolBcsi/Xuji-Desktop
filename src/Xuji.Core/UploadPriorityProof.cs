using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    // Reuse the ranking directory and local queue. No directory crawl,
    // account API, media probe, or additional upload permission is needed.
    internal UploadPriorityOrder CheckSeriesPriorities(long uid,UploadPriorityOrder order,
        CreatorDirectory? directory,ManualUploadQueueEntry[] manual,NativeQueuePlan? plan,
        CancellationToken ct=default,Dictionary<string,string[]>? aliases=null){
        if(!order.HasWhole||uid<=0||directory==null)return order.HasWhole?new(order.Targets):order;
        var reports=new Dictionary<string,UploadSeriesAudit>();
        var targets=order.Targets.Where(x=>x.WholeSeries).ToArray();
        UploadPriorityOrder Result()=>new(order,uid,directory,reports,manual);
        if(!NativeRepairPlan.Complete(directory)){
            foreach(var target in targets)reports[target.Collection]=UploadSeriesAudit.Unknown("账号目录或合集成员待核");
            return Result();
        }
        ct.ThrowIfCancellationRequested();
        var now=DateTimeOffset.UtcNow;
        var tables=ReadProgressTables();
        var calendar=BangumiEntries().ToDictionary(x=>x.Id);
        var owners=Shows().ToLookup(x=>x.Season);
        var bindings=NativeSubjectsFor(uid);
        var seasons=directory.Seasons.ToDictionary(x=>x.Id);
        var entries=directory.Videos.Select(UploadPriorityDirectory.Parse).ToArray();
        var videos=entries.ToDictionary(x=>x.Video.Aid);
        var titles=entries.ToLookup(x=>x.Name);
        aliases??=NativeAlias.Index(this,directory);
        var receipts=NativePosts(uid).Where(p=>p.Uid==uid).ToLookup(p=>p.Collection);
        var reviews=NativeReviews(uid).Where(r=>r.Uid==uid).ToLookup(r=>r.Collection);
        var removals=new Lazy<ILookup<long,MissingReceiptDiagnostic>>(()=>MissingReceiptDiagnostics(uid).ToLookup(x=>x.Aid));
        var predecessors=new Lazy<Dictionary<long,NativePost>>(()=>PreviousForCleanup(uid).ToDictionary(x=>x.Aid));
        var blocks=ReviewBlocks().ToLookup(r=>r.Show);
        var omitted=manual.Where(x=>x.Removed).ToLookup(x=>x.Collection,x=>x.Episode);
        foreach(var target in targets){
            ct.ThrowIfCancellationRequested();
            try{reports[target.Collection]=Inspect(target);}
            catch(Exception ex)when(ex is InvalidDataException or ArgumentException or JsonException or RegexMatchTimeoutException){
                reports[target.Collection]=UploadSeriesAudit.Unknown("集数或身份资料待核");
            }
        }
        return Result();

        UploadSeriesAudit Inspect(UploadPriorityTarget target){
            var key=target.Collection;
            var subject=target.Subject;
            if(!long.TryParse(key,out var id)||!seasons.TryGetValue(id,out var group)||
               owners[key].ToArray() is not [var show]||show.Id!=target.Show||
               bindings.GetValueOrDefault(show.Id)!=subject||bindings.Count(x=>x.Value==subject)!=1||
               !calendar.TryGetValue(subject,out var entry)||ReadWatchSeason(show,entry,tables.Catalog) is not (>0 and var season))
                return UploadSeriesAudit.Unknown("作品、季或合集绑定待核");
            var names=new NativeAlias.Names(show.Site,aliases.GetValueOrDefault(key)??[]);
            var issues=new Dictionary<int,string>();
            string hold=UploadPriorityDirectory.Check(group,names,videos,titles,issues,out var published,
                (member,prior)=>VerifiedSplitPredecessor(receipts[id],reviews[id],predecessors.Value,member,prior));
            if(hold==""){
                if(HasSeriesStop(uid,id)||SeriesUploadHeld(show.Id)||blocks[show.Id].Any(b=>b.Episode==0))
                    hold="整部停投，需处理";
                else if(!show.Tracking)hold="追踪已关闭";
                else if(!show.Download)hold="下载已关闭";
                else if(!show.Upload)hold="投稿已关闭";
                else if(IsShowRemoved(show.Id))hold="已移出追番";
            }
            var declared=tables.Totals?DeclaredEpisodes(subject):null;
            var proof=tables.Proof?Proof(show.Id):null;
            if(proof!=null&&(proof.Subject!=subject||proof.Season!=season||proof.Title!=show.Site||
                proof.At>now||proof.Air==null||proof.Sites==null))proof=null;
            var vote=tables.Catalog?VoteForProgramme(show,subject,season,now,declared,proof):
                new EpisodeConsensus(declared,false,0){Reliable=declared!=null};
            var coverage=tables.Catalog?EpisodeProgress(show,season,subject,proof,now,boundVote:vote):
                ReadBoundProgress(tables,show,season,subject,proof,now);
            int? total=vote.Reliable?vote.Total:null;
            var local=new Dictionary<int,string>();
            var identified=new HashSet<int>();
            if(plan!=null){
                foreach(var p in plan.Schedule.Where(p=>p.Collection==key&&p.ShowId==show.Id&&p.Subject==subject&&p.Season==season))
                    local[p.Episode]=LocalLabel(p.Stage)??(p.State switch{
                        CreatorQueueWorkflowStates.WaitingDownload=>"缺原片待下载",CreatorQueueWorkflowStates.MetadataWait=>"排期待核",
                        CreatorQueueWorkflowStates.WaitingRender=>"待出片",_=>p.Review?"需处理":"待核对"
                    });
                foreach(var p in plan.Pending.Where(p=>p.Collection==id&&p.Raw.Show==show.Id&&p.Subject==subject&&p.Season==season)){
                    identified.Add(p.Raw.Episode);
                    local[p.Raw.Episode]="待出片";
                }
                foreach(var p in plan.Snapshot?.Queue.Items??[])
                    if(p.Collection==key&&p.Fresh?.ShowId==show.Id&&p.Fresh.Subject==subject&&p.Fresh.Season==season){
                        identified.Add(p.Episode);
                        local[p.Episode]=p.Render=="done"?"待投稿":"待出片";
                    }
                foreach(var p in plan.Holds.Where(p=>p.Collection==key&&p.ShowId==show.Id&&p.Episode>0)){
                    var reason=UploadPriorityDirectory.Restriction(p.Reason);
                    local[p.Episode]=LocalLabel(p.Stage)??(reason==""?"需处理":reason);
                }
            }
            var posts=receipts[id].ToLookup(p=>p.Episode);
            foreach(var g in posts){
                var post=g.First();
                if(g.Count()>1){issues[g.Key]="回执冲突";continue;}
                if(issues.GetValueOrDefault(g.Key) is "版权限制" or "涉色情待处理" or "审核中" or "转码中" or "处理中")continue;
                if(post.Stage!="已公开入集并核序"||post.Aid<=0||post.Updated>directory.Captured||
                   !published.TryGetValue(g.Key,out var member)||member.Video.Aid!=post.Aid||
                   member.Video.Bvid!=post.Bvid||member.Video.Title!=post.Title)
                    issues[g.Key]=post.Stage switch{
                        "已受理"=>"受理待核","提交待核"=>"提交待核","未提交，待复核"=>"未提交待复核",
                        "等待排序" or "排序待核"=>"排序待核","入集待核"=>"入集待核","传输中"=>"传输中",
                        _=>issues.GetValueOrDefault(g.Key,"回执或目录待核")
                    };
            }
            foreach(var r in reviews[id].DistinctBy(r=>r.Episode)){
                if(published.TryGetValue(r.Episode,out var member)&&r.Aid!=member.Video.Aid)continue;
                if(r.PendingEdit!=null)issues[r.Episode]="编辑待核";
                else if(r.Action==NativeReview.SexualHold)issues[r.Episode]="涉色情待处理";
                else if(r.ReviewedRestart&&r.CanSubmitRevision&&posts[r.Episode].ToArray() is [var before]&&
                        r.Reviewed!.Binds(r,before)&&EligibleReview(r,directory))
                    issues[r.Episode]=r.Output==""?"修订待出片":"换片已出片，待核稿";
                else if(r.Action!=NativeReview.Public&&UploadPriorityDirectory.Restriction(r.Reason) is {Length:>0} reason)
                    issues[r.Episode]=reason;
                else if(r.Action==NativeReview.Stop)issues[r.Episode]="单集停投";
                else if(r.CanEdit&&!published.ContainsKey(r.Episode))issues.TryAdd(r.Episode,r.Output==""?"修订待出片":"修订待核");
            }
            foreach(var bucket in posts){
                if(bucket.Count()!=1||bucket.First() is not {Aid:>0} current||videos.ContainsKey(current.Aid)||
                   published.ContainsKey(bucket.Key)||!issues.ContainsKey(bucket.Key))continue;
                var observation=removals.Value[current.Aid].FirstOrDefault(x=>x.Describes(current));
                if(observation==null)continue;
                bool deleted=observation.Evidence?.Deleted==true;
                if(observation.Code is "Copyright" or "CopyrightReturn" or "RightsComplaint")
                    issues[bucket.Key]=deleted?"原稿已删，版权待处理":"版权限制";
                else if(deleted&&observation.Code=="RemovedSplitReturn")issues[bucket.Key]="分 P 原稿已删，准备新稿";
                else if(deleted&&observation.Code=="PendingChange"&&issues[bucket.Key]=="编辑待核")
                    issues[bucket.Key]="原稿已删，编辑待核";
                else if(deleted&&issues[bucket.Key]=="受理待核")issues[bucket.Key]="已删待核";
            }
            foreach(var block in blocks[show.Id].Where(b=>b.Episode>0&&b.Season==season)){
                string reason=UploadPriorityDirectory.Restriction(block.Reason);
                if(reason!="")issues[block.Episode]=reason;
                else issues.TryAdd(block.Episode,"单集停投");
            }
            var seen=published.Keys.Concat(issues.Keys).Concat(identified);
            var due=UploadSeriesAudit.ScopeAndDate(total,coverage,proof?.Air??[],seen,now,out bool upcoming,out var nextAir);
            if(hold==""&&!upcoming&&(due.Length==0||
                total==null&&coverage.Aired.Length==0&&coverage.Available.Length==0))hold="总集数和已播范围待核";
            var rule=Subscription(show.Id,season);
            var removed=omitted[key].ToHashSet();
            var pending=new Dictionary<int,string>();
            int skipped=0;
            foreach(int ep in due){
                if(removed.Contains(ep)||!rule.Includes(ep)){skipped++;continue;}
                if(issues.TryGetValue(ep,out var issue)){
                    // A matched detail can explain a generic lock/return.
                    // Never replace an outstanding receipt or a content hold,
                    // or turn a blocked episode into permission to publish.
                    var detail=local.GetValueOrDefault(ep);
                    pending[ep]=issue is "已锁定" or "退回待处理" or "单集停投"&&
                        detail is "权利限制" or "版权限制" or "平台限制" or "涉色情待处理"?detail:issue;
                }
                else if(!published.ContainsKey(ep))pending[ep]=local.GetValueOrDefault(ep,"原片或稿件待核");
            }
            return new(total,due.Length,skipped,hold,pending){NextAir=nextAir};
        }
        // Project fixed statuses only. Never echo arbitrary provider text,
        // original archive identifiers, local paths or platform messages.
        static string? LocalLabel(string stage)=>stage switch{
            "权利限制" or "平台限制" or "原稿不可编辑" or "原稿暂缓" or "修改审核中" or
            "整部停投" or "单集停投" or "名单已关闭" or "集数待核" or "等待定点回查" or "补档回读" or
            "补档待下载" or "简中待查" or "来源暂停" or "来源待刷新" or "待补查来源" or "仅查集" or "下载待复查" or
            "原片质量预检" or "成片指纹核对" or "单集授权待核"=>stage,
            "本集停投"=>"单集停投","停投·涉色情"=>"涉色情待处理",_=>null
        };
    }
}
