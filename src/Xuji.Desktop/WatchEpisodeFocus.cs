using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    internal void ShowWatchProgress(LiveEpisodesPanel.FocusTarget target){
        LiveEpisodes.FocusShow(target);
        ShowCurrentEpisodes();
    }
}

public sealed partial class LiveEpisodesPanel {
    // Local IDs are case-sensitive. A title, a site ID, the posting collection
    // and a season ordinal are not interchangeable, even for the same series.
    internal sealed record FocusTarget(string Key,int Subject,int Season,string Title){
        internal bool Matches(LiveEpisodeShow show)=>Key==show.Key&&Subject==show.Subject&&Season==show.Season;
    }
    FocusTarget? focus;
    bool viewingSources;
    readonly Button allShows=new(){Name="LiveAllShows",Content="全部作品",Visibility=Visibility.Collapsed,
        ToolTip="返回全部追踪作品，保留当前作品的选中位置。"};
    readonly Button sourceDetails=new(){Name="LiveSourceDetails",Content="查看选源",
        Margin=new Thickness(8,5,0,0),Padding=new Thickness(12,5,12,5),IsEnabled=false};

    internal void FocusShow(FocusTarget target){
        selected=target.Key;selectedEpisode=null;
        search.Clear();
        scope.SelectedIndex=filter.SelectedIndex=0;
        SetFocus(target);
        SelectShows();
    }
    void SetFocus(FocusTarget? value){
        focus=value;
        allShows.Visibility=value==null?Visibility.Collapsed:Visibility.Visible;
        scope.Visibility=previous.Visibility=next.Visibility=rollup.Visibility=value==null?Visibility.Visible:Visibility.Collapsed;
    }
    static bool HasRouteContext(LiveEpisodeShow show,LiveEpisodeLine row)=>show.Subject>0&&show.Key.Length>0&&
        show.Season is >0 and <=9999&&row.Episode is >0 and <=99999&&(row.Aired||row.SourceSeen);
    void UpdateSourceDetails(){
        sourceDetails.IsEnabled=grid.SelectedItem is LiveEpisodeLine row&&shows.SelectedItem is Series series&&
            HasRouteContext(series.Show,row);
        sourceDetails.ToolTip=sourceDetails.IsEnabled?"双击这一集也能查看候选来源和选择原因，不启动下载。":
            "请选中已关联本季、且已到排期或已有来源记录的一集。";
    }
    // Revalidate the binding immediately before opening a source editor. The
    // list can remain open while another window changes the binding or season.
    internal static bool SameRouteOwner(Store db,LiveEpisodeShow show,LiveEpisodeLine row){
        if(!HasRouteContext(show,row)||!show.Rows.Any(x=>ReferenceEquals(x,row)))return false;
        bool matches=false;
        db.ReadHome(()=>{
            if(db.BangumiFor(show.Key)!=show.Subject||db.IsShowRemoved(show.Key))return;
            var local=db.Shows().SingleOrDefault(x=>x.Id==show.Key);
            if(local is not {Tracking:true}||Store.IsOfflineSample(local))return;
            var subject=db.BangumiEntries().SingleOrDefault(x=>x.Id==show.Subject);
            matches=subject!=null&&db.LocalOrdinal(local,subject)==show.Season;
        });
        return matches;
    }
    void ViewSourceDetails(){
        if(viewingSources||grid.SelectedItem is not LiveEpisodeLine row||shows.SelectedItem is not Series series||
           !HasRouteContext(series.Show,row))return;
        var show=series.Show;
        viewingSources=true;
        try{
            using(var db=new Store(RuntimePaths.Database)){
                if(!SameRouteOwner(db,show,row)){
                    info.Text="当前追踪、条目或季号已变化，请刷新进度后重新选择。";
                    sourceDetails.IsEnabled=false;
                    return;
                }
            }
            var dialog=new RouteReviewWindow(show.Key,show.Season,row.Episode){Owner=Window.GetWindow(this)};
            dialog.ShowDialog();
            if(IsVisible&&dialog.ProgressChanged)Refresh();
            else if(IsVisible)UpdatePriority();
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            info.Text="未能核对本季来源。请刷新进度，并检查本机资料库是否可用。";
        }finally{viewingSources=false;}
    }
}
