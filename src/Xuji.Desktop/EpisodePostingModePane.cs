using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed partial class SeriesSplitWindow {
    readonly RadioButton seriesScope=new(){Name="SeriesScope",Content="整部设置",IsChecked=true,VerticalAlignment=VerticalAlignment.Center};
    readonly RadioButton singleScope=new(){Name="EpisodeScope",Content="指定单集",Margin=new(17,0,12,0),
        VerticalAlignment=VerticalAlignment.Center};
    readonly WrapPanel singleInputs=new(){VerticalAlignment=VerticalAlignment.Center};
    readonly TextBox number=new(){Name="PostingEpisode",MinWidth=58,MaxLength=5,TextAlignment=TextAlignment.Center,
        ToolTip="输入本季集号，或从右侧选择已指定的集数。"};
    readonly ComboBox assigned=new(){Name="PostingEpisodeList",MinWidth=132,Margin=new(10,0,0,0),
        ToolTip="查看本部作品已单独指定分 P 的集数。"};
    readonly TextBlock total=Note("PostingEpisodeTotal");
    (string Show,long Collection,int Episode)? pendingSelection;
    int? episodeLimit;
    int singleSeason;
    SeriesSplitRow? loadedSingle;
    sealed record SavedEpisode(int Episode){
        public override string ToString()=>Episode==0?"查看已指定集数":$"第 {Episode} 话 · 已指定";
    }
    UIElement ScopeControls(){
        AutomationProperties.SetName(number,"指定分 P 的集号");
        AutomationProperties.SetName(assigned,"本部已指定分 P 的集数");
        singleInputs.Children.Add(NoteWithText("第"));
        singleInputs.Children.Add(number);
        singleInputs.Children.Add(total);
        singleInputs.Children.Add(assigned);
        seriesScope.Checked+=(_,_)=>Select();
        singleScope.Checked+=(_,_)=>Select();
        number.TextChanged+=(_,_)=>{
            if(loading||busy)return;
            loading=true;
            try{
                result.Text="";
                LoadSingle(list.SelectedItem as SeriesSplitRow);
            }finally{loading=false;}
            Preview();
        };
        assigned.SelectionChanged+=(_,_)=>{
            if(!loading&&!busy&&assigned.SelectedItem is SavedEpisode {Episode:>0} chosen)
                number.Text=chosen.Episode.ToString(CultureInfo.InvariantCulture);
        };
        return new WrapPanel{Margin=new(3,1,3,3),Children={seriesScope,singleScope,singleInputs}};
        static TextBlock NoteWithText(string text)=>new(){Text=text,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,4,0)};
    }
    void LoadEpisodes(SeriesSplitRow row){
        if(singleScope.IsChecked!=true)return;
        if(ReferenceEquals(loadedSingle,row))return;
        int selected=pendingSelection is {} pending&&pending.Show==row.Show&&pending.Collection==row.Collection?
            pending.Episode:row.Singles.FirstOrDefault()?.Episode??0;
        episodeLimit=null;
        singleSeason=0;
        if(row is {Bound:true,Collection:>0}){
            using var db=new Store(RuntimePaths.Database);
            if(db.Shows().SingleOrDefault(s=>s.Id==row.Show) is {} owner&&
               db.BangumiEntries().SingleOrDefault(e=>e.Id==row.Subject) is {} entry)
                singleSeason=db.LocalOrdinal(owner,entry);
            if(singleSeason>0)episodeLimit=db.EffectiveEpisodeTotal(row.Show,row.Subject,singleSeason);
        }
        loadedSingle=row;
        total.Text=episodeLimit is int n?$"话 / 共 {n} 话":"话";
        number.Text=selected==0?"":selected.ToString(CultureInfo.InvariantCulture);
        assigned.ItemsSource=new[]{new SavedEpisode(0)}.Concat(row.Singles.Select(x=>new SavedEpisode(x.Episode))).ToArray();
    }
    bool ReadSingle(SeriesSplitRow row,out int episode,out EpisodePostingChoice? choice){
        choice=null;
        if(!int.TryParse(number.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out episode)||episode is <=0 or >99999)
            return false;
        int n=episode;
        choice=row.Singles.SingleOrDefault(x=>x.Episode==n);
        return true;
    }
    void LoadSingle(SeriesSplitRow? row){
        EpisodePostingChoice? choice=null;
        if(row!=null){
            ReadSingle(row,out _,out choice);
            assigned.SelectedIndex=choice==null?0:Array.IndexOf(row.Singles,choice)+1;
        }else{
            loadedSingle=null;singleSeason=0;number.Text="";total.Text="话";assigned.ItemsSource=null;
        }
        editor.LoadRecipe(choice?.Recipe??row?.Setting?.Recipe??EpisodeSplit.DefaultSeries);
    }
    void PreviewSingle(SeriesSplitRow? row){
        rules.Text="只指定本集，优先于整部方案。"+EpisodeSplitEditor.ReturnRule+"已提交、待核、停投和受限稿件保持原状。";
        number.IsEnabled=!busy&&singleSeason>0&&row is {Bound:true,Collection:>0};
        assigned.IsEnabled=!busy&&row is {Singles.Length:>0};
        save.Content="这一集分 P";
        remove.Content="解除单集指定";
        editor.IsEnabled=save.IsEnabled=remove.IsEnabled=false;
        if(row==null){detail.Text="请先选择要设置的节目。";return;}
        var prefix=$"《{row.Name}》 · "+(row.Setting!=null?"整部分 P":"整部普通投稿")+"。";
        if(!row.Bound||row.Collection<=0||singleSeason<=0||row.Singles.Any(x=>x.Season!=singleSeason)){
            detail.Text=$"《{row.Name}》 · 请先核对当前账号的合集绑定和季号。";return;
        }
        if(!row.Upload||row.Held){
            detail.Text=$"《{row.Name}》 · 投稿已关闭或停投，指定单集不能恢复整部。";return;
        }
        if(!ReadSingle(row,out int ep,out var choice)){
            detail.Text=prefix+"请输入集号，或选择已指定的集数。";return;
        }
        remove.IsEnabled=!busy&&choice!=null;
        if(episodeLimit is int limit&&ep>limit){
            detail.Text=prefix+$"第 {ep} 话超过当前核对的总集数，请先更新追番进度。";return;
        }
        editor.IsEnabled=!busy;
        bool valid=editor.TryRead(out var recipe,out var error);
        save.IsEnabled=!busy&&valid&&choice?.Recipe!=recipe;
        string mode=choice==null?"尚未单独指定":row.Setting==null?
            "已单独指定分 P，解除后按普通规则处理":"已单独指定分 P，解除后仍按整部方案分 P";
        if(choice!=null)save.Content="保存单集方案";
        detail.Text=prefix+$"第 {ep} 话 · {mode}。"+(valid?EpisodeSplitEditor.Describe(recipe!,true):error);
    }
}

public sealed partial class CreatorWorkspace {
    internal async Task<string?> ChangeSingleRecipe(SeriesUiContext context,SeriesSplitRow row,int season,int episode,
        EpisodePostingChoice? expected,EpisodeSplit? recipe,Func<string,bool> confirm){
        if(row is not {Upload:true,Bound:true,Held:false,Collection:>0}||season<=0||episode is <=0 or >99999)
            throw new InvalidOperationException("本集未核实当前绑定和投稿权限。");
        void Current(Store db){
            if(db.SeriesSplitSettings(context.Uid).SingleOrDefault(x=>x.Collection==row.Collection)!=row.Setting||
               db.EpisodePostingMode(context.Uid,row.Show,row.Subject,season,row.Collection,episode)!=expected)
                throw new InvalidOperationException("整部或单集方案已变化，请重新打开名单。");
        }
        bool Claimed()=>slot?.IsClaiming(row.Collection,episode)==true;
        if(Claimed())throw new InvalidOperationException("本集已领取，不会更改在途任务。");
        using var db=new Store(RuntimePaths.Database);
        Current(db);
        string message=$"《{row.Name}》第 {episode} 话 · "+
            (recipe!=null?"指定单集分 P。"+EpisodeSplitEditor.Describe(recipe,true):
                row.Setting!=null?"解除单集指定后，仍按整部方案分 P。":"解除单集指定后，恢复普通投稿规则。")+
            "\n其他集及整部设置均不改变。";
        bool Confirm(string prompt){
            if(!confirm(prompt))return false;
            if(Claimed())throw new InvalidOperationException("本集已领取，未修改设置。");
            Current(db);
            return true;
        }
        if(!PrepareSeriesChange(db,context,message,Confirm,false))return null;
        return await ApplySeriesChange(context,(work,_,check)=>{
            void Revalidate(){check();Current(work);}
            return Task.FromResult(work.SetEpisodePostingMode(context.Uid,row.Show,row.Subject,season,row.Collection,
                episode,context.Directory,expected,recipe,Revalidate));
        });
    }
}
