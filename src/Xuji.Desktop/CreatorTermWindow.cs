using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class CreatorTermWindow:Window {
    // Editing, deletion and restoration only affect this draft until Save.
    internal sealed class Draft(PlotTerm term){
        public string Original{get;set;}=term.Original;
        public string Machine{get;set;}=term.Machine;
        public string Preferred{get;set;}=term.Preferred;
        internal PlotTerm Value()=>new(Original.Trim(),Machine.Trim(),Preferred.Trim());
    }
    readonly int subject;
    readonly Func<bool> current;
    readonly ObservableCollection<Draft> rows=[];
    readonly DataGrid grid=new(){Name="EpisodeTermGrid",AutoGenerateColumns=false,CanUserAddRows=false,
        CanUserDeleteRows=false,CanUserReorderColumns=false,CanUserSortColumns=false,CanUserResizeRows=false,
        SelectionUnit=DataGridSelectionUnit.FullRow,SelectionMode=DataGridSelectionMode.Single,RowHeight=38};
    readonly Button add=new(){Content="添加译名",Name="AddEpisodeTerm"};
    readonly Button remove=new(){Content="移除所选",Name="RemoveEpisodeTerm",Margin=new Thickness(8,0,8,0)};
    readonly Button restore=new(){Content="恢复默认",Name="ResetEpisodeTerms",ToolTip="先恢复到表格，点保存后生效。"};
    readonly Button save=new(){Content="保存并刷新预览",Name="SaveEpisodeTerms",Margin=new Thickness(8,0,0,0)};
    readonly Button cancel=new(){Content="取消",Name="CancelEpisodeTerms",IsCancel=true};
    readonly TextBlock count=CreatorVisual.Text("");
    readonly TextBlock note=CreatorVisual.Text("");
    internal event Action? Saved;

    internal CreatorTermWindow(int subject,string title,Func<bool> current){
        this.subject=subject;this.current=current;
        CreatorVisual.WindowStyle(this);
        Title="本作译名";WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=790;Height=525;MinWidth=470;MinHeight=440;
        var root=new DockPanel{Margin=new Thickness(16)};
        var head=new StackPanel();
        var titleText=CreatorVisual.Text(title,CreatorVisual.Ink,18,true);
        titleText.TextTrimming=TextTrimming.CharacterEllipsis;titleText.TextWrapping=TextWrapping.NoWrap;titleText.ToolTip=title;
        var line=new DockPanel{Margin=new Thickness(0,0,0,6)};
        var id=CreatorVisual.Text($"Bangumi {subject}",CreatorVisual.Accent,13,true);
        id.Margin=new Thickness(10,0,0,0);DockPanel.SetDock(id,Dock.Right);
        line.Children.Add(id);line.Children.Add(titleText);head.Children.Add(line);
        head.Children.Add(CreatorVisual.Text("原文称谓和机翻用词都匹配时，才使用规范中文译名。仅影响本作的自动翻译，保留原生中文和已投稿内容。"));
        var tools=new DockPanel{Margin=new Thickness(0,12,0,10)};
        count.HorizontalAlignment=HorizontalAlignment.Right;
        tools.Children.Add(add);tools.Children.Add(remove);tools.Children.Add(restore);tools.Children.Add(count);
        head.Children.Add(tools);DockPanel.SetDock(head,Dock.Top);root.Children.Add(head);
        var foot=new StackPanel{Margin=new Thickness(0,10,0,0)};
        foot.Children.Add(note);
        foot.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0),
            HorizontalAlignment=HorizontalAlignment.Right,Children={cancel,save}});
        DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var text=new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
        text.Setters.Add(new Setter(MarginProperty,new Thickness(7,0,7,0)));
        text.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        text.Setters.Add(new Setter(ToolTipProperty,new Binding("Text"){RelativeSource=RelativeSource.Self}));
        foreach(var (heading,path) in new[]{("原文称谓",nameof(Draft.Original)),("机翻用词",nameof(Draft.Machine)),("规范中文译名",nameof(Draft.Preferred))})
            grid.Columns.Add(new DataGridTextColumn{Header=heading,Width=new DataGridLength(1,DataGridLengthUnitType.Star),
                MinWidth=116,ElementStyle=text,Binding=new Binding(path){Mode=BindingMode.TwoWay}});
        System.Windows.Automation.AutomationProperties.SetName(grid,"本作译名表");
        grid.ItemsSource=rows;
        root.Children.Add(CreatorVisual.Table(grid,"还没有译名，点“添加译名”开始填写。"));Content=root;
        grid.SelectionChanged+=(_,_)=>Controls();
        add.Click+=(_,_)=>Add();
        remove.Click+=(_,_)=>Remove();
        restore.Click+=(_,_)=>LoadTerms(true);
        save.Click+=(_,_)=>Save();
        cancel.Click+=(_,_)=>Close();
        LoadTerms(false);
    }
    void Controls(){
        count.Text=$"{rows.Count} / 128 条";
        add.IsEnabled=grid.IsEnabled&&rows.Count<128;
        remove.IsEnabled=grid.IsEnabled&&grid.SelectedItem is Draft;
        save.IsEnabled=grid.IsEnabled;
        CreatorVisual.SetAction(save,save.IsEnabled);
    }
    void Notice(string message,bool error=false){
        note.Text=message;note.Foreground=error?CreatorVisual.Danger:CreatorVisual.Muted;
    }
    void LoadTerms(bool defaults){
        try{
            var terms=defaults?PlotGlossary.Default(subject):PlotGlossary.Read(subject);
            grid.CancelEdit(DataGridEditingUnit.Cell);grid.CancelEdit(DataGridEditingUnit.Row);
            rows.Clear();
            foreach(var term in terms)rows.Add(new Draft(term));
            grid.IsEnabled=true;grid.SelectedIndex=-1;
            Notice(defaults?"已将默认译名填入表格，保存后才生效。取消可保留原设置。":
                "双击单元格修改。机翻用词填 2 至 64 个字符，其余两列各填 1 至 64 个字符。");
        }catch(Exception ex)when(ex is not OutOfMemoryException){
            grid.IsEnabled=false;
            Notice("无法读取本作译名。请关闭后重试，或恢复默认后重新保存。",true);
        }
        Controls();
    }
    bool FinishEdit()=>grid.CommitEdit(DataGridEditingUnit.Cell,true)&&grid.CommitEdit(DataGridEditingUnit.Row,true);
    void Add(){
        if(!add.IsEnabled||!FinishEdit())return;
        var row=new Draft(new PlotTerm("","",""));
        rows.Add(row);grid.SelectedItem=row;grid.CurrentCell=new DataGridCellInfo(row,grid.Columns[0]);
        grid.ScrollIntoView(row,grid.Columns[0]);Controls();
        Notice("填写原文中出现的称谓、机翻给出的用词和希望使用的中文译名。");
        if(IsLoaded){grid.UpdateLayout();grid.Focus();grid.BeginEdit();}
    }
    void Remove(){
        if(!FinishEdit()||grid.SelectedItem is not Draft row)return;
        int index=grid.SelectedIndex;rows.Remove(row);
        grid.SelectedIndex=Math.Min(index,rows.Count-1);
        Controls();
        Notice(rows.Count==0?"保存空表将停用本作译名规则，之后仍可恢复默认。":"已从表格移除，保存后生效。");
    }
    void Save(){
        if(!save.IsEnabled||!FinishEdit())return;
        if(!current()){
            grid.IsEnabled=restore.IsEnabled=false;Controls();
            Notice("账号或作品绑定已变化，未保存。请关闭后重新核对。",true);return;
        }
        try{PlotGlossary.Save(subject,rows.Select(row=>row.Value()).ToArray());}
        catch(InvalidDataException ex){Notice(ex.Message,true);return;}
        catch(Exception ex)when(ex is not OutOfMemoryException){Notice("无法保存本作译名，请检查本地目录后重试。",true);return;}
        Close();Saved?.Invoke();
    }
}
