using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class SubjectSearchWindow:Window {
    internal string? SavedShow{get;private set;}
    internal int SavedId{get;private set;}
    internal string Result{get;private set;}="";
    internal SubjectSearchWindow(string text,string? localId,
        Func<string,int,int,int,CancellationToken,Task<SubjectPage>>? lookup=null){
        lookup??=SubjectSearch.FindAsync;
        Title="Bangumi · 备选追踪与搜番";Width=865;Height=575;MinWidth=595;MinHeight=408;
        SourceUi.Dialog(this);
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        using var initial=new Store(RuntimePaths.Database);
        var owners=initial.BangumiOwners();
        var library=initial.Shows().Where(s=>!Store.IsOfflineSample(s)).ToDictionary(s=>s.Id);
        var local=localId!=null&&!owners.ContainsValue(localId)?library.GetValueOrDefault(localId):null;
        var today=DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8));
        var body=new DockPanel{Margin=new Thickness(18)};Content=body;
        var top=new StackPanel();
        var bottom=new StackPanel();
        var card=SourceUi.Card(top);
        DockPanel.SetDock(card,Dock.Top);DockPanel.SetDock(bottom,Dock.Bottom);
        body.Children.Add(card);body.Children.Add(bottom);
        var query=new TextBox{Name="SubjectQuery",Text=text,MaxLength=2048,Width=242,
            ToolTip="输入番名、数字编号、#编号或 Bangumi 条目网址。留空可按首播季度浏览。"};
        var year=new ComboBox{Width=82,ItemsSource=Enumerable.Range(1900,today.Year-1898).Reverse(),SelectedItem=today.Year};
        var season=new ComboBox{Width=116,ItemsSource=new[]{"不限首播季","1–3 月","4–6 月","7–9 月","10–12 月"},SelectedIndex=0};
        var hint=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,8)};
        Button Action(string caption)=>new(){Content=caption,Padding=new Thickness(10,5,10,5)};
        var now=Action("本季新作");var find=Action("搜索");var prev=Action("上一页");var next=Action("下一页");
        var add=Action("加入追踪");var link=Action("关联已有番剧");var back=Action("关闭");back.IsCancel=true;
        find.Name="SubjectFind";add.Name="SubjectAdd";
        SourceUi.Primary(find);hint.Foreground=SourceUi.Secondary;
        var pageLabel=new TextBlock();
        var grid=new DataGrid{Name="SubjectResults",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Extended,
            HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=34};
        foreach(var (label,path,width) in new[]{("中文名","Entry.Chinese",0),("原名","Entry.Name",0),("形式","Format",125),("首播日期","Date",114),("编号","Entry.Id",86)})
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding(path),Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        static WrapPanel Line(params FrameworkElement[] elements){
            var line=new WrapPanel();
            foreach(var item in elements){
                item.Margin=new Thickness(0,4,8,4);
                item.VerticalAlignment=VerticalAlignment.Center;
                line.Children.Add(item);
            }
            return line;
        }
        top.Children.Add(Line(SourceUi.Search(query,"番名、编号或条目网址"),year,season,find,now));
        top.Children.Add(new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0),Foreground=SourceUi.Secondary,
            Text="可手动追踪任何产地的动画和三次元作品。编号和条目网址可跨季度查找，按 Ctrl 或 Shift 多选。"});
        bottom.Children.Add(hint);
        bottom.Children.Add(Line(prev,pageLabel,next,add,link,back));
        body.Children.Add(SourceUi.List(grid,"输入番名、编号或选择首播季度后搜索。"));
        if(local==null)link.Visibility=Visibility.Collapsed;
        SubjectPage? data=null;
        CancellationTokenSource? pending=null;
        string note=local==null?"加入追踪后，下载和投稿默认关闭。":$"可关联到已有番剧「{local.Site}」，保留当前开关。";
        void Update(){
            bool idle=pending==null;
            var available=grid.SelectedItems.Cast<SubjectHit>().Count(x=>!owners.ContainsKey(x.Entry.Id));
            bool choose=idle&&available>0;
            add.Content=grid.SelectedItems.Count>1?$"加入追踪（{available} 部）":"加入追踪";
            query.IsEnabled=season.IsEnabled=now.IsEnabled=grid.IsEnabled=idle;
            year.IsEnabled=idle&&season.SelectedIndex>0;
            add.IsEnabled=choose;link.IsEnabled=choose&&local!=null&&grid.SelectedItems.Count==1;
            find.Content=idle?"搜索":"取消查询";
            prev.IsEnabled=idle&&data is {Page:>0};
            next.IsEnabled=idle&&data!=null&&data.Page<49&&data.Total>(data.Page+1)*SubjectSearch.Size;
            pageLabel.Text=data==null?"":$"第 {data.Page+1} 页 · 共 {data.Total} 条";
        }
        void Reset(){data=null;grid.ItemsSource=null;hint.Text=note;Update();}
        async Task Search(int page){
            if(pending!=null){pending.Cancel();return;}
            using var cts=new CancellationTokenSource();
            pending=cts;Reset();hint.Text="正在读取公开动画和三次元条目…";
            try{
                using(var db=new Store(RuntimePaths.Database))db.CheckSubjectSearch();
                var found=await lookup(query.Text,(int)year.SelectedItem,season.SelectedIndex,page,cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(!IsLoaded)return;
                data=found;grid.ItemsSource=found.Items;
                hint.Text=found.Items.Length==0?"本页没有符合筛选条件的作品。可取消季度限制或尝试原名。":note;
            }catch(OperationCanceledException){hint.Text="查询已取消。";}
            catch(Exception e){hint.Text=e.Message;}
            finally{pending=null;Update();}
        }
        static string Save(Store db,SubjectHit hit,ShowRow? associate)=>
            hit.Candidate is {} candidate?db.TrackManualSubject(candidate,associate):db.AcceptSubjectSearch(hit.Entry,associate);
        void Apply(bool attach){
            if(pending!=null||grid.SelectedItem is not SubjectHit hit)return;
            if(!attach&&grid.SelectedItems.Count>1){
                var selected=grid.SelectedItems.Cast<SubjectHit>().Where(x=>!owners.ContainsKey(x.Entry.Id)).ToArray();
                if(selected.Length==0)return;
                var failures=new List<string>();
                int saved=0;
                try{
                    using var db=new Store(RuntimePaths.Database);
                    foreach(var item in selected){
                        try{
                            SavedShow=Save(db,item,null);
                            SavedId=item.Entry.Id;
                            saved++;
                        }catch(Exception ex)when(ex is InvalidOperationException or ArgumentException or System.IO.InvalidDataException){
                            failures.Add($"#{item.Entry.Id} {ex.Message}");
                        }
                    }
                }catch(Exception ex){failures.Add(ex.Message);}
                Result=$"已加入追踪 {saved} 部，下载和投稿未开启。已有归属的条目已跳过。";
                if(failures.Count>0)MessageBox.Show(this,Result+"\n"+string.Join("\n",failures),"部分作品未加入");
                if(saved>0)DialogResult=true;
                return;
            }
            if(attach&&(local==null||MessageBox.Show(this,
               $"已有番剧　{local.Site}（本地编号 {local.Id}）\nBangumi　{hit.Entry.Chinese} {hit.Entry.Name} · #{hit.Entry.Id}\n首播　{hit.Date}\n关联后保留追踪、下载、投稿开关。确认对应同一番季？",
               "核对关联",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes))return;
            try{
                using var db=new Store(RuntimePaths.Database);
                SavedShow=Save(db,hit,attach?local:null);
                SavedId=hit.Entry.Id;
                Result=(attach?"已关联，原开关未变":"已加入追踪，下载和投稿未开启")+$" · #{SavedId}";
                DialogResult=true;
            }catch(Exception e){hint.Text=e.Message;}
        }
        query.TextChanged+=(_,_)=>Reset();
        query.KeyDown+=async(_,e)=>{if(e.Key==Key.Enter&&pending==null){e.Handled=true;await Search(0);}};
        year.SelectionChanged+=(_,_)=>Reset();season.SelectionChanged+=(_,_)=>Reset();
        grid.SelectionChanged+=(_,_)=>{
            hint.Text=grid.SelectedItem is not SubjectHit hit?note:owners.TryGetValue(hit.Entry.Id,out var owner)?
                $"Bangumi #{hit.Entry.Id} 已关联「{library.GetValueOrDefault(owner)?.Site??"本地番剧"}」，未重复添加。":
                hit.Candidate is {} row?$"#{row.Id} · {row.Status}（{row.Country}） · {note}":note;
            Update();
        };
        now.Click+=async(_,_)=>{query.Clear();year.SelectedItem=today.Year;season.SelectedIndex=(today.Month-1)/3+1;await Search(0);};
        find.Click+=async(_,_)=>await Search(0);
        prev.Click+=async(_,_)=>{if(data!=null)await Search(data.Page-1);};
        next.Click+=async(_,_)=>{if(data!=null)await Search(data.Page+1);};
        add.Click+=(_,_)=>Apply(false);link.Click+=(_,_)=>Apply(true);
        Closed+=(_,_)=>pending?.Cancel();
        Reset();
        if(JapanSeason.TrySubjectId(text,out _))ContentRendered+=async(_,_)=>await Search(0);
    }
}

