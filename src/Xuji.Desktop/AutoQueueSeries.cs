using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    // Keep the editable order, including parked rows. Only finished batches
    // are eligible for the foreground lane or its alternate during an edit.
    internal sealed class SeriesQueue {
        readonly Dictionary<int,SeriesPartRequest> requests=[];
        readonly HashSet<int> pending=[];
        (SeriesPartRequest Earlier,SeriesPartRequest Later,string Origin)? yielding;
        SeriesPartRequest? preparing;
        (CreatorQueueItem Item,DateTimeOffset Expires)? resume;
        DateTimeOffset? preparationExpires;
        internal bool PrioritizeResume{get;private set;}
        internal SeriesPartRequest? Request(CreatorQueueItem item)=>requests.GetValueOrDefault(item.Index);
        internal bool Waiting(CreatorQueueItem item)=>pending.Contains(item.Index);
        internal IEnumerable<SeriesPartRequest> Ordered(IEnumerable<CreatorQueueItem> choices)=>
            choices.Select(Request).OfType<SeriesPartRequest>();
        internal void Add(SeriesPartRequest request,bool complete){
            requests.Add(request.Item.Index,request);
            if(!complete)pending.Add(request.Item.Index);
        }
        internal SeriesPartRequest[] PreparationOrder(CreatorPick pick)=>
            Ordered(pick.Choices.Where(Waiting)).OrderByDescending(x=>ReferenceEquals(x,preparing)&&
                (preparationExpires==null||preparationExpires>DateTimeOffset.UtcNow)).ToArray();
        // A whole series may wait days for review. The single local buffer
        // can serve another show until a higher-ranked cut becomes possible.
        // Upload selection below always uses the stricter turn.Allows.
        internal static SeriesPartRequest[] PreparationGroup(IEnumerable<SeriesPartRequest> requests,UploadPriorityTurn turn){
            var rows=requests.ToArray();
            if(!turn.Active)return rows;
            var first=rows.Where(x=>turn.Allows(x.Item)).ToArray();
            if(first.Length>0||turn.Order.RequiredRank==int.MaxValue)return first;
            return rows.OrderBy(x=>turn.Order.Rank(x.Item)).ToArray();
        }
        internal void RetainPreparation(NativeAutoSlot permit,IEnumerable<CreatorQueueItem> choices){
            var all=Ordered(choices).ToArray();
            var keep=PreparationGroup(all,permit.PriorityTurn);
            if(keep.Length!=all.Length){
                var selected=keep.Select(x=>x.Item.Index).ToHashSet();
                foreach(var item in all)
                    if(!selected.Contains(item.Item.Index)&&permit.PreparedSeries.Has(item))
                        pending.Add(item.Item.Index);
            }
            permit.PreparedSeries.Retain(keep);
        }
        internal CreatorQueueItem? VerifiedResume(CreatorQueueItem[] choices)=>
            resume is {} turn&&turn.Expires>DateTimeOffset.UtcNow&&choices.Any(x=>ReferenceEquals(x,turn.Item))?turn.Item:null;
        // Show the one-turn override in both the grid and the execution
        // sequence. Keep waiting rows visible and never persist a new order.
        internal CreatorPick WithVisibleOrder(CreatorPick selected,CreatorQueueItem[] all){
            if(resume is not {} turn||!ReferenceEquals(selected.Next,turn.Item))return selected with{Choices=all};
            var reasons=new Dictionary<int,string>(selected.PriorityReasonsByIndex){[turn.Item.Index]=selected.Basis};
            return selected with{Choices=[turn.Item,..all.Where(x=>!ReferenceEquals(x,turn.Item))],
                PriorityReasonsByIndex=reasons};
        }
        internal void ManualOrderChanged(){
            preparing=null;
            preparationExpires=null;
            resume=null;
            PrioritizeResume=false;
        }
        // An unsent cache may fill the only slot before the checkpoint
        // becomes eligible. Never displace a claim or a borrowed prefix.
        internal void PlanResume(CreatorPick pick,Func<SeriesPartRequest,string?> lookup){
            var series=Ordered(pick.Choices).ToArray();
            if(series.Length==0||!Waiting(series[0].Item)||lookup(series[0]) is not {} origin)return;
            preparing=series[0];
            PrioritizeResume=true;
            if(series.FirstOrDefault(x=>!Waiting(x.Item)) is not {} later)return;
            yielding=(series[0],later,origin);
            pending.Add(later.Item.Index);
        }
        internal void ApplyResume(NativeAutoSlot permit,CreatorPick? current=null){
            var now=DateTimeOffset.UtcNow;
            bool Eligible(SeriesPartRequest request)=>permit.PriorityTurn.Allows(request.Item)&&
                !permit.IsClaiming(request.Collection,request.Item.Episode)&&
                permit.EpisodeReady(request.Item.Collection,request.Item.Episode,now)&&
                permit.SynopsisReady(request.Item.Collection,request.Item.Episode,now)&&
                (current==null||current.Choices.Any(x=>ReferenceEquals(x,request.Item)));
            if(preparing!=null&&(preparationExpires<=now||!Eligible(preparing))){
                if(yielding is {} stale)pending.Remove(stale.Later.Item.Index);
                yielding=null;
                ManualOrderChanged();
                return;
            }
            if(yielding is not {} pair)return;
            yielding=null;
            if(!Eligible(pair.Later)||
               !permit.PreparedSeries.YieldToEarlierResume(pair.Later,pair.Earlier,pair.Origin)){
                pending.Remove(pair.Later.Item.Index);
                ManualOrderChanged();
            }
        }
        internal void ScheduleResume(CreatorPick pick,IReadOnlyDictionary<string,int> manual,DateTimeOffset now,
            Func<SeriesPartRequest,SeriesContinuation?> lookup,Func<SeriesPartRequest,SeriesContinuation,bool> due,
            Func<SeriesPartRequest,SeriesContinuation,bool> verified,UploadPriorityOrder? priorities=null){
            // A continuation may move only within this pass's highest
            // priority group. Include ordinary rows when computing the group.
            var turn=UploadPriorityTurn.For(priorities??UploadPriorityOrder.Empty,pick.Choices,[]);
            var group=turn.Active?pick.Choices.Where(turn.Allows).ToArray():pick.Choices;
            // Ordinary rows cannot run during a whole-series turn. Do not
            // wait for their receipts to verify the earliest checkpoint.
            var focusedSeries=turn.Active&&turn.Order.Targets[turn.First] is {Episode:0} target?target.Collection:null;
            bool Explicit(CreatorQueueItem item)=>manual.ContainsKey(QueueKey(item.Collection,item.Episode))||
                priorities?.Contains(item.Collection,item.Episode)==true||
                item.Fresh?.Local?.HeldSplit!=null||item.Revision?.SingleSplit!=null;
            var series=Ordered(group).ToArray();
            if(series.Length==0)return;
            var hints=series.Select(x=>(Request:x,Hint:lookup(x))).Where(x=>x.Hint!=null&&x.Hint.Claimed<=now&&x.Hint.Expires>now)
                .OrderBy(x=>x.Hint!.Expires).ThenBy(x=>Waiting(x.Request.Item)).ToArray();
            foreach(var (request,hint) in hints){
                var item=request.Item;
                bool manualBefore=group.TakeWhile(x=>!ReferenceEquals(x,item)).Any(Explicit);
                if(manualBefore||item.Collection!=focusedSeries&&!due(request,hint!))continue;
                if(!Waiting(item)){
                    if(!Explicit(item)&&verified(request,hint!)){
                        resume=(item,hint!.Expires);
                        return;
                    }
                    continue;
                }
                if(!ReferenceEquals(request,series[0])&&Explicit(item))continue;
                // Keep the actual editable order intact. Change only which
                // batch is locally verified before the next foreground pick.
                var local=pick with{Choices=[item,..group.Where(i=>!ReferenceEquals(i,item))]};
                PlanResume(local,_=>hint!.Origin);
                preparationExpires=hint!.Expires;
                return;
            }
        }
        internal static SeriesQueue Build(Store db,long uid,NativeAutoSlot permit,ref CreatorPick pick,CancellationToken ct,
            CreatorAutoSnapshot snapshot,IReadOnlyDictionary<string,int> manual,bool automatic,UploadPriorityOrder? priorities=null){
            var result=new SeriesQueue();
            var policies=db.SeriesSplitSettings(uid).Where(s=>s.Collection>0).Select(s=>s.Collection.ToString()).ToHashSet();
            var singles=db.EpisodePostingModes(uid).Select(s=>(s.Collection.ToString(),s.Episode)).ToHashSet();
            var blocked=new HashSet<int>();
            foreach(var item in pick.Choices.Concat(pick.ParkedChoices)){
                if(!policies.Contains(item.Collection)&&!singles.Contains((item.Collection,item.Episode))||
                   item.Fresh==null||item.Fresh.Local?.HeldSplit!=null)continue;
                ct.ThrowIfCancellationRequested();
                try{
                    if(SeriesPartRequest.For(db,uid,item) is {} request)result.Add(request,permit.PreparedSeries.Has(request));
                }catch(InvalidDataException){
                    blocked.Add(item.Index);
                    pick.ExcludedByIndex[item.Index]="整部名单或新集绑定变化，等待复核。";
                }
            }
            if(automatic&&result.requests.Count>0&&db.ReadySeriesContinuations(uid) is {Count:>0} keys){
                var now=DateTimeOffset.UtcNow;
                NativePost[]? accepted=null;
                SeriesContinuation? Lookup(SeriesPartRequest request){
                    ct.ThrowIfCancellationRequested();
                    return keys.Contains((request.Collection,request.Item.Episode))&&request.Allowed(db,permit)?
                        db.FindSeriesContinuation(request):null;
                }
                bool Verified(SeriesPartRequest request,SeriesContinuation hint){
                    var item=request.Item;
                    if(permit.PreparedSeries.BorrowedParts(request) is not {} parts||
                       !db.MatchesSeriesContinuation(request,hint,parts)||!item.Fresh!.VerifyForPreparation(permit,uid,ct))return false;
                    var current=snapshot.ApplyForPreparation(db,NativePreparation.For(db,uid,permit)).Queue.Items.SingleOrDefault(x=>x.Index==item.Index);
                    return current is {Enabled:true,Review:false}&&request.Allowed(db,permit);
                }
                var candidates=blocked.Count==0?pick:pick with{Choices=pick.Choices.Where(i=>!blocked.Contains(i.Index)).ToArray()};
                result.ScheduleResume(candidates,manual,now,Lookup,(request,hint)=>
                    hint.Due(now,accepted??=db.OrdinaryAcceptances(uid,permit.AcceptedThisRun),request),Verified,priorities);
            }
            // Pick originally verified only the head. A waiting multipart
            // job must not let an unverified alternate jump that check.
            if(blocked.Count!=0||pick.Next!=null&&result.Waiting(pick.Next)){
                foreach(var item in pick.Choices){
                    if(blocked.Contains(item.Index)||result.Waiting(item))continue;
                    if(ReferenceEquals(item,pick.Next)||item.Fresh==null||item.Fresh.VerifyForPreparation(permit,uid,ct))break;
                    blocked.Add(item.Index);
                    pick.ExcludedByIndex[item.Index]="新成片、来源或权限已变化";
                }
            }
            if(blocked.Count!=0){
                foreach(var index in blocked){
                    string why=pick.ExcludedByIndex[index];
                    pick.Excluded[why]=pick.Excluded.GetValueOrDefault(why)+1;
                }
                pick=pick with{Choices=pick.Choices.Where(i=>!blocked.Contains(i.Index)).ToArray(),
                    ParkedChoices=pick.ParkedChoices.Where(i=>!blocked.Contains(i.Index)).ToArray()};
            }
            return result;
        }
        internal CreatorPick Executable(CreatorPick pick){
            if(resume==null&&pending.Count==0&&pick.Choices.Length==pick.Eligible)return pick;
            var choices=pick.Choices.Where(x=>!Waiting(x)).ToArray();
            var next=choices.FirstOrDefault();
            var result=pick with{Choices=choices,Eligible=choices.Length};
            if(VerifiedResume(choices) is {} verified)
                return result with{Next=verified,Kind=pick.KindsByIndex.GetValueOrDefault(verified.Index,"新增"),
                    Basis="已核验分 P 断点，优先接续剩余分段。"};
            if(ReferenceEquals(next,pick.Next))return result;
            return result with{Next=next,Kind=next==null?"":next.Revision!=null||next.HistoricalCandidate!=null?
                "补档":pick.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
                Basis=next==null?"等待整部名单的分 P 成片。":"其他集正在分 P，先传已完成的稿件。"};
        }
    }
    SeriesQueue seriesQueue=new();
    internal bool PrioritizeSeriesResume=>seriesQueue.PrioritizeResume;
    internal SeriesPartRequest? SeriesRequest(CreatorQueueItem item)=>seriesQueue.Request(item);
    internal SeriesPartRequest? ReadySeries=>workflowPick==null?null:seriesQueue.Ordered(workflowPick.Choices)
        .FirstOrDefault(x=>!seriesQueue.Waiting(x.Item)&&Scope is {} grant&&grant.PriorityTurn.Allows(x.Item)&&grant.PreparedSeries.Has(x));
    // Whole-series cuts have their own transfer lane. Prefer a ready
    // ordinary row on the foreground lane even if a cut ranks first.
    // Keep the complete visible order and all per-row priority reasons.
    static CreatorQueueItem? LaneHead(SeriesQueue series,CreatorQueueItem[] choices,UploadPriorityTurn turn)=>
        turn.Active?series.VerifiedResume(choices)??choices.FirstOrDefault():
            choices.FirstOrDefault(x=>series.Request(x)==null)??series.VerifiedResume(choices)??choices.FirstOrDefault();
    internal static CreatorPick ForegroundPick(SeriesQueue series,CreatorPick available,NativeAutoSlot permit){
        var now=DateTimeOffset.UtcNow;
        bool Free(CreatorQueueItem row)=>DispatchReady(permit,row,now)&&
            (!long.TryParse(row.Collection,out long id)||!permit.IsClaiming(id,row.Episode));
        var turn=permit.PriorityTurn;
        var choices=available.Choices.Where(x=>Free(x)&&turn.Allows(x)).ToArray();
        var next=LaneHead(series,choices,turn);
        if(ReferenceEquals(next,available.Next))return choices.Length==available.Choices.Length?available:
            available with{Choices=choices,Eligible=choices.Length};
        return available with{Next=next,Choices=choices,Eligible=choices.Length,
            Kind=next==null?"":next.Revision!=null?"补档":available.KindsByIndex.GetValueOrDefault(next.Index,"新增"),
            Basis=next==null?"等待可投稿件。":"分 P 独立传输，继续处理已就绪的其他稿件。"};
    }
    internal SeriesPartRequest[] PendingSeries=>workflowPick==null?[]:
        SeriesQueue.PreparationGroup(seriesQueue.PreparationOrder(workflowPick),Scope?.PriorityTurn??UploadPriorityTurn.None);
    internal bool PreferPriorityRender=>Scope?.PriorityTurn is {} turn&&turn.Order.RequiredRank<int.MaxValue&&
        !PendingSeries.Any(x=>turn.Allows(x.Item));
    internal bool MayPrepareSeries(NativeAutoSlot permit,CreatorQueueItem candidate)=>
        permit.PriorityTurn.Allows(candidate)||ReferenceEquals(Scope,permit)&&PreferPriorityRender;
    internal SeriesPartRequest? RenderingSeries;
    const string SeriesStage="整部名单分 P";
    const string SeriesWait="等待分 P 切片并核验全部分段，完成后按原顺序排片。";
}
