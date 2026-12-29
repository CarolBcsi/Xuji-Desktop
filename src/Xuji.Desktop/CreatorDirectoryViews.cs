using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Only retain projections a user has actually opened during this read. In
    // particular the optional legacy view must not crawl the media folders every
    // time an automatic receipt is checked in the background.
    readonly HashSet<int> loadedViews=[];
    // An inactive page still owns rows and selections after a membership
    // readback. Keep it registered for cleanup on account change, even though
    // its contents must be rebuilt the next time the user opens it.
    readonly HashSet<int> dirtyViews=[];
    long displayUid;
    CreatorDirectory? displayDirectory;
    NativeDetail[] displayDetails=[];
    void ReleaseViews(){
        displayDirectory=null;displayDetails=[];displayUid=0;
        ShowDirectoryLinks(null);
        if(loadedViews.Contains(1))library.SetDirectory(null);
        if(loadedViews.Contains(2))map.SetData([],null,[],new());
        if(loadedViews.Contains(3))repairs.SetRows(null);
        if(loadedViews.Contains(7))olderReceipts.SetData(null,null);
        if(loadedViews.Contains(8))existingOrder.SetData(null,null);
        if(loadedViews.Contains(9))seasonManagement.Reset();
        loadedViews.Clear();dirtyViews.Clear();
    }
    void PopulateSelectedView(){
        var page=tabs.SelectedIndex;
        if(closed||displayUid<=0||client?.Account?.Uid!=displayUid||!ReferenceEquals(client.Directory,displayDirectory)||
            page is not (1 or 2 or 3 or 7 or 8 or 9)||loadedViews.Contains(page)&&!dirtyViews.Contains(page))return;
        var data=client.ObservedDirectory;
        try{
            if(page==1){
                if(data==null)library.SetVideos(displayDetails.Select(x=>
                    new DirectoryVideo(x.Aid,x.Bvid,x.Title,x.State,x.Status+" "+x.Reason)).ToArray());
                else library.SetAccountDirectory(data,displayUid);
            }else{
                using var db=new Store(RuntimePaths.Database);
                switch(page){
                    case 2:
                        var categories=client.Categories.ToDictionary(x=>x.Tid,x=>x.Label);
                        bool CurrentEpisode(CreatorEpisodeTarget target){
                            if(closed||displayUid!=target.Post.Uid||client?.Account?.Uid!=displayUid||
                                !ReferenceEquals(data,client.ObservedDirectory)||!ReferenceEquals(displayDirectory,client.Directory))return false;
                            using var live=new Store(RuntimePaths.Database);
                            return target.StillBound(live);
                        }
                        bool LocateOriginal(CreatorEpisodeTarget target){
                            if(!ReferenceEquals(map.SelectedTarget,target)||!CurrentEpisode(target)||
                                data==null||target.Captured!=data.Captured||target.Video.State!=0)return false;
                            tabs.SelectedIndex=1;
                            PopulateSelectedView();
                            return loadedViews.Contains(1)&&!dirtyViews.Contains(1)&&CurrentEpisode(target)&&
                                library.LocateOriginal(target);
                        }
                        map.SetData(displayDetails.Select(x=>x.Tid is int id&&categories.TryGetValue(id,out var name)
                            ?x with{Category=name}:x).ToArray(),data,db.Shows().ToArray(),NativeAlias.Index(db),
                            displayUid,db.NativePosts(displayUid),db.NativeSubjectsFor(displayUid),CurrentEpisode,LocateOriginal);
                        break;
                    case 3:
                        repairs.SetRows(data==null?null:NativeRepairAudit.Build(data,
                            db.Shows().Select(s=>s.Upload&&(db.MigrationExcluded(s.Id)||db.IsShowRemoved(s.Id))?
                                s with{Upload=false}:s).ToArray(),NativeAlias.Index(db),displayUid,db.NativePosts(displayUid)));
                        break;
                    case 7:olderReceipts.SetData(data,db);break;
                    case 8:existingOrder.SetData(data,db,displayUid,displayDetails);break;
                    case 9:seasonManagement.SetData(data,displayUid,db);break;
                }
            }
            loadedViews.Add(page);
            dirtyViews.Remove(page);
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            // Fail closed for a view, including partial table selections. Do not
            // affect an unrelated active transfer or retain an earlier account.
            switch(page){
                case 1:library.SetDirectory(null);break;
                case 2:map.SetData([],null,[],new());break;
                case 3:repairs.SetRows(null);break;
                case 7:olderReceipts.SetData(null,null);break;
                case 8:existingOrder.SetData(null,null);break;
                case 9:seasonManagement.Reset();break;
            }
            status.Text="本页数据暂时无法读取。请重新打开此页，或同步当前账号。";
        }
    }
    void LocateArchive(string id){
        tabs.SelectedIndex=1;
        PopulateSelectedView();
        library.Locate(id);
    }
}
