using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    readonly ComboBox pagePicker=new(){Name="CreatorPagePicker",Width=161,Padding=new(7,4,7,4),
        Margin=new(2,1,9,1),VerticalContentAlignment=VerticalAlignment.Center,ToolTip="切换投稿、回执、合集及其他工作页"};
    readonly Button more=Button("更多操作 ▾");
    readonly TextBlock accountIcon=CreatorVisual.Icon("\uE77B");
    readonly TextBlock managerBadge=CreatorVisual.Text("",CreatorVisual.Muted,12);
    readonly Button nativeDirectoryLink=Button("查看我的稿件");
    bool HasCurrentDirectory=>!closed&&displayUid>0&&displayDirectory!=null&&
        client?.Account?.Uid==displayUid&&ReferenceEquals(displayDirectory,client.Directory);
    void UpdateManagerBadge(){
        bool ready=HasCurrentDirectory;
        nativeDirectoryLink.IsEnabled=ready;
        managerBadge.Text=client?.Account is not {} who?"请使用投稿账号登录并同步稿件目录。":
            $"{(string.IsNullOrWhiteSpace(who.Name)?"当前投稿账号":who.Name)} · "+
            (ready?"已核对本次目录，操作权限由平台决定。":"请先点击“同步全部”核对当前账号的稿件目录。");
        managerBadge.ToolTip=client?.Account is {} owner?$"{managerBadge.Text}\n投稿账号 UID {owner.Uid}":null;
    }
    readonly Expander loginOptions=new(){Header="登录设置与账号目录"};
    readonly StackPanel posting=new(),manualSubmit=new(),intro=new();
    readonly StackPanel settings=new();
    readonly TextBlock confirmedCategory=CreatorVisual.Text("");
    readonly WrapPanel directoryLinks=new(){Visibility=Visibility.Collapsed,Margin=new(0,0,0,4)};
    readonly Button archiveLink=Button("稿件"),collectionLink=Button("合集"),reviewLink=Button("需复核"),receiptLink=Button("回执");
    readonly TextBlock directoryTime=CreatorVisual.Text("");
    Border loginCard=null!,queueCard=null!,formCard=null!,receiptCard=null!;
    NativeReceiptView? lastAccepted;
    bool compact,layoutReady,hadLogin;

    Grid BuildPostPage(PostDraft? draft){
        var home=new Grid();
        home.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        home.ColumnDefinitions.Add(new(){Width=new GridLength(1.16,GridUnitType.Star)});
        loginHint.Visibility=Visibility.Collapsed;
        loginHint.HorizontalAlignment=HorizontalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(qr,BitmapScalingMode.NearestNeighbor);
        remember.Margin=new Thickness(0,8,8,6);
        rememberNote.Margin=new Thickness(0,4,0,0);
        var directoryDetails=CreatorVisual.Text("");
        directoryDetails.SetBinding(TextBlock.TextProperty,new Binding(nameof(summary.Text)){Source=summary});
        directoryDetails.SetBinding(VisibilityProperty,new Binding(nameof(directoryLinks.Visibility)){Source=directoryLinks});
        loginOptions.Content=new StackPanel{Children={
            directoryDetails,managerBadge,new WrapPanel{Children={remember,forget,NativeDirectoryButton()}},rememberNote}};
        UpdateManagerBadge();
        loginOptions.Expanded+=(_,_)=>UpdateManagerBadge();
        summary.Margin=new Thickness(0,0,0,10);
        ConfigureDirectoryLinks();
        loginCard=CreatorVisual.Card(new StackPanel{Children={loginHint,qr,directoryTime,directoryLinks,summary,loginOptions}});
        queueCard=CreatorVisual.Card(queue);
        var left=new StackPanel{Children={loginCard,queueCard}};

        var form=new StackPanel();
        intro.Children.Add(CreatorVisual.Heading("\uE768","开始投稿"));
        foreach(var (glyph,title,body) in new[]{
            ("\uE77B","登录 B 站","使用本机保存的账号或扫码登录。"),
            ("\uE8FD","同步稿件与合集","核对本机名单、已投稿集数和待投成片。"),
            ("\uE898","选择投稿方式","选择单集投稿，或确认 Bangumi 名单后启动全流程。")}){
            var glyphBox=new Border{Background=CreatorVisual.AccentSurface,CornerRadius=new CornerRadius(9),
                Width=33,Height=33,VerticalAlignment=VerticalAlignment.Top,Child=CreatorVisual.Icon(glyph),Margin=new Thickness(0,1,10,0)};
            var row=new DockPanel{Margin=new Thickness(0,6,0,8),Children={
                glyphBox,new StackPanel{Children={CreatorVisual.Text(title,CreatorVisual.Ink,14,true),CreatorVisual.Text(body)}}}};
            intro.Children.Add(row);
        }
        form.Children.Add(intro);
        var heading=CreatorVisual.Heading("\uE898","公开投稿");
        heading.Margin=new Thickness(0,0,10,10);
        var batchLink=Button("批量投稿 · 多 P");
        batchLink.Name="OpenBatchPost";
        batchLink.Click+=(_,_)=>tabs.SelectedItem=tabs.Items.OfType<TabItem>().Single(t=>ReferenceEquals(t.Tag,batchPost));
        var holdsLink=Button("停投与恢复");
        holdsLink.Name="OpenPostingHolds";
        holdsLink.Click+=(_,_)=>{tabs.SelectedIndex=5;OpenPostingHolds();};
        posting.Children.Add(new WrapPanel{Children={heading,batchLink,holdsLink}});
        pick.Foreground=CreatorVisual.Ink;pick.FontSize=15;pick.FontWeight=FontWeights.SemiBold;
        pick.Margin=new Thickness(0,0,0,8);
        posting.Children.Add(pick);
        if(draft!=null)posting.Children.Add(Note($"本地预检草稿 · {draft.Title}，以本次线上核对为准。"));
        result.Margin=new Thickness(0);
        receiptCard=CreatorVisual.Card(result,10,CreatorVisual.Surface);
        receiptCard.Margin=new Thickness(0,0,0,8);
        posting.Children.Add(receiptCard);
        var fields=new Grid();
        fields.ColumnDefinitions.Add(new(){Width=new GridLength(1.7,GridUnitType.Star)});
        fields.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        tid.MinWidth=0;tid.MaxWidth=double.PositiveInfinity;
        tid.HorizontalAlignment=HorizontalAlignment.Stretch;
        tid.Margin=rights.Margin=new Thickness(0,4,0,0);
        var kind=new StackPanel{Children={CreatorVisual.Text("版权类型"),rights}};
        Grid.SetColumn(kind,1);
        fields.Children.Add(new StackPanel{Margin=new Thickness(0,0,10,0),Children={CreatorVisual.Text("投稿分区"),tid}});
        fields.Children.Add(kind);
        settings.Children.Add(fields);settings.Children.Add(categoryHint);
        origin.Margin=new Thickness(0,5,0,6);origin.ToolTip="填写转载作品的原始 HTTPS 链接";
        settings.Children.Add(origin);
        posting.Children.Add(settings);
        confirmedCategory.Margin=new Thickness(0,4,0,7);
        posting.Children.Add(confirmedCategory);posting.Children.Add(covers);
        follow.SetResourceReference(ContentControl.ContentTemplateProperty,"Creator.Wrapped");
        follow.Margin=new Thickness(0,7,0,8);
        posting.Children.Add(follow);
        submit.FontWeight=FontWeights.SemiBold;
        submit.SetResourceReference(ContentControl.ContentTemplateProperty,"Creator.Wrapped");
        submit.Margin=new Thickness(0,4,0,0);
        manualSubmit.Children.Add(readiness);manualSubmit.Children.Add(submit);
        posting.Children.Add(manualSubmit);
        AddAutomation(posting);
        automate.SetResourceReference(ContentControl.ContentTemplateProperty,"Creator.Wrapped");
        freshOnly.SetResourceReference(ContentControl.ContentTemplateProperty,"Creator.Wrapped");
        singleOptions.Margin=new Thickness(0,10,0,0);
        form.Children.Add(posting);
        form.Children.Add(new Expander{Header="成片指纹与本地检查",Content=media,Margin=new Thickness(0,10,0,0)});
        formCard=CreatorVisual.Card(Scroll(form));
        formCard.VerticalAlignment=VerticalAlignment.Top;
        home.Children.Add(Scroll(left));Grid.SetColumn(formCard,1);home.Children.Add(formCard);
        return home;
    }

    void BrowseDirectory(bool groups,string state){
        if(!HasCurrentDirectory){UpdateManagerBadge();return;}
        tabs.SelectedIndex=1;PopulateSelectedView();
        library.Browse(groups,state);
    }
    void ConfigureDirectoryLinks(){
        foreach(var link in new[]{archiveLink,collectionLink,reviewLink,receiptLink}){
            link.Padding=new(8,4,8,4);link.Margin=new(0,2,5,3);link.FontSize=13;
            directoryLinks.Children.Add(link);
        }
        archiveLink.Name="BrowseAccountVideos";collectionLink.Name="BrowseAccountSeasons";
        reviewLink.Name="BrowseAccountReview";receiptLink.Name="BrowseAccountReceipts";
        archiveLink.ToolTip="查看账号已同步的全部稿件";
        collectionLink.ToolTip="查看合集与成员，按合集名、编号或成员查找";
        reviewLink.ToolTip="只看锁定、退回和公开限流稿件";
        archiveLink.Click+=(_,_)=>BrowseDirectory(false,"全部状态");
        collectionLink.Click+=(_,_)=>BrowseDirectory(true,"全部状态");
        reviewLink.Click+=(_,_)=>BrowseDirectory(false,"需复核");
        receiptLink.Click+=(_,_)=>ShowReceipts(0);
        directoryTime.Margin=new(0,0,0,4);
        directoryTime.SetBinding(ToolTipProperty,new Binding(nameof(summary.ToolTip)){Source=summary});
        CreatorVisual.HideEmpty(directoryTime,TextBlock.TextProperty);
    }
    void ShowDirectoryLinks(CreatorDirectory? data){
        UpdateManagerBadge();
        directoryLinks.Visibility=data==null?Visibility.Collapsed:Visibility.Visible;
        summary.Visibility=data==null&&client?.Account!=null?Visibility.Visible:Visibility.Collapsed;
        journalLocate.IsEnabled=false;
        directoryTime.Text="";
        if(data==null)return;
        directoryTime.Text=$"账号目录  ·  {data.Captured.ToLocalTime():HH:mm} 同步  ·  已核对 {data.Pages} 页";
        archiveLink.Content=$"稿件 {data.Videos.Length}";
        collectionLink.Content=$"合集 {data.Seasons.Length}";collectionLink.IsEnabled=data.Seasons.Length>0;
        int count=data.Videos.Count(v=>NativeArchivePanel.NeedsReview(v.State,v.Reason));
        reviewLink.Content=$"需复核 {count}";
        reviewLink.Foreground=count>0?CreatorVisual.Danger:CreatorVisual.Muted;
        reviewLink.Background=count>0?CreatorVisual.DangerSurface:CreatorVisual.Surface;
        UpdateReceiptLink();
    }
    void UpdateReceiptLink(){
        bool current=journalUid>0&&journalUid==displayUid;
        receiptLink.Content=current?$"回执 {receiptRows.Length}":"回执";
        receiptLink.ToolTip=current?$"本机投稿 {localReceiptCount} 条，试投记录 {receiptRows.Length-localReceiptCount} 条":"查看当前账号的本机回执";
    }
    void UpdateFlowStrip(){
        flowStrip.Visibility=flowOwner!=null&&(!compact||tabs.SelectedIndex==0||slot!=null||waitingForFlow||autoState=="held")?
            Visibility.Visible:Visibility.Collapsed;
    }

    void UpdateHeader(){
        bool logged=client?.Account!=null;
        var show=logged?Visibility.Visible:Visibility.Collapsed;
        intro.Visibility=logged?Visibility.Collapsed:Visibility.Visible;
        posting.Visibility=queueCard.Visibility=show;
        summary.Visibility=logged&&displayDirectory==null?Visibility.Visible:Visibility.Collapsed;
        UpdateFlowStrip();
        if(!logged||hadLogin!=logged)loginOptions.IsExpanded=!logged;
        if(loginOptions.IsExpanded)UpdateManagerBadge();
        hadLogin=logged;
        if(!logged)CreatorVisual.SetAction(sign,sign.IsEnabled);
        accountIcon.Foreground=logged?CreatorVisual.Success:CreatorVisual.Muted;
        accountIcon.Text=logged?"\uE73E":"\uE77B";
        manualSubmit.Visibility=queue.Current!=null&&!ContinuousRunning?Visibility.Visible:Visibility.Collapsed;
        bool fixedSettings=slot is {Continuous:true,SelectedCategory:not null};
        settings.Visibility=follow.Visibility=fixedSettings?Visibility.Collapsed:Visibility.Visible;
        categoryHint.Visibility=tid.IsEnabled?Visibility.Visible:Visibility.Collapsed;
        confirmedCategory.Visibility=fixedSettings?Visibility.Visible:Visibility.Collapsed;
        if(fixedSettings)confirmedCategory.Text=$"{slot!.SelectedCategory!.Label}  ·  自制  ·  公开后自动入集并核序";
        pick.Visibility=queue.Current==null&&lastAccepted!=null?Visibility.Collapsed:Visibility.Visible;
        receiptCard.Visibility=result.Text is "" or "未提交"?Visibility.Collapsed:Visibility.Visible;
        bool confirmed=lastAccepted!=null&&result.Text.StartsWith("平台已受理",StringComparison.Ordinal);
        bool issue=confirmed&&(lastAccepted!.Online is "退回" or "锁定" or "仅自见" or "身份待核"||
            lastAccepted.Online.Contains("限流",StringComparison.Ordinal));
        receiptCard.Background=issue?CreatorVisual.DangerSurface:confirmed?CreatorVisual.SuccessSurface:CreatorVisual.Surface;
        result.Foreground=issue?CreatorVisual.Danger:confirmed?CreatorVisual.Success:CreatorVisual.Ink;
        sign.Visibility=logged?Visibility.Collapsed:Visibility.Visible;
        sync.Visibility=logged?Visibility.Visible:Visibility.Collapsed;
        leave.Visibility=!compact&&logged?Visibility.Visible:Visibility.Collapsed;
        cancel.Visibility=cancel.IsEnabled&&!ContinuousRunning&&!waitingForFlow?Visibility.Visible:Visibility.Collapsed;
        bar.Visibility=running==null?Visibility.Collapsed:Visibility.Visible;
    }
    void ConfigureLayout(DockPanel root,WrapPanel header,Button open,StackPanel bottom,Grid home){
        // Keep a single live TabControl. The narrow selector only changes its current page.
        pagePicker.ItemsSource=tabs.Items.OfType<TabItem>().Select(t=>t.Header.ToString()).ToArray();
        pagePicker.SetBinding(Selector.SelectedIndexProperty,new Binding(nameof(tabs.SelectedIndex)){Source=tabs,Mode=BindingMode.TwoWay});
        account.TextWrapping=TextWrapping.NoWrap;
        account.TextTrimming=TextTrimming.CharacterEllipsis;
        var commands=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=more};
        foreach(var button in new[]{newSeason,restoreMissing,reviewBindings,open,leave}){
            var item=new MenuItem{Header=button.Content};
            item.SetBinding(IsEnabledProperty,new Binding(nameof(IsEnabled)){Source=button});
            item.Click+=(_,_)=>{
                if(!closed&&button.IsEnabled)
                    button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,button));
            };
            commands.Items.Add(item);
        }
        more.ContextMenu=commands;
        more.Click+=(_,_)=>commands.IsOpen=true;
        foreach(var note in new[]{account,flowHint,status}){
            note.SetBinding(ToolTipProperty,new Binding(nameof(TextBlock.Text)){Source=note});
            note.TextTrimming=TextTrimming.CharacterEllipsis;
        }
        void UpdateLayoutMode(){
            if(ActualWidth<=0)return;
            // An items host belongs to this control, not to nested receipt/repair tabs.
            tabs.ApplyTemplate();
            Panel? strip=null;
            for(int i=0;i<tabs.Items.Count;i++){
                if(tabs.Items[i] is TabItem page&&System.Windows.Media.VisualTreeHelper.GetParent(page) is Panel panel&&panel.IsItemsHost){
                    strip=panel;
                    break;
                }
            }
            // Keep both posting actions visible at minimum width. Use the
            // extra room on a wide workspace for episode names and ordering.
            var right=new GridLength(ActualWidth>=960 ? 0.90 : 1.16,GridUnitType.Star);
            if(home.ColumnDefinitions[1].Width!=right)home.ColumnDefinitions[1].Width=right;
            bool small=ActualWidth<1090||ActualHeight<530;
            if(layoutReady&&compact==small&&strip!=null&&strip.Visibility==(small?Visibility.Collapsed:Visibility.Visible))return;
            compact=small;layoutReady=strip!=null;
            bool usePicker=compact&&strip!=null;
            if(strip!=null)strip.Visibility=usePicker?Visibility.Collapsed:Visibility.Visible;
            pagePicker.Visibility=usePicker?Visibility.Visible:Visibility.Collapsed;
            more.Visibility=compact?Visibility.Visible:Visibility.Collapsed;
            foreach(var button in new[]{newSeason,restoreMissing,reviewBindings,open})
                button.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            foreach(var button in header.Children.OfType<Button>().Append(flow)){
                button.Padding=compact?new(8,4,8,4):new(12,6,12,6);
                button.Margin=compact?new(0,1,5,1):new(0,2,8,2);
            }
            account.MaxWidth=compact?115:173;
            root.Margin=compact?new(2):new(5);
            header.Margin=compact?new(1,0,1,4):new(2,0,0,8);
            bottom.Margin=compact?new(0,3,0,0):new(0,8,0,0);
            home.Margin=new(0);
            tabs.Padding=compact?new(0):new(0,9,0,0);
            loginCard.Padding=queueCard.Padding=formCard.Padding=compact?new(10):new(16);
            formCard.Margin=compact?new(7,0,0,0):new(14,0,0,0);
            loginCard.Margin=compact?new(0,0,0,7):new(0,0,0,14);
            flowStrip.Margin=compact?new(0,0,0,5):new(0,0,0,7);
            flowStrip.Padding=compact?new(5,2,5,2):new(10,7,10,7);
            flowHint.Margin=compact?new(5,1,1,1):new(6);
            status.Margin=compact?new(3,1,3,1):new(6);
            status.MaxHeight=flowHint.MaxHeight=compact?42:double.PositiveInfinity;
            UpdateHeader();
        }
        Loaded+=(_,_)=>{layoutReady=false;UpdateLayoutMode();};
        SizeChanged+=(_,_)=>UpdateLayoutMode();
    }
}
