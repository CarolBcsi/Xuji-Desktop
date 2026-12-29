using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    // Captured on the UI thread. A worker only receives a mode or this
    // immutable account-local map, never a live selector or an image.
    internal sealed record CoverPlan(PostingCoverMode Fallback,IReadOnlyDictionary<long,PostingCoverMode> ByCollection){
        internal PostingCoverMode For(long id)=>ByCollection.GetValueOrDefault(id,Fallback);
        internal PostingCoverMode For(string collection)=>long.TryParse(collection,out var id)?For(id):Fallback;
    }
    internal CoverPlan CaptureCoverPlan(){
        var fallback=queue.SelectedPreferences.Cover;
        var empty=new CoverPlan(fallback,ReadOnlyDictionary<long,PostingCoverMode>.Empty);
        if(closed||client is not {Account:{} owner,Directory:not null} active)return empty;
        try{
            return ReadAccountPage(owner.Uid,db=>db.CollectionCoverBasis(this,active) is {} basis?
                new CoverPlan(fallback,db.CollectionCovers(owner.Uid,basis)):empty);
        }catch(Exception error)when(error is SqliteException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException){
            System.Diagnostics.Trace.TraceWarning("读取合集封面设置失败，沿用本轮默认。");
            return empty;
        }
    }
    PostingCoverMode CoverFor(long id){
        var fallback=queue.SelectedPreferences.Cover;
        if(closed||id<=0||client is not {Account:{} owner,Directory:not null} active)return fallback;
        try{return ReadAccountPage(owner.Uid,db=>db.ReadWorkspaceCover(this,active,id))??fallback;}
        catch(Exception error)when(error is SqliteException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException){
            System.Diagnostics.Trace.TraceWarning("无法读取单个合集的封面设置，沿用本轮选择。");
            return fallback;
        }
    }
    void ChooseQueueCover(CreatorQueueItem? item){
        // Resolve before loading the next file. Do not touch a manual frame
        // again in SelectedAsync or on a background directory refresh.
        var mode=item!=null&&item.Revision==null&&long.TryParse(item.Collection,out var id)?
            CoverFor(id):queue.SelectedPreferences.Cover;
        covers.Prefer(mode);
    }
    sealed record CoverTarget(long Id,string Title,bool Duplicate,bool Custom){
        public override string ToString()=>(Custom?"已设 · ":"")+(Duplicate?$"#{Id} · ":"")+Title;
    }
    readonly Expander coverOptions=new(){Name="CollectionCoverOptions",Margin=new(0,0,0,5),Header="按合集选封面"};
    readonly TextBox coverQuery=new(){Name="CollectionCoverQuery",Margin=new(0,3,0,4),MinWidth=0};
    readonly ComboBox coverCollection=new(){Name="CoverCollection",IsTextSearchEnabled=true,MaxDropDownHeight=258,
        HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new(5,4,5,4),MinWidth=0,FontSize=13};
    readonly ComboBox collectionMode=new(){Name="CollectionCoverMode",SelectedIndex=0,FontSize=13,Padding=new(5,4,5,4),
        Items={"跟随排片默认","细节优先","靠前","居中","靠后"},MinWidth=0,Margin=new(0,0,5,0)};
    readonly Button saveCollectionMode=Button("保存");
    readonly TextBlock collectionModeNote=CreatorVisual.Text("");
    NativeIdentity? coverOwner;
    CreatorDirectory? coverDirectory;
    CoverTarget[] coverTargets=[];
    IReadOnlyDictionary<long,PostingCoverMode> savedModes=ReadOnlyDictionary<long,PostingCoverMode>.Empty;
    bool bindingCover;
    void BuildCollectionCovers(){
        saveCollectionMode.Name="SaveCollectionCover";
        saveCollectionMode.Margin=new(0);saveCollectionMode.Padding=new(10,4,10,4);
        saveCollectionMode.IsEnabled=false;
        AutomationProperties.SetName(coverQuery,"按名称或编号筛选可用合集");
        AutomationProperties.SetName(coverCollection,"要单独设置封面的合集");
        AutomationProperties.SetName(collectionMode,"本合集的自动取帧位置");
        AutomationProperties.SetName(saveCollectionMode,"保存这个合集的封面取帧设置");
        var line=new DockPanel{Margin=new(0,5,0,2)};
        DockPanel.SetDock(saveCollectionMode,Dock.Right);
        line.Children.Add(saveCollectionMode);line.Children.Add(collectionMode);
        collectionModeNote.TextWrapping=TextWrapping.Wrap;
        coverOptions.Content=new StackPanel{Margin=new(8,3,2,4),Children={
            CreatorVisual.Text("只设置新稿的自动取帧位置。手选图片和原稿封面不会保存到这里。"),
            CreatorVisual.Search(coverQuery,"搜索合集名称或编号…"),coverCollection,line,collectionModeNote}};
        coverOptions.Expanded+=(_,_)=>LoadCoverOptions();
        coverOptions.Collapsed+=(_,_)=>ClearCoverOptions();
        coverCollection.SelectionChanged+=(_,_)=>{if(!bindingCover)ShowCoverSelection();};
        collectionMode.SelectionChanged+=(_,_)=>{if(!bindingCover)ShowCoverSave();};
        coverQuery.TextChanged+=(_,_)=>{if(!bindingCover)FilterCoverOptions((coverCollection.SelectedItem as CoverTarget)?.Id);};
        saveCollectionMode.Click+=(_,_)=>SaveCoverSelection();
        IdentityChanged+=_=>ClearCoverOptions();
        queue.CollectionCoverOptions.Content=coverOptions;
    }
    internal void OpenCollectionCovers(){
        OpenPostPage(0);
        if(closed||tabs.SelectedIndex!=0)return;
        if(!HasCurrentDirectory){
            status.Text="按合集选封面需要先登录并同步稿件与合集。";
            return;
        }
        if(coverOptions.IsExpanded)LoadCoverOptions();else coverOptions.IsExpanded=true;
        Dispatcher.InvokeAsync(()=>{
            if(!closed&&coverOptions.IsVisible){coverOptions.BringIntoView();coverQuery.Focus();}
        },System.Windows.Threading.DispatcherPriority.Loaded);
    }
    void ClearCoverOptions(){
        bindingCover=true;
        try{
            coverOwner=null;coverDirectory=null;coverTargets=[];
            savedModes=ReadOnlyDictionary<long,PostingCoverMode>.Empty;
            coverQuery.Clear();coverCollection.ItemsSource=null;collectionMode.SelectedIndex=0;
            coverCollection.ToolTip=null;collectionModeNote.Text="";
            collectionMode.IsEnabled=saveCollectionMode.IsEnabled=false;
        }finally{bindingCover=false;}
    }
    void LoadCoverOptions(long? preferred=null){
        if(!coverOptions.IsExpanded)return;
        bool same=coverOwner!=null&&ReferenceEquals(coverOwner,client?.Account);
        var query=same?coverQuery.Text:"";
        preferred??=same?(coverCollection.SelectedItem as CoverTarget)?.Id:null;
        ClearCoverOptions();
        if(!HasCurrentDirectory||client is not {Account:{} owner,Directory:{} directory} active){
            collectionModeNote.Text="先登录并同步稿件与合集。";return;
        }
        try{
            var modes=ReadAccountPage(owner.Uid,db=>db.CollectionCoverBasis(this,active) is {} basis?
                db.CollectionCovers(owner.Uid,basis):null);
            if(modes==null){collectionModeNote.Text="请先同步全部稿件和合集，再设置取帧位置。";return;}
            coverOwner=owner;coverDirectory=directory;savedModes=modes;
            var allowed=directory.Seasons.Where(g=>g.Id>0&&g.State==0&&g.Complete).ToArray();
            var duplicates=allowed.GroupBy(g=>g.Title,StringComparer.CurrentCultureIgnoreCase)
                .Where(g=>g.Skip(1).Any()).Select(g=>g.Key).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            coverTargets=allowed.Select(g=>new CoverTarget(g.Id,g.Title,duplicates.Contains(g.Title),modes.ContainsKey(g.Id)))
                .OrderByDescending(g=>g.Custom).ThenBy(g=>g.Title,StringComparer.CurrentCultureIgnoreCase).ThenBy(g=>g.Id).ToArray();
            if(preferred==null&&long.TryParse(queue.Current?.Collection,out long id))preferred=id;
            bindingCover=true;
            try{coverQuery.Text=query;}finally{bindingCover=false;}
            FilterCoverOptions(preferred);
        }catch(Exception e)when(e is not OutOfMemoryException){
            ClearCoverOptions();collectionModeNote.Text="暂时无法读取本机设置，请稍后重新展开。";
        }
    }
    void FilterCoverOptions(long? preferred){
        if(coverOwner==null)return;
        var q=coverQuery.Text.Trim();
        var choices=q.Length==0?coverTargets:coverTargets.Where(c=>
            c.Title.Contains(q,StringComparison.CurrentCultureIgnoreCase)||c.Id.ToString().Contains(q,StringComparison.Ordinal)).ToArray();
        bindingCover=true;
        try{
            coverCollection.ItemsSource=choices;
            coverCollection.SelectedItem=choices.FirstOrDefault(t=>t.Id==preferred)??choices.FirstOrDefault();
        }finally{bindingCover=false;}
        ShowCoverSelection();
    }
    void ShowCoverSelection(){
        var target=coverCollection.SelectedItem as CoverTarget;
        bindingCover=true;
        try{
            collectionMode.SelectedIndex=target!=null&&savedModes.TryGetValue(target.Id,out var mode)?(int)mode+1:0;
            coverCollection.ToolTip=target==null?null:target.Title+" · "+target.Id;
            collectionMode.IsEnabled=target!=null;
        }finally{bindingCover=false;}
        ShowCoverSave();
    }
    bool CoverChoiceCurrent()=>HasCurrentDirectory&&ReferenceEquals(coverOwner,client?.Account)&&
        ReferenceEquals(coverDirectory,client?.Directory)&&coverOwner!=null;
    void ShowCoverSave(){
        saveCollectionMode.IsEnabled=false;
        if(!CoverChoiceCurrent()){collectionModeNote.Text="目录已变化，请重新展开核对。";return;}
        if(coverCollection.SelectedItem is not CoverTarget target){
            collectionModeNote.Text=coverTargets.Length==0?"当前账号暂无可用合集。":"没有匹配的合集。";return;
        }
        var prior=savedModes.TryGetValue(target.Id,out var mode)?(int)mode+1:0;
        var next=collectionMode.SelectedIndex;
        saveCollectionMode.IsEnabled=next is >=0 and <=4&&prior!=next;
        saveCollectionMode.Content=next==0&&prior>0?"恢复默认":"保存";
        collectionModeNote.Text=prior==next?(prior>0?"已单独设置。选「跟随排片默认」可取消。":"该合集使用排片默认。"):
            next==0?"恢复后，这个合集将跟随排片默认。":"仅影响该合集下次准备的新稿，含分 P。";
    }
    void SaveCoverSelection(){
        if(!CanApplyOrder||!saveCollectionMode.IsEnabled||!CoverChoiceCurrent()||coverOwner==null||client==null||
           coverCollection.SelectedItem is not CoverTarget selected||collectionMode.SelectedIndex is <0 or >4){
            collectionModeNote.Text="账号、目录或排片状态已变化，请空闲后重新展开核对。";return;
        }
        int next=collectionMode.SelectedIndex;
        try{
            using var db=new Store(RuntimePaths.Database);
            var basis=db.CollectionCoverBasis(this,client);
            if(basis==null)throw new InvalidOperationException();
            PostingCoverMode? before=savedModes.TryGetValue(selected.Id,out var old)?old:null;
            if(!db.TrySetCollectionCover(coverOwner.Uid,basis,selected.Id,next==0?null:(PostingCoverMode)(next-1),before)){
                LoadCoverOptions(selected.Id);collectionModeNote.Text="此合集的偏好已变，已重新读取，请再核对。";return;
            }
            LoadCoverOptions(selected.Id);
            if(coverCollection.SelectedItem is CoverTarget row&&row.Id==selected.Id&&collectionMode.SelectedIndex==next)
                collectionModeNote.Text=next==0?"已恢复默认，下一份新稿生效。":"已保存，下一份新稿生效。";
            else collectionModeNote.Text="已写入，等待重新同步确认。";
        }catch(Exception e)when(e is not OutOfMemoryException){
            collectionModeNote.Text="本次设置未确认，请重新同步后核对。";
        }
    }
}
