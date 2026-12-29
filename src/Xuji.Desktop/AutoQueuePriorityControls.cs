using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class AutoQueuePanel {
    const string PriorityRule="整部优先会等已播集公开入集并核序。选「仅优先可投」可让其他作品接续。保留暂停和已移出项，不打断在途任务。";
    readonly DockPanel priorityBar=new(){Name="UploadPriorityBar",Margin=new(0,0,0,3)};
    readonly WrapPanel priorityActions=new();
    readonly TextBlock priorityNote=new(){Name="UploadPriorityNote",FontSize=13,Margin=new(1,2,0,2),
        TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    static Button PriorityButton(string name,string label)=>new(){
        Name=name,Content=label,MinWidth=0,FontSize=13,Padding=new(7,4,7,4),Margin=new(0,1,4,1)
    };
    readonly Button prioritySeries=PriorityButton("PrioritizeUploadSeries","整部优先"),
        priorityEpisode=PriorityButton("PrioritizeUploadEpisode","这集优先"),
        priorityCancel=PriorityButton("CancelUploadPriority","管理优先…");

    readonly record struct PriorityTarget(long Owner,string Collection,int Episode,string Show,bool Single);
    bool changingUploadPriority;
    (PriorityTarget Target,string Message)? priorityError;

    void BuildPriorityControls(){
        foreach(var button in new[]{prioritySeries,priorityEpisode,priorityCancel}){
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
        priorityCancel.Click+=(_,_)=>OpenPriorityManager();
        priorityBar.Unloaded+=(_,_)=>ClosePriorityManager();
        priorityCancel.IsVisibleChanged+=(_,_)=>{if(!priorityCancel.IsVisible)ClosePriorityManager();};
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
                !row.HasReceipt&&!row.Review&&(row.Stage==PriorityWaitStage?
                    visibleQueueRows.Any(q=>q.Item.Collection==row.Collection&&q.Item.Episode==row.Episode&&!IsCurrentTask(q.Item)):
                    row.Sequence>0||seriesQueue.Waiting(row.Item));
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
        if(prioritySession!=null&&(!ready||!CurrentPrioritySession()))ClosePriorityManager();
        if(!ready||priorityError?.Target!=target)priorityError=null;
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
        Action(prioritySeries,true,selected&&!series,"整部优先 "+name,
            !selected?"先选中一部作品。":series?"整部已优先，可在「管理优先」中调整。":name+" 整部优先。"+PriorityRule);
        Action(priorityEpisode,true,target.Single&&!episode,"这集优先 "+one,
            episode?"这集已优先，可在「管理优先」中置顶或取消。":!target.Single?"请选择未移出、未领取的可排片单集。":one+" 优先。"+PriorityRule);
        Action(priorityCancel,active.Length>0,true,"管理优先","查看本账号全部优先项，可移到首位、单独取消或清空。");
        string wait=WholePriorityWait;
        priorityNote.Text=priorityError?.Message??(changingUploadPriority?block:active.Length>0?wait!=""?wait:"优先  "+active:
            !selected?"选一行设优先，投完后恢复原排片。":"暂停仍有效，在途不变，投完恢复原顺序。");
        priorityNote.Foreground=priorityError!=null?CreatorVisual.Danger:wait!=""?CreatorVisual.Ink:
            active.Length>0?CreatorVisual.Success:CreatorVisual.Muted;
        priorityNote.ToolTip=priorityNote.Text+"\n"+PriorityRule;
    }

    async Task ChangePriority(Button action){
        if(changingUploadPriority||action.Visibility!=Visibility.Visible||!action.IsEnabled)return;
        var target=SelectedPriorityTarget();
        bool single=action==priorityEpisode;
        int episode=single?target.Episode:0;
        if(QueueEditBlock().Length!=0||RankingFailed||target.Collection.Length==0||
            single&&!target.Single||IsPriorityUpload(target.Collection,episode)){
            RefreshPriorityControls();return;
        }
        await SavePriorityChange(target.Collection,episode,false,priorityBar.IsKeyboardFocusWithin);
    }

    async Task SavePriorityChange(string collection,int episode,bool clear,bool focused,bool? readyOnly=null){
        var target=SelectedPriorityTarget();
        changingUploadPriority=true;
        ClosePriorityManager();
        priorityError=null;
        RefreshPriorityControls();
        try{
            var result=await SaveUploadOrder(collection,episode,clear,readyOnly);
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
