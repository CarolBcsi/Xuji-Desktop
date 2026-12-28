using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// Work on a detached copy until the parent preview is confirmed.
internal sealed class PartTailWindow:Window {
    readonly SortedDictionary<int,EpisodePartTail> edits=new();
    readonly ListBox rows=new(){Name="IndividualTails",Margin=new(0,10,0,8),MinHeight=65};
    readonly TextBox number=new(){Name="TailPartNumber",Text="1",Width=70,MaxLength=5,Padding=new(5,4,5,4)};
    readonly ComboBox kind=new(){Name="IndividualTailKind",ItemsSource=new[]{"不拼接","快速片尾","第一档片尾","第二档片尾","自选视频"},Width=119,SelectedIndex=0};
    readonly TextBlock notice=CreatorVisual.Text("");
    readonly Button remove=new(){Name="RemovePartTail",Content="恢复默认",IsEnabled=false,Padding=new(9,5,9,5)};
    readonly Button change=new(){Name="SetPartTail",Content="添加或更新",Padding=new(9,5,9,5)};
    internal EpisodePartTail[] Plan=>edits.Values.ToArray();
    internal PartTailWindow(EpisodePartTail[] source){
        foreach(var entry in source)edits.Add(entry.Number,entry);
        Title="逐 P 设置片尾";Width=560;Height=425;MinWidth=435;MinHeight=365;
        ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=System.Windows.Media.Brushes.White;
        AutomationProperties.SetName(number,"P 序号，从 1 开始");
        AutomationProperties.SetName(kind,"指定片尾");
        AutomationProperties.SetName(rows,"已单独设置的片尾");
        var body=new DockPanel{Margin=new(18,15,18,14)};
        Content=body;
        void Add(FrameworkElement element,Dock side=Dock.Top){
            DockPanel.SetDock(element,side);body.Children.Add(element);
        }
        Add(CreatorVisual.Text("逐 P 设置片尾",CreatorVisual.Ink,17,true));
        var help=CreatorVisual.Text("未指定的 P 使用默认片尾。整部应用时，每集从 P1 开始计数，超过实际段数的设置会跳过。",CreatorVisual.Muted);
        help.TextWrapping=TextWrapping.Wrap;help.Margin=new(0,4,0,10);Add(help);
        var line=new WrapPanel();
        foreach(var element in new FrameworkElement[]{CreatorVisual.Text("第"),number,CreatorVisual.Text("P"),kind,change}){
            element.Margin=new(0,1,7,2);element.VerticalAlignment=VerticalAlignment.Center;line.Children.Add(element);
        }
        Add(line);
        var bottom=new DockPanel{LastChildFill=false,Margin=new(0,6,0,0)};
        var cancel=new Button{Content="取消",Padding=new(10,5,10,5),IsCancel=true,Margin=new(0,0,8,0)};
        var ok=new Button{Name="ApplyPartTails",Content="应用设置",Padding=new(12,5,12,5)};
        CreatorVisual.SetAction(ok,true);
        foreach(var button in new[]{remove,ok,cancel}){
            DockPanel.SetDock(button,button==remove?Dock.Left:Dock.Right);
            bottom.Children.Add(button);
        }
        Add(bottom,Dock.Bottom);
        notice.Name="IndividualTailNotice";notice.TextWrapping=TextWrapping.Wrap;Add(notice,Dock.Bottom);
        rows.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        ScrollViewer.SetHorizontalScrollBarVisibility(rows,ScrollBarVisibility.Disabled);Add(rows);
        kind.SelectionChanged+=(_,_)=>change.Content=kind.SelectedIndex==4?"选视频并添加…":"添加或更新";
        rows.SelectionChanged+=(_,_)=>{
            remove.IsEnabled=rows.SelectedItem!=null;
            if(rows.SelectedItem is not ListBoxItem{Tag:EpisodePartTail item})return;
            number.Text=item.Number.ToString(CultureInfo.InvariantCulture);
            kind.SelectedIndex=item.NoTail?0:item.TailFile!=null?4:(int)item.Tail+1;
        };
        change.Click+=(_,_)=>{
            if(!int.TryParse(number.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var part)||part is <1 or >10000){
                notice.Text="请输入 1 至 10000 之间的 P 序号。";return;
            }
            int choice=kind.SelectedIndex;
            string? file=null;
            if(choice==4){
                var picker=new OpenFileDialog{Title=$"给 P{part} 选择片尾",Filter="本机视频 (*.mp4, *.mkv)|*.mp4;*.mkv",
                    AddToRecent=false,DereferenceLinks=false,CheckFileExists=true};
                if(picker.ShowDialog(this)!=true)return;
                file=picker.FileName;
            }
            var entry=new EpisodePartTail(part,choice is >=1 and <=3?(AutoTailKind)(choice-1):AutoTailKind.Quick,choice==0,file);
            try{new EpisodeSplit(5,AutoTailKind.Quick){PartTails=[entry]}.Validate();}
            catch(InvalidDataException error){notice.Text=error.Message;return;}
            edits[part]=entry;Refresh(part);
        };
        remove.Click+=(_,_)=>{
            if(rows.SelectedItem is ListBoxItem{Tag:EpisodePartTail entry})edits.Remove(entry.Number);
            Refresh();
        };
        ok.Click+=(_,_)=>DialogResult=true;
        Refresh();
    }

    void Refresh(int part=0){
        rows.Items.Clear();
        foreach(var entry in edits.Values){
            var row=new ListBoxItem{Tag=entry,Content=new TextBlock{Text=EpisodeSplitEditor.EndingLabel(entry),
                TextTrimming=TextTrimming.CharacterEllipsis,Margin=new(4,5,4,5)},ToolTip=entry.TailFile??EpisodeSplitEditor.EndingLabel(entry)};
            rows.Items.Add(row);
            if(part==entry.Number){rows.SelectedItem=row;rows.ScrollIntoView(row);}
        }
        notice.Text=edits.Count==0?"当前所有 P 都使用默认片尾。":$"已单独设置 {edits.Count} 个 P。选中一行可修改或恢复默认。";
    }
}
