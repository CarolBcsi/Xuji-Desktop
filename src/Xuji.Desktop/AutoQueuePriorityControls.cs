using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    const string PriorityRule="保留暂停和已移出项，不打断在途任务。优先项投完后恢复原排片。";
    readonly DockPanel priorityBar=new(){Name="UploadPriorityBar",Margin=new(0,0,0,3)};
    readonly WrapPanel priorityActions=new();
    readonly TextBlock priorityNote=new(){Name="UploadPriorityNote",FontSize=13,Margin=new(1,2,0,2),
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    static Button PriorityButton(string name,string label)=>new(){
        Name=name,Content=label,MinWidth=0,FontSize=13,Padding=new(7,4,7,4),Margin=new(0,1,4,1)
    };
    readonly Button prioritySeries=PriorityButton("PrioritizeUploadSeries","整部优先"),
        priorityEpisode=PriorityButton("PrioritizeUploadEpisode","这集优先"),
        priorityCancel=PriorityButton("CancelUploadPriority","取消优先…"),
        priorityRemoveSeries=PriorityButton("RemoveUploadSeriesPriority","取消整部"),
        priorityRemoveEpisode=PriorityButton("RemoveUploadEpisodePriority","取消这集"),
        priorityClear=PriorityButton("ClearUploadPriority","清空优先"),
        priorityBack=PriorityButton("BackFromUploadPriority","返回");

    readonly record struct PriorityTarget(long Owner,string Collection,int Episode,string Show,bool Single);
    (PriorityTarget Target,UploadPriorityOrder Order)? removingPriority;
    bool changingUploadPriority;
    (PriorityTarget Target,string Message)? priorityError;

    void BuildPriorityControls(){
        foreach(var button in new[]{prioritySeries,priorityEpisode,priorityCancel,priorityRemoveSeries,
            priorityRemoveEpisode,priorityClear,priorityBack}){
            ToolTipService.SetShowOnDisabled(button,true);
            priorityActions.Children.Add(button);
        }
        DockPanel.SetDock(priorityActions,Dock.Top);
        priorityBar.Children.Add(priorityActions);
        priorityBar.Children.Add(priorityNote);
        priorityBar.SizeChanged+=(_,e)=>DockPanel.SetDock(priorityActions,e.NewSize.Width>=540?Dock.Left:Dock.Top);
        AutomationProperties.SetLiveSetting(priorityNote,AutomationLiveSetting.Polite);
        prioritySeries.Click+=async(_,_)=>await ChangePriority(prioritySeries);
        priorityEpisode.Click+=async(_,_)=>await ChangePriority(priorityEpisode);
        priorityRemoveSeries.Click+=async(_,_)=>await ChangePriority(priorityRemoveSeries);
        priorityRemoveEpisode.Click+=async(_,_)=>await ChangePriority(priorityRemoveEpisode);
        priorityClear.Click+=async(_,_)=>await ChangePriority(priorityClear);
        priorityCancel.Click+=(_,_)=>{
            if(!priorityCancel.IsEnabled||changingUploadPriority)return;
            removingPriority=(SelectedPriorityTarget(),uploadOrder);
            priorityError=null;
            RefreshPriorityControls();
            priorityBack.Focus();
        };
        void Back(){
            removingPriority=null;
            RefreshPriorityControls();
            priorityCancel.Focus();
        }
        priorityBack.Click+=(_,_)=>Back();
        priorityBar.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape&&removingPriority!=null){Back();e.Handled=true;}
        };
        RefreshPriorityControls();
    }

    PriorityTarget SelectedPriorityTarget(){
        // The series remains selectable on a review-only plan row. Never use
        // the hidden table's previous selection or infer identity from a title.
        PriorityTarget Target(CreatorQueueItem item,string id,int episode,string show,bool queued){
            if(!ArchiveCapture.Id(id)||id!=item.Collection||episode!=item.Episode)return new(uid,"",0,"",false);
            return new(uid,id,episode,show,queued&&episode is >0 and <=100000&&!IsCurrentTask(item));
        }
        if(planPane.Visibility==Visibility.Visible&&planRows.SelectedItem is PlanRow row){
            bool queued=!row.Active&&!row.ReceiptOnly&&!row.ScheduleOnly&&row.RemovedSequence==null&&
                !row.HasReceipt&&!row.Review&&(row.Sequence>0||seriesQueue.Waiting(row.Item));
            return Target(row.Item,row.Collection,row.Episode,row.Show,queued);
        }
        if(orderPane.Visibility==Visibility.Visible&&uploadRows.SelectedItem is QueueRow selected)
            return Target(selected.Item,selected.BangumiCollection,selected.Episode,selected.Show,true);
        return new(uid,"",0,"",false);
    }

    void RefreshPriorityControls(){
        var target=SelectedPriorityTarget();
        string active=uid>0&&!closed?PrioritySummary:"";
        bool visible=parkedPane.Visibility!=Visibility.Visible&&!closed;
        priorityBar.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
        string block=changingUploadPriority?"正在保存优先顺序…":RankingFailed?"请先重新核对排片。":QueueEditBlock();
        bool ready=visible&&block.Length==0;
        bool selected=target.Collection.Length>0;
        bool series=selected&&IsPriorityUpload(target.Collection,0);
        bool episode=selected&&target.Episode>0&&IsPriorityUpload(target.Collection,target.Episode);
        if(!ready||active.Length==0||removingPriority!=(target,uploadOrder))removingPriority=null;
        if(!ready||priorityError?.Target!=target)priorityError=null;
        bool cancelling=removingPriority!=null;
        string name=selected?$"《{target.Show}》":"";
        string one=target.Episode>0?$"{name}第 {target.Episode} 集":name;
        void Action(Button button,bool show,bool enabled,string label,string help){
            button.Visibility=show?Visibility.Visible:Visibility.Collapsed;
            button.IsEnabled=show&&enabled&&ready;
            AutomationProperties.SetName(button,label);
            string detail=block.Length==0?help:block;
            AutomationProperties.SetHelpText(button,detail);
            button.ToolTip=detail;
        }
        Action(prioritySeries,!cancelling,selected&&!series,"整部优先 "+name,
            !selected?"先选中一部作品。":series?"整部已优先，可在「取消优先」中移除。":name+" 整部可投集优先。"+PriorityRule);
        Action(priorityEpisode,!cancelling,target.Single&&!episode,"这集优先 "+one,
            episode?"这集已优先，可在「取消优先」中移除。":!target.Single?"请选择未移出、未领取的可排片单集。":one+" 优先。"+PriorityRule);
        Action(priorityCancel,!cancelling,active.Length>0,"取消优先",active.Length>0?"可取消所选项或清空本账号的全部优先。":"当前没有优先项。");
        Action(priorityRemoveSeries,cancelling&&series,true,"取消整部优先 "+name,"仅取消"+name+"的整部优先。");
        Action(priorityRemoveEpisode,cancelling&&episode,true,"取消这集优先 "+one,"仅取消"+one+"的单集优先。");
        Action(priorityClear,cancelling,true,"清空当前账号的全部优先","清空当前账号的全部优先，保留原手动顺序。");
        Action(priorityBack,cancelling,true,"返回优先设置","返回，不改动优先项。");
        priorityNote.Text=priorityError?.Message??(cancelling?"清空会取消本账号全部优先，保留原顺序。":
            changingUploadPriority?block:active.Length>0?"优先  "+active:
            !selected?"选一行设优先，投完后恢复原排片。":"暂停仍有效，在途不变，投完恢复原顺序。");
        priorityNote.Foreground=priorityError!=null?CreatorVisual.Danger:active.Length>0?CreatorVisual.Success:CreatorVisual.Muted;
        priorityNote.ToolTip=priorityNote.Text+"\n"+PriorityRule;
    }

    async Task ChangePriority(Button action){
        if(changingUploadPriority||action.Visibility!=Visibility.Visible||!action.IsEnabled)return;
        var target=SelectedPriorityTarget();
        bool all=action==priorityClear;
        bool clear=all||action==priorityRemoveEpisode||action==priorityRemoveSeries;
        bool single=action==priorityEpisode||action==priorityRemoveEpisode;
        int episode=single?target.Episode:0;
        if(QueueEditBlock().Length!=0||RankingFailed||(!all&&target.Collection.Length==0)||
            (clear?removingPriority!=(target,uploadOrder):single&&!target.Single)||
            (!all&&IsPriorityUpload(target.Collection,episode)!=clear)){
            RefreshPriorityControls();return;
        }
        bool focused=priorityBar.IsKeyboardFocusWithin;
        changingUploadPriority=true;
        priorityError=null;
        RefreshPriorityControls();
        try{
            var result=await PrioritizeUploadAsync(all?"":target.Collection,episode,clear);
            if(!result.Ok&&target.Owner==uid)priorityError=(SelectedPriorityTarget(),result.Message);
        }catch(Exception error)when(error is not OutOfMemoryException){
            if(target.Owner==uid)priorityError=(SelectedPriorityTarget(),"未能确认优先设置，请重新读取当前账号的排片。");
        }finally{
            changingUploadPriority=false;
            RefreshPriorityControls();
            if(focused&&!closed&&target.Owner==uid){
                if(priorityCancel.IsEnabled)priorityCancel.Focus();
                else if(planPane.Visibility==Visibility.Visible)planRows.Focus();
                else uploadRows.Focus();
            }
        }
    }
}
