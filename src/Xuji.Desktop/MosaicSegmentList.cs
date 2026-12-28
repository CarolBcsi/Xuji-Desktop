using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Xuji.Desktop;

internal sealed class MosaicSegmentList:StackPanel {
    internal MosaicSegmentList(MosaicTimeIndex index,Action<double> play){
        static Button ButtonFor(string id,string text){
            var button=new Button{Name=id,Content=text,Padding=new(5,4,5,4),Margin=new(1,2,1,2),MinHeight=30};
            AutomationProperties.SetAutomationId(button,id);
            AutomationProperties.SetName(button,text);
            return button;
        }
        var covered=ButtonFor("MosaicMasked","已遮挡 "+index.Masked.Length);
        var possible=ButtonFor("MosaicPossibleMisses","疑似漏遮 "+index.PossibleMisses.Length);
        var faces=ButtonFor("MosaicFaceContacts","人脸附近待核 "+(index.FaceContacts?.Length??0));
        var previous=ButtonFor("MosaicPreviousSegment","上一段");
        var next=ButtonFor("MosaicNextSegment","下一段");
        var replay=ButtonFor("MosaicPlaySegment","播放");
        var count=CreatorVisual.Text("");
        count.Name="MosaicSegmentCount";
        var list=new ComboBox{Name="MosaicSegmentPicker",DisplayMemberPath=nameof(MosaicSpan.Label),
            Margin=new(0,4,0,3),MaxDropDownHeight=280,FontSize=12,MaxWidth=228,HorizontalAlignment=HorizontalAlignment.Stretch};
        AutomationProperties.SetName(list,"按片段时间定位");
        AutomationProperties.SetAutomationId(list,list.Name);
        // Only the visible choices need visual containers, even on long episodes.
        VirtualizingPanel.SetIsVirtualizing(list,true);
        VirtualizingPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        list.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        ScrollViewer.SetCanContentScroll(list,true);
        var guide=CreatorVisual.Text("");
        guide.Name="MosaicSegmentGuide";
        var tabs=new Grid();
        tabs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(9,GridUnitType.Star)});
        tabs.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(11,GridUnitType.Star)});
        Grid.SetColumn(possible,1);tabs.Children.Add(covered);tabs.Children.Add(possible);
        Children.Add(tabs);
        if(index.FaceContacts!=null)Children.Add(faces);
        Children.Add(count);
        Children.Add(list);
        var location=CreatorVisual.Text("");
        location.Name="MosaicSegmentLocation";
        Children.Add(location);
        Children.Add(new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=3,Children={previous,replay,next}});
        Children.Add(guide);
        Children.Add(CreatorVisual.Text("时间按副本时长估算。选段后提前 1 秒播放。"));

        int mode=0;
        int[] selected=[0,0,0];
        bool switching=false;
        void UpdateSelection(){
            int i=list.SelectedIndex;
            count.Text=i<0?"当前没有定位记录":$"第 {i+1} / {list.Items.Count} 段";
            previous.IsEnabled=i>0;
            next.IsEnabled=i>=0&&i+1<list.Items.Count;
            replay.IsEnabled=list.IsEnabled=i>=0;
            location.Text=list.SelectedItem is MosaicSpan part?part.Location:"";
        }
        void Play(){
            if(list.SelectedItem is MosaicSpan segment)play(Math.Max(0,segment.Start-1));
        }
        void Show(int category){
            switching=true;
            mode=category;
            CreatorVisual.SetAction(covered,mode==0);
            CreatorVisual.SetAction(possible,mode==1);
            CreatorVisual.SetAction(faces,mode==2);
            list.ItemsSource=mode switch{0=>index.Masked,1=>index.PossibleMisses,_=>index.FaceContacts};
            list.SelectedIndex=list.Items.Count==0?-1:selected[mode];
            guide.Text=mode==2?"遮挡靠近人脸。请留意眼睛、嘴和下巴是否被误遮。":
                mode==0?"按连续遮挡帧分段，请核对位置和是否误遮。":
                "仅列出候选区域未完全被遮挡的线索。可能误判，未列出也可能有漏遮。";
            UpdateSelection();
            switching=false;
        }
        list.SelectionChanged+=(_,_)=>{
            if(switching||list.SelectedIndex<0)return;
            selected[mode]=list.SelectedIndex;
            UpdateSelection();
            Play();
        };
        previous.Click+=(_,_)=>{if(previous.IsEnabled)list.SelectedIndex--;};
        next.Click+=(_,_)=>{if(next.IsEnabled)list.SelectedIndex++;};
        replay.Click+=(_,_)=>Play();
        covered.Click+=(_,_)=>Show(0);
        possible.Click+=(_,_)=>Show(1);
        faces.Click+=(_,_)=>Show(2);
        Show(0);
    }
}
