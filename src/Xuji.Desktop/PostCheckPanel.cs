using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public sealed class PostCheckPanel : UserControl {
    sealed record Item(long Id,string Name,string Show,int Season,int Episode,string Collection,string SiteId,string SuggestedTitle="");
    public event Action<PostDraft,string>? CompareRequested;
    public event Action? IdentityCleared;
    long? generation;
    string? captureStamp;
    DateTimeOffset? expires;
    CancellationTokenSource? dialog;
    readonly Button leave=new(){Name="PostLeave",Content="退出当前身份",ToolTip="清空当前表单及查重证据，不删除已保存的本机草稿"};
    readonly Image still=new(){Name="PostStill",Width=128,Height=72,Visibility=Visibility.Collapsed,
        ToolTip="正片单帧 · 本机候选封面",Margin=new Thickness(0,0,8,0)};
    readonly Button extract=new(){Name="PostExtract",Content="从正片取封面",ToolTip="仅限已核准、已接收并完成渲染的本机正片"};
    readonly Button save=new(){Name="PostSave",Content="保存本机草稿",ToolTip="覆盖本成片当前 UID 的草稿，不保存发布授权"};
    readonly Button load=new(){Name="PostLoad",Content="恢复草稿",ToolTip="用已保存内容替换表单，需重新确认权限"};
    readonly Button remove=new(){Name="PostRemove",Content="删除草稿"};
    readonly Button compare=new(){Name="PostCompare",Content="去档案查重",ToolTip="带入目标身份，用完整的本机清单核对"};
    readonly TextBlock draftStatus=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,6),Foreground=Accent};
    bool saving;
    static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(8,127,115));
    readonly ComboBox renders=new(){Name="PostRender",DisplayMemberPath="Name",MaxDropDownHeight=280};
    readonly Button refresh=new(){Name="PostRefresh",Content="刷新成片"};
    readonly TextBlock show=new(){Name="PostShow",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBox season=Number("PostSeason",5),episode=Number("PostEpisode",5),category=Number("PostCategory",12),
        collection=Number("PostCollection",20),account=Number("PostAccount",20);
    readonly TextBox title=new(){Name="PostTitle",MaxLength=500},tags=new(){Name="PostTags",MaxLength=500},
        description=new(){Name="PostDescription",ToolTip=$"单集简介可留空，最多 {BangumiSynopsis.EpisodeLimit} 字。不用合集简介代填。",MaxLength=5000,TextWrapping=TextWrapping.Wrap,Height=59,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,AcceptsReturn=true},
        cover=new(){Name="PostCover",IsReadOnly=true,ToolTip="仅选择本机 JPG 或 PNG 封面"};
    readonly ComboBox declaration=new(){Name="PostDeclaration",ItemsSource=new[]{"自制","转载"},SelectedIndex=-1};
    readonly Button choose=new(){Name="PostChooseCover",Content="选择封面"};
    readonly CheckBox rights=new(){Name="PostRights",Content="我确认拥有作品或已获准发布",VerticalAlignment=VerticalAlignment.Center};
    readonly Button check=new(){Name="PostCheck",Content="本机预检",IsEnabled=false,Background=Accent,Foreground=Brushes.White,BorderBrush=Accent};
    readonly Button preview=new(){Name="PostPreview",Content="表单回读演练",IsEnabled=false};
    readonly Button cancel=new(){Name="PostCancel",Content="取消预检",IsEnabled=false};
    readonly TextBlock status=new(){Name="PostStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,7),Foreground=Accent};
    readonly DataGrid results=new(){
        Name="PostFindings",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,MaxHeight=340,MinHeight=110,RowHeight=double.NaN,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Background=Brushes.White
    };
    CancellationTokenSource? running;
    int revision;
    bool loading;

    public PostCheckPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{renders,refresh,show,season,episode,category,collection,account,title,
            tags,description,cover,declaration,choose,rights,check,cancel,preview,save,load,remove,compare,leave,extract,still,status,results})RegisterName(e.Name,e);
        Background=Brushes.White;
        var panel=new StackPanel{Margin=new Thickness(15,10,15,12)};
        panel.Children.Add(new TextBlock{
            Text="本机预检，不登录、不联网、不投稿。仅点“保存本机草稿”时保存表单，发布授权不会保存。",
            FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,4)});
        panel.Children.Add(new TextBlock{Text="先填公开 UID，留空为匿名。换号会清空未保存的内容。请勿填写密码或验证码。",
            TextWrapping=TextWrapping.Wrap,Foreground=Brushes.SaddleBrown,Margin=new Thickness(0,0,0,10)});
        var form=new Grid();
        foreach(var width in new[]{new GridLength(108),new GridLength(1,GridUnitType.Star),new GridLength(110),new GridLength(1,GridUnitType.Star)})
            form.ColumnDefinitions.Add(new ColumnDefinition{Width=width});
        void Field(string label,FrameworkElement value,int column=0,bool wide=false){
            if(column==0)form.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            int row=form.RowDefinitions.Count-1;
            var text=new TextBlock{Text=label,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(column==0?0:12,0,6,6)};
            Grid.SetRow(text,row);Grid.SetColumn(text,column);form.Children.Add(text);
            value.Margin=new Thickness(0,0,0,6);Grid.SetRow(value,row);Grid.SetColumn(value,column+1);
            if(wide)Grid.SetColumnSpan(value,3);
            AutomationProperties.SetName(value,label);form.Children.Add(value);
        }
        static DockPanel WithButton(FrameworkElement input,Button button){
            var dock=new DockPanel();button.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(button,Dock.Right);dock.Children.Add(button);dock.Children.Add(input);return dock;
        }
        Field("已出片",WithButton(renders,refresh),wide:true);
        Field("公开 UID",WithButton(account,leave));Field("合集 ID",collection,2);
        var draftbar=new WrapPanel();
        foreach(var b in new[]{save,load,remove,compare}){b.Margin=new Thickness(0,0,7,3);draftbar.Children.Add(b);}
        var tools=new StackPanel();
        tools.Children.Add(draftbar);tools.Children.Add(draftStatus);
        Field("本机草稿",tools,wide:true);
        Field("番名",show,wide:true);
        Field("季号",season);Field("集号",episode,2);
        var suggest=new Button{Name="PostTitlePicker",Content="按合集生成…"};
        suggest.Click+=(_,_)=>{
            if(saving||running!=null||renders.SelectedItem is not Item item){status.Text="请先选择已出片任务，并等待当前操作完成。";return;}
            var picker=new CreatorTitleWindow(collection.Text,item.Show,int.TryParse(episode.Text,out int ep)?ep:0){Owner=Window.GetWindow(this),ReturnToDraft=true};
            picker.ShowDialog();
            if(picker.ChosenTitle is not {} picked)return;
            if(!ReferenceEquals(renders.SelectedItem,item)||picker.ChosenEpisode!=item.Episode||picker.ChosenShow!=item.Show||
                (item.Collection.Length>0&&picker.ChosenCollection!=item.Collection)){
                status.Text="所选番名、合集或集号与成片不符，未替换文案。";return;
            }
            collection.Text=picker.ChosenCollection;episode.Text=item.Episode.ToString(CultureInfo.InvariantCulture);
            title.Text=picked;
            if(string.IsNullOrWhiteSpace(tags.Text))tags.Text=CreatorTitles.DefaultTags(picker.ChosenShow);
            rights.IsChecked=false;
        };
        Field("标题",WithButton(title,suggest),wide:true);
        Field("分区 ID",category);Field("作品声明",declaration,2);
        Field("简介（选填）",description,wide:true);
        Field("标签",tags,wide:true);
        var coverRow=new DockPanel();
        coverRow.Children.Add(still);coverRow.Children.Add(WithButton(WithButton(cover,choose),extract));
        Field("封面",coverRow,wide:true);
        cover.TextChanged+=(_,_)=>{still.Source=null;still.Visibility=Visibility.Collapsed;};
        AutomationProperties.SetName(renders,"选择已出片任务");
        AutomationProperties.SetName(cover,"本机封面文件");
        panel.Children.Add(form);
        var live=new Button{Name="CreatorOnline",Content="B 站登录与在线投稿…",ToolTip="打开序集原生投稿工作台，扫码登录并核对账号、稿件和合集。"};
        live.Click+=(_,_)=>{
            var selected=renders.SelectedItem as Item;
            var copy=selected==null?null:Draft(selected);
            var safe=copy!=null&&Store.IsSafeDraft(copy)?copy:null;
            if(Window.GetWindow(this) is MainWindow main)main.ShowCreator(safe);
            else new CreatorLiveWindow(safe){Owner=Window.GetWindow(this)}.ShowDialog();
        };
        var actions=new WrapPanel{Margin=new Thickness(0,2,0,0)};
        foreach(var item in new Control[]{rights,check,cancel,preview,live}){
            item.Margin=new Thickness(0,0,12,4);actions.Children.Add(item);
        }
        panel.Children.Add(new TextBlock{Text="分区填正整数 ID，标签用逗号分隔，封面仅支持本机 JPG / PNG。",TextWrapping=TextWrapping.Wrap,
            Margin=new Thickness(0,0,0,6)});
        panel.Children.Add(actions);panel.Children.Add(status);
        var textStyle=new Style(typeof(TextBlock));
        textStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
        textStyle.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(5,5,5,5)));
        foreach(var (header,path,width) in new[]{("核对项","Field",134),("状态","Status",105),("依据与处理建议","Reason",0)})
            results.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(path),ElementStyle=textStyle,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        panel.Children.Add(results);
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};

        foreach(var input in new[]{season,episode,title,category,description,tags,collection,account,cover})
            {
            input.IsUndoEnabled=false;
            if(input!=account)input.TextChanged+=(_,_)=>InvalidateResult();
        }
        account.TextChanged+=(_,_)=>{if(!loading)ClearIdentity(false);};
        leave.Click+=(_,_)=>ClearIdentity(true);
        extract.Click+=async (_,_)=>await ExtractCover();
        declaration.SelectionChanged+=(_,_)=>InvalidateResult();
        rights.Checked+=(_,_)=>InvalidateResult();rights.Unchecked+=(_,_)=>InvalidateResult();
        renders.SelectionChanged+=(_,_)=>{if(!loading)SelectRender();};
        refresh.Click+=(_,_)=>RefreshRenders();
        choose.Click+=(_,_)=>ChooseCover();
        preview.Click+=(_,_)=>{
            if(renders.SelectedItem is not Item item||!preview.IsEnabled)return;
            using var cts=MediaWorkScope.Link();
            try{
                using(var db=new Store(RuntimePaths.Database))Observe(db);
                if(!preview.IsEnabled||!Store.IsSafeDraft(Draft(item)))return;
                dialog=cts;
                new CreatorPreview(Draft(item),cts.Token){Owner=Window.GetWindow(this)}.ShowDialog();
            }catch(Exception){InvalidateResult("本机预览不可用，请重新预检。");}
            finally{dialog=null;}
        };
        save.Click+=async (_,_)=>await ManageDraft(save);
        load.Click+=async (_,_)=>await ManageDraft(load);
        remove.Click+=async (_,_)=>await ManageDraft(remove);
        compare.Click+=(_,_)=>{
            if(renders.SelectedItem is Item item)CompareRequested?.Invoke(Draft(item),item.SiteId);
        };
        check.Click+=async (_,_)=>await RunCheck();
        cancel.Click+=(_,_)=>InvalidateResult("操作已取消，未保留结果。");
        Loaded+=(_,_)=>{if(running==null&&!saving)RefreshRenders();};
        Unloaded+=(_,_)=>InvalidateResult("重新进入页面后请再次预检。");
    }

    static TextBox Number(string name,int limit){
        var box=new TextBox{Name=name,MaxLength=limit,AllowDrop=false};
        InputMethod.SetIsInputMethodEnabled(box,false);
        box.PreviewTextInput+=(_,e)=>e.Handled=!e.Text.All(char.IsAsciiDigit);
        DataObject.AddPastingHandler(box,(_,e)=>{
            if(e.DataObject.GetData(DataFormats.UnicodeText) is not string pasted||!pasted.All(char.IsAsciiDigit))e.CancelCommand();
        });
        return box;
    }
    void InvalidateResult(string reason="内容已变化，请重新预检。"){
        if(loading)return;
        revision++;running?.Cancel();dialog?.Cancel();preview.IsEnabled=false;
        captureStamp=null;expires=null;
        extract.IsEnabled=running==null&&renders.SelectedItem is Item{Season:>0,Episode:>0};draftStatus.Text="";
        results.ItemsSource=null;status.Foreground=Accent;status.Text=reason;
        check.IsEnabled=running==null&&renders.SelectedItem is Item;
    }
    public void Observe(Store db){
        var current=db.Control().Generation;
        if(generation.HasValue&&generation!=current)ClearIdentity(true);
        generation=current;
        if(captureStamp==null)return;
        try{
            if(captureStamp!=db.CaptureStamp(account.Text)||DateTimeOffset.UtcNow>=expires)
                InvalidateResult("档案已改变或过期，请重新预检。");
        }catch(Exception){InvalidateResult("档案不可用，请重新核对。");}
    }
    void ClearIdentity(bool exit){
        var uid=exit?"":account.Text;
        SelectRender(uid);
        IdentityCleared?.Invoke();
        draftStatus.Text=exit?"已退出本机身份。保存的草稿未删除。":"已切换身份。可恢复当前 UID 与成片对应的草稿。";
    }
    async Task ExtractCover(){
        if(running!=null||saving||renders.SelectedItem is not Item item)return;
        var draft=Draft(item);
        InvalidateResult("正在核验正片和成片，截取单帧…");
        var version=revision;
        using var cts=MediaWorkScope.Link();
        running=cts;cancel.IsEnabled=true;cancel.Content="取消取帧";
        save.IsEnabled=load.IsEnabled=remove.IsEnabled=compare.IsEnabled=extract.IsEnabled=check.IsEnabled=false;
        try{
            var candidate=await Task.Run(async ()=>{
                using var db=new Store(RuntimePaths.Database);
                return await db.PrepareSeasonCover(item.Id,draft.Season,draft.Episode,cts.Token);
            },cts.Token);
            if(version!=revision||!IsLoaded||cts.IsCancellationRequested)return;
            loading=true;
            try{
                using var stream=new MemoryStream(candidate.Media.Frames,false);
                var bitmap=new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();bitmap.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth=256;bitmap.StreamSource=stream;bitmap.EndInit();bitmap.Freeze();
                cover.Text=candidate.Path;still.Source=bitmap;still.Visibility=Visibility.Visible;
            }finally{loading=false;}
            status.Text="已从对应正片提取单帧。未修改已有封面，请重新预检。";
        }catch(OperationCanceledException){if(version==revision)status.Text="已取消取帧。";}
        catch(Exception ex){if(version==revision)status.Text=ex is InvalidOperationException or InvalidDataException?ex.Message:"取帧失败，请核对收件、媒体及编码工具。";}
        finally{
            running=null;cancel.IsEnabled=false;cancel.Content="取消预检";
            save.IsEnabled=load.IsEnabled=remove.IsEnabled=compare.IsEnabled=true;
            extract.IsEnabled=renders.SelectedItem is Item{Season:>0,Episode:>0};
            check.IsEnabled=renders.SelectedItem is Item;
        }
    }
    public void SelectJob(long renderId){
        RefreshRenders();
        var item=renders.Items.OfType<Item>().SingleOrDefault(x=>x.Id==renderId);
        renders.SelectedItem=item;
        if(item==null)InvalidateResult("所选成片已变化，请刷新列表。");
    }
    void RefreshRenders(){
        var previous=(renders.SelectedItem as Item)?.Id;
        InvalidateResult("读取本机成片…");
        loading=true;
        try{
            using var store=new Store(RuntimePaths.Database);
            var shows=store.Shows().ToDictionary(s=>s.Id);
            var intakes=store.Intakes().Where(x=>x.RenderId>0).ToLookup(x=>x.RenderId);
            var items=store.RenderJobs().Where(j=>j.State=="completed").OrderByDescending(j=>j.Id).Select(j=>{
                var row=shows.GetValueOrDefault(j.Show);
                var display=string.IsNullOrWhiteSpace(row?.Site)?j.Show:row.Site;
                var input=intakes[j.Id].SingleOrDefault(x=>x.Show==j.Show);
                var batch=store.ShortBatchItem(j.Id);
                display=batch?.Series??display;
                return new Item(j.Id,$"#{j.Id}  {display}  ·  {Path.GetFileName(j.Output)}",display,input?.Season??batch?.Season??0,input?.Episode??batch?.Episode??0,row?.Season??"",j.Show,batch?.Title??"");
            }).ToList();
            renders.ItemsSource=items;
            renders.SelectedItem=items.FirstOrDefault(i=>i.Id==previous)??items.FirstOrDefault();
        }catch(Exception ex){
            renders.ItemsSource=null;show.Text="—";check.IsEnabled=false;
            status.Text="成片读取失败："+ex.Message;
            return;
        }finally{loading=false;}
        if(previous!=null&&renders.SelectedItem is Item selected&&selected.Id==previous){
            show.Text=selected.Show;InvalidateResult("已刷新成片，请重新预检。");
        }else SelectRender();
    }
    void SelectRender(string uid=""){
        loading=true;
        var item=renders.SelectedItem as Item;
        show.Text=item?.Show??"暂无已完成任务";
        season.Text=item?.Season>0?item.Season.ToString():"";
        episode.Text=item?.Episode>0?item.Episode.ToString():"";
        collection.Text=item?.Collection??"";
        title.Text=item?.SuggestedTitle??"";description.Clear();tags.Clear();cover.Clear();account.Text=uid;category.Clear();
        declaration.SelectedIndex=-1;rights.IsChecked=false;
        loading=false;
        InvalidateResult(item==null?"请先完成出片，再点击“刷新成片”。":"请核对成片及季集身份，补齐表单后执行本机预检。");
    }
    async Task ManageDraft(Button action){
        if(saving||running!=null)return;
        ((ScrollViewer)Content).ScrollToTop();
        if(renders.SelectedItem is not Item item){draftStatus.Text=status.Text="请先选择一条已完成的成片。";return;}
        if(action==remove&&MessageBox.Show(Window.GetWindow(this),$"删除当前身份在成片 #{item.Id} 的本机草稿？视频、当前表单和回执不变。","删除本机草稿",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        var value=Draft(item);
        var version=revision;
        saving=true;
        IsEnabled=false;
        draftStatus.Text=status.Text="正在处理本机草稿…";
        try{
            var restored=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                if(action==save)db.SaveDraft(value);
                else if(action==remove)db.DeleteDraft(item.Id,value.Account);
                else return db.LoadDraft(item.Id,value.Account);
                return null;
            });
            if(revision!=version||!IsLoaded)return;
            if(action==save){status.Text="已保存本机草稿。授权不保存，未提交。";return;}
            if(action==remove){status.Text="仅删除已保存的本机草稿，表单和成片未变。";return;}
            if(restored==null){status.Text="当前身份与成片暂无草稿。";return;}
            loading=true;
            try{
                season.Text=restored.Season>0?restored.Season.ToString():"";
                episode.Text=restored.Episode>0?restored.Episode.ToString():"";
                title.Text=restored.Title;category.Text=restored.Category;description.Text=restored.Description;
                tags.Text=restored.Tags;declaration.SelectedItem=restored.Declaration;cover.Text=restored.Cover;
                collection.Text=restored.Collection;account.Text=restored.Account;rights.IsChecked=false;
            }finally{loading=false;}
            InvalidateResult("已恢复本机草稿，请重新核对权利、账号与档案并预检。");
        }catch(InvalidOperationException ex){status.Text=ex.Message;}
        catch(Exception){status.Text="草稿操作未完成，请检查本机文件和数据库。";}
        finally{
            IsEnabled=true;saving=false;
            if(IsLoaded&&renders.SelectedItem is Item selected&&selected.Id==item.Id)draftStatus.Text=status.Text;
        }
    }
    void ChooseCover(){
        var picker=new OpenFileDialog{Title="选择本机 JPG 或 PNG 封面",Filter="封面图片|*.jpg;*.jpeg;*.png",
            CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false,AddToRecent=false};
        if(picker.ShowDialog()!=true)return;
        try{
            var file=picker.FileName;
            if(!Path.IsPathFullyQualified(file)||file.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(file)!).DriveType is not (DriveType.Fixed or DriveType.Removable)||
                Path.GetExtension(file).ToLowerInvariant() is not (".jpg" or ".jpeg" or ".png"))
                throw new InvalidOperationException("请选择本机 JPG 或 PNG。");
            cover.Text=file;
        }catch(Exception ex){cover.Clear();InvalidateResult(ex.Message);}
    }
    PostDraft Draft(Item item){
        static int Positive(TextBox field)=>int.TryParse(field.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int number)?number:0;
        return new PostDraft(item.Id,Positive(season),Positive(episode),title.Text.Trim(),category.Text.Trim(),description.Text.Trim(),
            tags.Text.Trim(),declaration.SelectedItem as string??"",cover.Text,collection.Text.Trim(),account.Text.Trim(),rights.IsChecked==true);
    }
    async Task RunCheck(){
        if(running!=null||renders.SelectedItem is not Item item)return;
        var draft=Draft(item);
        if(!Store.IsSafeDraft(draft)){InvalidateResult("请移除敏感字段或无效内容后再预检。");return;}
        preview.IsEnabled=extract.IsEnabled=false;
        captureStamp=null;expires=null;
        var version=++revision;
        using var cts=MediaWorkScope.Link();
        save.IsEnabled=load.IsEnabled=remove.IsEnabled=compare.IsEnabled=false;
        draftStatus.Text="";running=cts;check.IsEnabled=false;cancel.IsEnabled=true;
        results.ItemsSource=null;status.Text="正在核对本机证据，未连接平台…";
        try{
            var (findings,stamp,until)=await Task.Run(async ()=>{
                using var store=new Store(RuntimePaths.Database);
                var prior=store.CaptureStamp(draft.Account);
                var rows=await store.CheckPost(draft,cts.Token);
                var deadline=DateTimeOffset.UtcNow.AddMinutes(40);
                if(prior!=""&&store.CurrentCapture(draft.Account) is {} session)
                    deadline=session.Pages.Select(p=>p.Captured).Concat(session.Collections.Select(c=>c.Captured))
                        .DefaultIfEmpty(DateTimeOffset.UtcNow).Min().AddMinutes(40);
                if(prior!=store.CaptureStamp(draft.Account))throw new InvalidOperationException("档案已变化，请重查。");
                return (rows,prior,deadline);
            },cts.Token);
            if(version!=revision||cts.IsCancellationRequested)return;
            captureStamp=stamp;expires=until;
            preview.IsEnabled=true;
            var stops=findings.Count(x=>x.Status=="阻止");
            results.ItemsSource=findings.OrderBy(x=>x.Status switch{"阻止"=>0,"待核实"=>1,"未接通"=>2,"提醒"=>3,_=>4}).ToArray();
            status.Text=$"{DateTime.Now:HH:mm:ss} · 成片 #{item.Id}   {findings.Count} 项中 {stops} 项未通过。当前为本机预检，未发送到平台。";
            status.Foreground=stops==0?Accent:Brushes.SaddleBrown;
            UpdateLayout();
            ((ScrollViewer)Content).ScrollToEnd();
        }catch(OperationCanceledException){if(version==revision)status.Text="预检已取消。";}
        catch(Exception ex){if(version==revision)status.Text="预检中止："+ex.Message;}
        finally{
            save.IsEnabled=load.IsEnabled=remove.IsEnabled=compare.IsEnabled=true;
            running=null;cancel.IsEnabled=false;check.IsEnabled=renders.SelectedItem is Item;
            extract.IsEnabled=renders.SelectedItem is Item{Season:>0,Episode:>0};
        }
    }
}
