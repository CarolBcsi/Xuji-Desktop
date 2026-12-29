using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Xuji.Core;

namespace Xuji.Desktop;

// A local comparison of three independent title fields. No mutation,
// authorization decision or subtitle recognition uses this projection.
public sealed partial class NativeArchivePanel {
    readonly Button captions=new(){Name="OpenCaptionLabels",Content="字幕标注",Margin=new(5,0,0,0),
        ToolTip="对照合集总名、单集展示名和稿件标题中的简繁标注。仅检查文字。",IsEnabled=false};
    CreatorDirectory? captionDirectory;
    internal bool OpenCaptions(){
        if(captionDirectory==null||!live||data.Groups.Length==0||!captions.IsEnabled)return false;
        if(Content is CaptionOverview)return true;
        if(!ReferenceEquals(Content,listing))return false;
        var basis=captionDirectory;
        var snapshot=data;
        var previousFocus=Keyboard.FocusedElement;
        void Back(){
            if(Content is not CaptionOverview)return;
            Content=listing;
            if(previousFocus is UIElement {IsVisible:true} next&&IsAncestorOf(next))next.Focus();
            else captions.Focus();
        }
        bool LocateMember(NativeArchiveGroup group,NativeArchiveMember row){
            if(!ReferenceEquals(basis,captionDirectory)||!ReferenceEquals(snapshot,data)||!live||
                !group.Complete||row.Aid<=0||row.Bvid.Length==0||
                !NativeRepairPlan.CurrentTimestamp(basis.Captured,DateTimeOffset.UtcNow))return false;
            Back();
            Browse(true,text:row.Bvid);
            if(seasons.SelectedItem is NativeArchiveGroup match&&match.Id==group.Id&&
               members.SelectedItem is NativeArchiveMember selected&&selected.Aid==row.Aid&&selected.Bvid==row.Bvid){
                members.Focus();members.ScrollIntoView(selected);
                return true;
            }
            status.Text="目录有变化，请重新核对成员。";
            return false;
        }
        Content=new CaptionOverview(snapshot,basis.Captured,NativeRepairPlan.Complete(basis),Back,LocateMember);
        return true;
    }

    internal sealed class CaptionOverview:UserControl {
        sealed record ComparisonRow(NativeArchiveGroup Group,NativeArchiveMember Item,ArchiveCaptionComparison Labels){
            public bool Diff=>Labels.MemberConflict||Labels.CollectionConflict;
            public bool Unclear=>!Diff&&(Labels.Collection is "unknown" or "ambiguous"||
                Labels.Member is "unknown" or "ambiguous"||Labels.Archive is "unknown" or "ambiguous");
            public string ArchiveTitle=>Item.Title;
            public string ArchiveLabel=>Label(Labels.Archive);
            public string MemberLabel=>Label(Labels.Member);
            public string GroupLabel=>Label(Labels.Collection);
            public string Where=>Labels.MemberConflict?"单集与稿件":Labels.CollectionConflict?"总名与单集":
                Unclear?"标注待核":"未见冲突";
            public string State=>Item.Status;
            static string Label(string key)=>key switch{
                "simplified"=>"简中","traditional"=>"繁中","chinese"=>"中文","both_scripts"=>"简繁","bilingual"=>"双语",
                "ambiguous"=>"多种标注",_=>"未明确"};
            public bool Matches(string word)=>Group.Title.Contains(word,StringComparison.OrdinalIgnoreCase)||
                Item.Title.Contains(word,StringComparison.OrdinalIgnoreCase)||
                Item.MemberTitle?.Contains(word,StringComparison.OrdinalIgnoreCase)==true||
                Item.Bvid.Contains(word,StringComparison.OrdinalIgnoreCase)||Item.Aid.ToString()==word||
                ("av"+Item.Aid).Equals(word,StringComparison.OrdinalIgnoreCase)||Group.Id.ToString()==word;
        }
        readonly TextBox find=new(){Name="CaptionLabelSearch",Padding=new(6,4,6,4),MinWidth=80,MaxLength=256};
        readonly DataGrid results=Table(("稿件标题","ArchiveTitle",290),("稿件","ArchiveLabel",72),
            ("单集名","MemberLabel",76),("总名","GroupLabel",72),("对照结果","Where",112),("状态","State",90));
        readonly ComboBox scope=new(){Name="CaptionLabelFilter",MinWidth=140,Margin=new(0,0,6,0),Padding=new(6,4,6,4)};
        readonly TextBlock count=CreatorVisual.Text("");
        readonly TextBlock explanation=CreatorVisual.Text("",CreatorVisual.Accent,13,true);
        readonly TextBlock[] titles=[TitleLine(),TitleLine(),TitleLine()];
        readonly Button locate=new(){Name="LocateCaptionMember",Content="定位到合集",Padding=new(9,4,9,4),IsEnabled=false,
            ToolTip="在合集与成员中定位该稿件，不修改名称或顺序。"};
        readonly ComparisonRow[] rows;
        readonly bool verified;
        readonly DateTimeOffset captured;
        static TextBlock TitleLine()=>new(){TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,
            FontSize=13,Foreground=CreatorVisual.Ink,Margin=new(0,1,0,0)};
        internal CaptionOverview(NativeArchive source,DateTimeOffset captured,bool verified,Action back,
            Func<NativeArchiveGroup,NativeArchiveMember,bool> open){
            Name="CaptionComparison";
            this.verified=verified;
            this.captured=captured;
            rows=source.Groups.SelectMany(g=>g.Members.Select(m=>new ComparisonRow(g,m,
                ArchiveCaptionComparison.Create(verified?g.Title:null,verified?m.MemberTitle:null,verified?m.Title:null)))).ToArray();
            var close=Act("‹ 返回稿件与合集",back);close.Name="CaptionLabelsBack";close.Margin=new(0,0,9,0);
            var heading=CreatorVisual.Text("字幕标注核对",CreatorVisual.Ink,16,true);
            var header=new DockPanel{Children={close,locate,heading}};
            DockPanel.SetDock(locate,Dock.Right);
            var note=CreatorVisual.Text(verified?
                $"目录 {captured.ToLocalTime():MM-dd HH:mm}   ·   仅比较标题文字。实际字幕请看「广告与字幕检查」。":
                "目录过期或成员未核全。请返回并同步账号后再核对标注。");
            note.Margin=new(0,3,0,5);
            scope.ItemsSource=new[]{
                $"标注不同  {rows.Count(r=>r.Diff)}",$"总名与单集  {rows.Count(r=>r.Labels.CollectionConflict)}",
                $"单集与稿件  {rows.Count(r=>r.Labels.MemberConflict)}",$"标注待核  {rows.Count(r=>r.Unclear)}",
                $"全部成员  {rows.Length}"};
            scope.SelectedIndex=verified?0:4;
            count.VerticalAlignment=VerticalAlignment.Center;count.Margin=new(8,0,0,0);
            var filters=new DockPanel{Children={scope,count,CreatorVisual.Search(find,"搜索片名、合集或稿件编号…")}};
            DockPanel.SetDock(count,Dock.Right);
            var top=new StackPanel{Margin=new(0,0,0,5),Children={header,note,filters}};
            results.Name="CaptionLabelRows";
            results.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            CreatorTableLayout.Fit<ComparisonRow>(results,[(-1,0),(76,0),(76,0),(76,0),(111,0),(94,812)]);
            AutomationProperties.SetName(results,"稿件、单集展示名与合集总名的字幕标注");
            AutomationProperties.SetName(scope,"按字幕标注差异位置筛选");
            var compare=new StackPanel{Children={explanation}};
            string[] labels=["稿件标题","单集展示名","合集总名"];
            for(int i=0;i<titles.Length;i++){
                var prefix=CreatorVisual.Text(labels[i],CreatorVisual.Muted);
                prefix.Width=82;
                compare.Children.Add(new DockPanel{Children={prefix,titles[i]}});
            }
            var foot=CreatorVisual.Card(compare,7,CreatorVisual.Surface);
            foot.Margin=new(0,5,0,0);
            var area=new DockPanel{Margin=new(6)};
            DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(foot,Dock.Bottom);
            area.Children.Add(top);area.Children.Add(foot);
            area.Children.Add(CreatorVisual.Table(results,"当前筛选下没有匹配的标注。"));
            Content=area;
            scope.SelectionChanged+=(_,_)=>Apply();
            find.TextChanged+=(_,_)=>Apply();
            results.SelectionChanged+=(_,_)=>ShowDetails();
            locate.Click+=(_,_)=>{
                if(results.SelectedItem is ComparisonRow row&&!open(row.Group,row.Item)){
                    locate.IsEnabled=false;explanation.Text="目录已更新或过期，请重新核对。";
                }
            };
            PreviewKeyDown+=(_,e)=>{
                if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control){
                    find.Focus();find.SelectAll();e.Handled=true;
                }else if(e.Key==Key.Escape&&!scope.IsDropDownOpen){
                    if(find.Text.Length>0)find.Clear();else back();
                    e.Handled=true;
                }
            };
            Apply();
        }
        void Apply(){
            var terms=CreatorVisual.Terms(find.Text);
            bool Chosen(ComparisonRow r)=>scope.SelectedIndex switch{
                0=>r.Diff,1=>r.Labels.CollectionConflict,2=>r.Labels.MemberConflict,3=>r.Unclear,_=>true};
            var old=results.SelectedItem as ComparisonRow;
            var selected=rows.Where(r=>Chosen(r)&&terms.All(r.Matches)).ToArray();
            results.ItemsSource=selected;
            if(selected.Length>0){
                results.SelectedItem=old!=null&&selected.Contains(old)?old:selected[0];
                results.ScrollIntoView(results.SelectedItem);
            }
            count.Text=$"显示 {selected.Length}/{rows.Length}";
            ShowDetails();
        }
        void ShowDetails(){
            var row=results.SelectedItem as ComparisonRow;
            locate.IsEnabled=row is {Group.Complete:true,Item.Aid:>0,Item.Bvid.Length:>0}&&verified&&
                NativeRepairPlan.CurrentTimestamp(captured,DateTimeOffset.UtcNow);
            string hint=row==null?"请选择一条记录。":row.Diff?row.Labels.Hint:
                row.Unclear?"标注不足或有歧义，不能确定简繁。":"没有发现明确相反的简繁标注。";
            explanation.Text=row==null?hint:$"{hint}  ·  合集第 {row.Item.Position} 项";
            var values=new[]{row?.Item.Title,row==null?null:row.Item.MemberTitle??"平台未返回可核实的展示名",row?.Group.Title};
            for(int i=0;i<titles.Length;i++)titles[i].Text=(string)(titles[i].ToolTip=values[i]??"—");
        }
    }
}
