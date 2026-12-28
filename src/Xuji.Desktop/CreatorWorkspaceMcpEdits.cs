using System.Text.Json;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    // Match an executable queue entry, never an episode number, unclaimed
    // local file or a prior account's retained view during a refresh.
    internal bool Reposting(NativeReview row)=>!closed&&uid==row.Uid&&
        claimedItem?.HistoricalRepost?.Target.InspectionKeys().Review==row;

    internal bool EditQueued(NativeReview row,NativeAutoSlot grant,CreatorDirectory verified){
        if(closed||uid!=row.Uid||Scope!=grant||ranking!=null||recheckSnapshot!=null||
            !ReferenceEquals(directory,verified)||claimedItem?.Revision==row||
            claimedItem?.HistoricalCandidate?.Target.InspectionKeys().Review==row)return false;
        bool Same(CreatorQueueItem item)=>item.Title==(item.HistoricalCandidate==null?row.SubmittedTitle:row.Title)&&item.Collection==row.Collection.ToString()&&
            item.Episode==row.Episode&&grant.Includes(item)&&(item.HistoricalCandidate is {} history?
                history.Target.InspectionKeys().Review==row&&item.Revision?.Aid==row.Aid&&
                item.Revision.Bvid==row.Bvid&&item.File==history.Local.Output:
                item.Revision==row&&item.File==row.Output);
        if(EditSequence(row)!=null)return true;
        return workflowPick?.Choices.Any(Same)==true||Current is {Revision.CanSubmitLinked:true} linked&&Same(linked);
    }
}

public sealed partial class CreatorWorkspace {
    internal CreatorReply ListEditReceipts(JsonElement args){
        CreatorReply Reply(bool ok,string state,string message,object? snapshot=null)=>
            new(ok,state,message,client?.Account!=null,slot!=null,running!=null||controlling,
                submit.IsEnabled,queue.Current?.Episode??0,receiptCount,snapshot);
        try{
            if(args.ValueKind!=JsonValueKind.Object)throw new ArgumentException();
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var arg in args.EnumerateObject())
                if(arg.Name is not ("offset" or "limit" or "aid" or "collection_id" or "state")||
                    !names.Add(arg.Name))throw new ArgumentException();
            int offset=RequiredInteger(args,"offset",0,int.MaxValue),limit=RequiredInteger(args,"limit",1,50);
            long? Id(string key)=>names.Contains(key)?RequiredLong(args,key,1,9_007_199_254_740_991):null;
            long? aid=Id("aid"),collection=Id("collection_id");
            string state=names.Contains("state")?RequiredString(args,"state",32):"all";
            if(!CreatorControlProtocol.EditReceiptStates().Contains(state,StringComparer.Ordinal))throw new ArgumentException();
            if(closed||client is not {Account:{Uid:>0} owner} active)
                return Reply(false,"loginRequired","当前账号尚未登录，无法读取编辑回执。",
                    new{current=false,total=(int?)null,offset,limit,has_more=false,items=Array.Empty<object>()});
            var now=DateTimeOffset.UtcNow;
            var directory=active.ObservedDirectory;
            string directoryState=DirectoryState(directory);
            var fresh=directoryState=="current"?directory:null;
            bool paused=CreatorProfile.Paused||flowOwner?.PreparingFlow!=true||slot is not {Continuous:true}||
                !slot.ValidAt(now)||rights.SelectedIndex!=0||follow.IsChecked!=true;
            NativeEditLive Live(NativeReview row){
                var status=queue.EditObservation(row);
                string? phase=queue.Reposting(row)?autoState=="transferring"?"transmitting":"checking":
                    status is {Active:true} observation?observation.State:null;
                bool deferred=trafficDeferred.GetValueOrDefault((owner.Uid,row.Aid))>now||
                    slot!=null&&(!slot.EpisodeReady(row.Collection.ToString(),row.Episode,now)||
                        !slot.SynopsisReady(row.Collection.ToString(),row.Episode,now));
                bool ready=phase==null&&!paused&&!deferred&&slot!=null&&fresh!=null&&active.Directory is {} baseView&&
                    queue.EditQueued(row,slot,baseView);
                var order=ready?queue.EditSequence(row):null;
                return new(phase,slot?.IsEditUnavailable(row)==true,ready,paused,deferred,order);
            }
            using var db=new Store(RuntimePaths.Database);
            var journal=db.ReadEditJournal(owner.Uid,aid,collection,fresh,Live,now);
            if(closed||client!=active||!ReferenceEquals(active.Account,owner)||!ReferenceEquals(active.ObservedDirectory,directory))
                return Reply(false,"unavailable","读取期间账号或目录已改变，本次未返回记录。");
            var all=journal.Rows;
            var matches=state=="all"?all:all.Where(x=>x.State==state).ToArray();
            int start=Math.Min(offset,matches.Length);
            var items=matches.Skip(start).Take(limit).ToArray();
            return Reply(true,"ok","已读取本机原稿编辑回执，未访问平台。",new{
                source="local_edit_journal",current=true,observedAt=now,
                directory=new{state=directoryState,used=fresh!=null,capturedAt=directory?.Captured},
                filter=new{aid,collection_id=collection,state},total=matches.Length,offset=start,limit,
                has_more=start+items.Length<matches.Length,items,
                summary=new{total=all.Length,active=all.Count(x=>x.Active),executable=all.Count(x=>x.Executable),
                    confirmed=all.Count(x=>x.ConfirmedCid!=null),historical=all.Count(x=>x.Historical),
                    unverifiedRecords=journal.UnverifiedRecords,
                    states=all.GroupBy(x=>x.State).OrderBy(x=>x.Key,StringComparer.Ordinal)
                        .Select(x=>new{state=x.Key,count=x.Count()}).ToArray()}
            });
        }catch(ArgumentException){return Reply(false,"invalid","请检查分页、稿件或合集编号和编辑状态。");}
        catch(Exception ex)when(ex is not OutOfMemoryException){
            return Reply(false,"unavailable","本机编辑回执暂时无法完整核实，没有更改任何稿件。");
        }
    }
}
