namespace Xuji.Core;

public sealed partial class Store {
    // The in-process account snapshot is the only bridge from posting
    // preference to acquisition. It never supplies a media or upload grant.
    sealed record WatchUploadTurn(object Session,long Uid,CreatorDirectory Directory,UploadPriorityOrder Order,
        IReadOnlyList<UploadPriorityTarget> Targets,IReadOnlySet<(string Collection,int Episode)> Removed);

    WatchUploadTurn? ReadWatchUploadTurn(){
        if(CurrentPublicIndex() is not {} index||!MigrationTable("native_upload_priority"))return null;
        try{
            var order=UploadPriorities(index.Uid);
            if(!order.Targets.Any(t=>!t.ReadyOnly)||!NativeRepairPlan.Complete(index.Directory))return null;
            var enabled=NativeAutoSlot.PreparationOwners(this,index.Uid);
            var aliases=NativeAlias.Index(this,index.Directory);
            var owners=Shows().ToDictionary(x=>x.Id);
            var verified=new Dictionary<string,bool>();
            bool Bound(UploadPriorityTarget target){
                if(target.ReadyOnly||!enabled.Contains((target.Show,target.Subject,target.Collection)))return false;
                if(verified.TryGetValue(target.Collection,out bool known))return known;
                bool Verify(){
                    if(!owners.TryGetValue(target.Show,out var owner)||owner.Season!=target.Collection||
                       !long.TryParse(target.Collection,out long id)||HasSeriesStop(index.Uid,id)||
                       !aliases.TryGetValue(target.Collection,out var titles)||titles.Length==0||
                       index.Directory.Seasons.SingleOrDefault(g=>g.Id==id) is not {State:0} group)return false;
                    var names=new NativeAlias.Names(owner.Site,titles);
                    return names.Usable&&names.Exact(group.Title)&&
                        index.Directory.Seasons.Count(g=>names.Exact(g.Title)||names.Compatible(g.Title))==1;
                }
                return verified[target.Collection]=Verify();
            }
            var targets=order.Targets.Where(Bound).ToArray();
            if(targets.Length==0)return null;
            var removed=MigrationTable("manual_upload_queue")?
                ManualUploadQueue(index.Uid).Where(r=>r.Removed).Select(r=>(r.Collection,r.Episode)).ToHashSet():[];
            return new(index.Session,index.Uid,index.Directory,order,targets,removed);
        }catch(Exception ex)when(ex is InvalidDataException or System.Text.Json.JsonException or OverflowException or InvalidCastException){
            // A damaged optional posting preference cannot stall unrelated downloads.
            return null;
        }
    }
    bool CurrentWatchUploadTurn(WatchUploadTurn? turn,UploadPriorityTarget target,SourceRoute head){
        if(turn==null||ReadWatchUploadTurn() is not {} current||!ReferenceEquals(current.Session,turn.Session)||
           !ReferenceEquals(current.Directory,turn.Directory)||current.Uid!=turn.Uid||
           head.Show!=target.Show||target.ReadyOnly||target.Episode!=0&&target.Episode!=head.Episode||
           !current.Targets.Contains(target)||current.Removed.Contains((target.Collection,head.Episode))||
           BangumiFor(target.Show)!=target.Subject||
           Shows().SingleOrDefault(s=>s.Id==target.Show) is not {Tracking:true,Download:true,Upload:true} owner||
           owner.Season!=target.Collection||!WatchAllowed(owner,target.Subject,head.Season)||
           !WatchRouteAllowed(head,target.Subject))return false;
        return current.Order.Targets.SequenceEqual(turn.Order.Targets);
    }
}
