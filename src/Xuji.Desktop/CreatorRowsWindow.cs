using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

// The operator supplies only visible table cells. The window never reads a browser
// profile or the clipboard, and the source text is not part of the saved batch.
public sealed class CreatorRowsWindow : Window {
    readonly bool members;
    CaptureSession session;
    CapturePage? pageDraft;
    CaptureCollection? setDraft;
    WorkNames? works;
    string NameFor(string number,string fileId)=>CreatorLabels.Work(works??WorkNames.Empty,number,fileId);
    readonly TextBox page=Box("Page"),pages=Box("Pages"),total=Box("Total"),
        collection=Box("Collection",145),site=Box("Site",180),season=Box("Season"),
        observed=Box("Observed",230);
    readonly TextBox input=new(){Name="CreatorRowsInput",AcceptsReturn=true,AcceptsTab=true,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        TextWrapping=TextWrapping.NoWrap,Height=110,Padding=new Thickness(5),IsUndoEnabled=false,AllowDrop=false};
    readonly DataGrid grid=new(){Name="CreatorRowsGrid",IsReadOnly=true,AutoGenerateColumns=false,
        CanUserAddRows=false,CanUserSortColumns=false,CanUserReorderColumns=false,EnableRowVirtualization=true,
        HeadersVisibility=DataGridHeadersVisibility.Column,ColumnWidth=new DataGridLength(1,DataGridLengthUnitType.Star)};
    readonly TextBlock status=new(){Name="CreatorRowsStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)},
        heading=new(){FontSize=17,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
    readonly CheckBox consent=new(){Name="CreatorRowsConsent",Content="已核对 UID、来源时间和完整明细"},
        replace=new(){Name="CreatorRowsReplace",Content="替换已有记录",Visibility=Visibility.Collapsed};
    readonly Button preview=Action("Preview","预览明细"),save=Action("Save","保存到本轮"),close=Action("Close","完成并关闭");
    readonly StackPanel editor=new();
    bool busy;

    static Button Action(string id,string text)=>new(){Name="CreatorRows"+id,Content=text,Padding=new Thickness(13,5,13,5)};
    static TextBox Box(string id,double width=78)=>new(){Name="CreatorRows"+id,Width=width,Padding=new Thickness(4,3,4,3),IsUndoEnabled=false};
    static WrapPanel Line(params object[] items)=>CreatorVisual.FieldLine(new Thickness(0,0,9,6),items);
    const string ClockFormat="yyyy-MM-dd HH:mm:ss zzz";
    public CreatorRowsWindow(CaptureSession session,bool collections){
        CreatorVisual.WindowStyle(this);
        this.session=session;
        members=collections;
        Title=members?"粘贴合集成员 · 逐合集编辑明细":"粘贴稿件页 · 分页采集";
        Width=990;Height=710;MinWidth=820;MinHeight=590;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{grid,status,consent,replace,preview,save,close})
            RegisterName(e.Name,e);
        var layout=new DockPanel{Margin=new Thickness(18)};
        Content=layout;
        DockPanel.SetDock(editor,Dock.Top);layout.Children.Add(editor);
        editor.Children.Add(heading);
        editor.Children.Add(new TextBlock{Text="仅核对本地记录，不登录、不修改平台。只粘贴可见数据行，列之间用 Tab 分隔。请勿粘贴链接或登录资料。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,10)});
        editor.Children.Add(members?Line("合集 ID",collection,"旧档案编号",site,"季",season,"成员总数",total):
            Line("本页页码",page,"总页数",pages,"稿件总数",total));
        editor.Children.Add(Line("实际采集时间",observed,"含时区 · 最早不超过 40 分钟，同轮跨度不超过 20 分钟"));
        editor.Children.Add(new TextBlock{Text=members?
            "位置　AID　｜　位置从 1 开始，请包含全部成员。已确认的空合集填 0，明细留空。":
            "AID　BVID　旧档案编号　季　集　合集 ID　状态　｜　按页粘贴；未归属的合集 ID 留空或填 —，仅暂存。",TextWrapping=TextWrapping.Wrap});
        input.Margin=new Thickness(0,4,0,8);
        editor.Children.Add(input);
        var lower=new StackPanel();
        lower.Children.Add(status);
        lower.Children.Add(Line(preview,consent,replace,save,close));
        DockPanel.SetDock(lower,Dock.Bottom);layout.Children.Add(lower);
        layout.Children.Add(grid);
        void Column(string title,string prop,double weight)=>grid.Columns.Add(new DataGridTextColumn{
            Header=title,Binding=new Binding(prop),ElementStyle=MediaSurface.Cell(prop),
            MinWidth=prop switch{"Aid"=>137,"Bvid"=>129,"SiteId"=>99,"Collection"=>90,_=>44},
            Width=new DataGridLength(weight,DataGridLengthUnitType.Star)});
        if(members){Column("位置","Position",1);Column("AID","Aid",2);}
        else{
            grid.Columns.Add(CreatorLabels.Column<CaptureVideo>("作品",180,v=>NameFor(v.Collection,v.SiteId)));
            Column("季","Season",.5);Column("集","Episode",.6);
            grid.Columns.Add(CreatorLabels.Column<CaptureVideo>("状态",92,v=>CreatorLabels.State(v.State),
                v=>$"{CreatorLabels.State(v.State)} · 原始状态 {v.State}"));
            Column("AID","Aid",1.4);Column("BVID","Bvid",1.4);Column("旧档案编号","SiteId",1.7);
            Column("合集编号","Collection",1.4);
            grid.Columns[0].MinWidth=124;
            grid.Columns[3].MinWidth=86;
        }
        foreach(var field in members?new[]{collection,site,season,total,observed,input}:new[]{page,pages,total,observed,input}){
            RegisterName(field.Name,field);
            field.TextChanged+=(_,_)=>InvalidateDraft("内容已改变，请重新预览并确认。");
        }
        consent.Checked+=(_,_)=>Controls();consent.Unchecked+=(_,_)=>Controls();
        replace.Checked+=(_,_)=>Controls();replace.Unchecked+=(_,_)=>Controls();
        preview.Click+=async (_,_)=>await ReadRows();
        save.Click+=async (_,_)=>await Save();
        close.Click+=(_,_)=>Close();
        Closing+=(_,e)=>{if(busy)e.Cancel=true;};
        Closed+=(_,_)=>{input.Clear();grid.ItemsSource=null;};
        Next();
        InvalidateDraft("核对实际采集时间，再粘贴明细。关闭时仅保留已保存的记录。");
    }
    void Next(){
        input.Clear();
        observed.Text=DateTimeOffset.Now.ToString(ClockFormat,CultureInfo.InvariantCulture);
        heading.Text=$"公开 UID {session.Account}　·　已录 {session.Pages.Length} 页稿件　·　合集 {session.Collections.Length}/{session.CollectionCount}";
        if(members){
            collection.Clear();site.Clear();season.Clear();total.Clear();
            collection.Focus();
        }else{
            int next=session.MissingPages.FirstOrDefault();
            page.Text=next>0?next.ToString(CultureInfo.InvariantCulture):"";
            if(session.Pages.FirstOrDefault() is {} first){
                pages.Text=first.PageCount.ToString(CultureInfo.InvariantCulture);
                total.Text=first.Total.ToString(CultureInfo.InvariantCulture);
            }
            input.Focus();
        }
    }
    void Controls(){
        bool ready=!busy&&(pageDraft!=null||setDraft!=null);
        editor.IsEnabled=preview.IsEnabled=close.IsEnabled=!busy;
        consent.IsEnabled=replace.IsEnabled=ready;
        save.IsEnabled=ready&&consent.IsChecked==true&&(replace.Visibility!=Visibility.Visible||replace.IsChecked==true);
    }
    void InvalidateDraft(string note){
        pageDraft=null;setDraft=null;grid.ItemsSource=null;
        consent.IsChecked=replace.IsChecked=false;replace.Visibility=Visibility.Collapsed;
        status.Text=note;Controls();
    }
    static int Number(TextBox box,string name){
        if(int.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int n))return n;
        throw new InvalidDataException("请填写有效的"+name+"。");
    }
    async Task ReadRows(){
        if(busy)return;
        busy=true;InvalidateDraft("正在核对录入格式…");
        try{
            if(!DateTimeOffset.TryParseExact(observed.Text.Trim(),ClockFormat,CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var time)||time>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-time>TimeSpan.FromMinutes(40))
                throw new InvalidDataException("请核对采集时间，格式如 2026-12-16 09:00:00 +08:00，不能过期或晚于当前。");
            var text=input.Text;
            int count=Number(total,"总数");
            works??=await Task.Run(CreatorLabels.OfflineNames);
            bool exists;
            string detail;
            if(members){
                string id=collection.Text.Trim(),key=site.Text.Trim();
                int s=Number(season,"季号");
                var draft=await Task.Run(()=>CreatorRows.Members(session.Account,time,id,key,s,count,text));
                exists=session.Collections.Any(x=>x.Collection==draft.Collection);
                detail=$"{NameFor(draft.Collection,draft.SiteId)} · 第 {draft.Season} 季 · "+
                    (draft.Count==0?"空合集":draft.Count+" 个成员，已按位置排列")+$" · 合集 {draft.Collection} · 旧档案编号 {draft.SiteId}";
                grid.ItemsSource=draft.Members.Select((aid,i)=>new{Position=i+1,Aid=aid}).ToArray();
                setDraft=draft;
            }else{
                int index=Number(page,"页码"),length=Number(pages,"总页数");
                var draft=await Task.Run(()=>CreatorRows.Page(session.Account,time,index,length,count,text));
                exists=session.Pages.Any(x=>x.Page==draft.Page);
                detail=$"第 {draft.Page}/{draft.PageCount} 页 · 本页 {draft.Videos.Length} 条 · 稿件总数 {draft.Total}";
                int pending=draft.Videos.Count(v=>v.Collection=="");
                if(pending>0)detail+=$" · {pending} 条未归属，补齐前不可完成整轮核验";
                grid.ItemsSource=draft.Videos;pageDraft=draft;
            }
            replace.Visibility=exists?Visibility.Visible:Visibility.Collapsed;
            status.Text=detail+(exists?"。本轮已有同编号记录，需另行确认替换。":"。预览未保存，请核对后确认。");
        }catch(InvalidDataException ex){InvalidateDraft(ex.Message);}
        catch(Exception){InvalidateDraft("明细不符合要求，请核对来源、列顺序、标识和数量。");}
        finally{busy=false;Controls();}
    }
    async Task Save(){
        if(busy||!save.IsEnabled)return;
        var prior=session;var p=pageDraft;var c=setDraft;
        var overwrite=replace.IsChecked==true;
        busy=true;Controls();status.Text="正在保存本轮记录…";
        try{
            session=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                return p!=null?db.SaveCapturePage(prior,p,overwrite):db.SaveCaptureCollection(prior,c!,overwrite);
            });
            Next();
            var more=members?session.MissingCollectionCount>0:session.MissingPages.Length>0;
            InvalidateDraft($"已保存{(members?NameFor(c!.Collection,c.SiteId)+"（合集 "+c.Collection+"）":"第 "+p!.Page+" 页")}。"+
                (more?"可继续录入下一份明细。":"本类明细已录齐，请关闭并返回核对整轮结果。"));
        }catch(InvalidOperationException ex){InvalidateDraft(ex.Message);}
        catch(Exception){InvalidateDraft("保存结果未确认。请关闭窗口并重新载入本轮，不要重复覆盖。");}
        finally{busy=false;Controls();}
    }
}

