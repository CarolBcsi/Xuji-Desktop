using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class PlaybackLineWindow:Window {
    sealed record SourceItem(string Id,string Title);
    sealed record Entry(string Provider,string Line,string Reason);
    readonly ComboBox source=new(){Name="RuleSource",DisplayMemberPath="Title",SelectedValuePath="Id",Padding=new Thickness(5)};
    readonly TextBox line=new(){Name="RuleLine",MaxLength=64,Padding=new Thickness(6)};
    readonly TextBox reason=new(){Name="RuleReason",MaxLength=120,Padding=new Thickness(6)};
    readonly TextBlock note=new(){Name="RuleStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,12,0)};
    readonly DataGrid grid=new(){Name="BlockedLines",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        CanUserReorderColumns=false,CanUserSortColumns=false,SelectionMode=DataGridSelectionMode.Single,
        HeadersVisibility=DataGridHeadersVisibility.Column,RowHeight=34,ColumnHeaderHeight=33,
        Background=Brushes.White,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal};
    readonly Dictionary<string,string> sources;
    readonly List<PlaybackLineRule> rules=[];
    PlaybackLineRule[] expected=PlaybackLineBlocklist.Read();
    internal bool Saved{get;private set;}

    internal PlaybackLineWindow(Store db,string? initialSource=null,Func<string,string>? display=null){
        Title="线路黑名单";
        Width=828;Height=520;MinWidth=680;MinHeight=435;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        SourceUi.Dialog(this);
        sources=db.SourceProviders().ToDictionary(p=>p.Id,p=>display?.Invoke(p.Name)??p.Name);
        source.ItemsSource=sources.Select(pair=>new SourceItem(pair.Key,pair.Value)).ToArray();
        rules.AddRange(expected);
        var panel=new DockPanel{Margin=new Thickness(16),Background=Background};
        Content=panel;
        void DockAt(UIElement element,Dock side=Dock.Top){
            DockPanel.SetDock(element,side);panel.Children.Add(element);
        }
        var form=new StackPanel();
        form.Children.Add(SourceUi.Heading("\uE711","按来源屏蔽线路"));
        form.Children.Add(new TextBlock{Text="填写详情页的线路名，仅屏蔽所选来源。停止队列后可保存，关闭将放弃未保存的修改。",
            Foreground=SourceUi.Secondary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,0,0,9)});
        var fields=new Grid();
        void Field(int index,string caption,Control input){
            fields.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(index==2?2:1,GridUnitType.Star)});
            var part=new StackPanel{Margin=new Thickness(0,0,index==2?0:9,0)};
            Grid.SetColumn(part,index);
            part.Children.Add(new TextBlock{Text=caption,Margin=new Thickness(0,0,0,4)});
            input.MinHeight=34;
            System.Windows.Automation.AutomationProperties.SetName(input,caption);
            part.Children.Add(input);fields.Children.Add(part);
        }
        Field(0,"来源",source);Field(1,"线路名",line);Field(2,"原因（选填）",reason);
        form.Children.Add(fields);
        Button ActionButton(string name,string text,Action action){
            var button=new Button{Name=name,Content=text,Margin=new Thickness(0,6,8,8),Padding=new Thickness(13,5,13,5)};
            button.Click+=(_,_)=>{
                try{action();}
                catch(Exception ex)when(ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException){
                    note.Text="未保存 · "+ex.Message;
                }
            };
            return button;
        }
        var edit=ActionButton("UpdateRule","修改选中项",()=>Edit(false));
        var remove=ActionButton("RemoveRule","移除选中项",()=>{
            int index=grid.SelectedIndex;
            if(index<0)return;
            rules.RemoveAt(index);Refresh(Math.Min(index,rules.Count-1),"已移除，尚未保存。");
        });
        var reset=ActionButton("DefaultRules","恢复默认",()=>{
            foreach(var rule in PlaybackLineBlocklist.Defaults()){
                int index=rules.FindIndex(x=>x.Source==rule.Source&&PlaybackLineBlocklist.SameLine(rule.Source,x.Line,rule.Line));
                if(index<0)rules.Add(rule);else rules[index]=rule;
            }
            Refresh(0,"已恢复内置规则，保留其他自定义线路。尚未保存。");
        });
        reset.ToolTip="补回默认规则及原因，不移除其他自定义规则。";
        remove.Foreground=SourceUi.Danger;
        form.Children.Add(new WrapPanel{Children={ActionButton("AddRule","添加",()=>Edit(true)),edit,remove,reset,
            ActionButton("ShowInspectionHistory","线路检测记录…",()=>new PlaybackInspectionWindow(db,display){Owner=this}.ShowDialog())}});
        DockAt(SourceUi.Card(form));
        var bottom=new DockPanel{Margin=new Thickness(0,8,0,0)};
        var save=ActionButton("SaveRules","保存黑名单",()=>{
            int index=grid.SelectedIndex;
            if(index>=0&&sources.ContainsKey(rules[index].Source)&&rules[index]!=new PlaybackLineRule(
                    source.SelectedValue as string??"",line.Text.Trim(),reason.Text.Trim())||
               index<0&&(!string.IsNullOrWhiteSpace(line.Text)||!string.IsNullOrWhiteSpace(reason.Text)))
                throw new InvalidOperationException("编辑内容尚未加入列表，请先点添加或修改选中项。");
            PlaybackLineBlocklist.Save(expected,rules.ToArray());
            Saved=true;
            expected=PlaybackLineBlocklist.Read();
            rules.Clear();rules.AddRange(expected);
            Refresh(index,"已保存 · "+PlaybackLineBlocklist.Notice);
        });
        SourceUi.Primary(save);note.Foreground=SourceUi.Secondary;
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,Children={save,ActionButton("DismissRules","关闭",Close)}};
        DockPanel.SetDock(buttons,Dock.Right);bottom.Children.Add(buttons);bottom.Children.Add(note);
        DockAt(bottom,Dock.Bottom);
        foreach(var (header,key,width) in new[]{("来源","Provider",184),("线路名","Line",184),("原因","Reason",0)}){
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center));
            style.Setters.Add(new Setter(TextBlock.MarginProperty,new Thickness(6,0,6,0)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(TextBlock.ToolTipProperty,new Binding(key)));
            grid.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(key),ElementStyle=style,
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),MinWidth=130});
        }
        grid.SelectionChanged+=(_,_)=>{
            int index=grid.SelectedIndex;
            remove.IsEnabled=index>=0;
            edit.IsEnabled=index>=0&&index<rules.Count&&sources.ContainsKey(rules[index].Source);
            if(index<0||index>=rules.Count)return;
            var item=rules[index];
            source.SelectedValue=item.Source;line.Text=item.Line;reason.Text=item.Reason;
        };
        edit.IsEnabled=remove.IsEnabled=false;
        panel.Children.Add(SourceUi.List(grid,"未设置黑名单。请在上方选择来源并添加线路。"));
        Refresh(initialSource==null?0:rules.FindIndex(r=>r.Source==initialSource),
            $"当前 {expected.Length} 条生效。先添加或修改列表，再保存。");
        if(grid.SelectedIndex<0){
            if(initialSource!=null&&sources.ContainsKey(initialSource))source.SelectedValue=initialSource;
            else source.SelectedIndex=0;
        }
    }
    void Refresh(int selection,string message){
        grid.ItemsSource=rules.Select(r=>new Entry(sources.GetValueOrDefault(r.Source,"未载入 · "+r.Source),r.Line,r.Reason)).ToArray();
        grid.SelectedIndex=selection>=0&&selection<rules.Count?selection:-1;
        if(grid.SelectedIndex>=0)grid.ScrollIntoView(grid.SelectedItem);
        else{line.Clear();reason.Clear();}
        note.Text=message;
    }
    void Edit(bool add){
        if(source.SelectedValue is not string id||!sources.ContainsKey(id))throw new InvalidOperationException("请选择可用来源。");
        string name=line.Text.Trim();
        if(name.Length==0)throw new InvalidOperationException("请填写线路名。");
        int index=add?rules.Count:grid.SelectedIndex;
        if(index<0)return;
        if(rules.Where((_,i)=>i!=index).Any(r=>r.Source==id&&PlaybackLineBlocklist.SameLine(id,r.Line,name)))
            throw new InvalidOperationException("当前来源已有同名线路。");
        var rule=new PlaybackLineRule(id,name,reason.Text.Trim());
        if(add)rules.Add(rule);else rules[index]=rule;
        Refresh(index,"列表已更新，尚未保存。");
    }
}
