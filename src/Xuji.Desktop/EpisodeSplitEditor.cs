using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

// The editor only captures a recipe. The worker resolves and verifies the original video.
internal sealed class EpisodeSplitEditor:WrapPanel {
    internal const string ReturnRule="正常公开的稿件保持原样。允许重投时，本稿通过后再退回，不加片尾另投。首审退回按短片尾、加长、最长逐档处理。";
    internal const string SeriesRule="分 P 默认不加片尾。"+ReturnRule+"最长档再退，曾公开的从基础档重试，未公开过的本集停投。";
    internal const string TrialRule="本次停投恢复的单集分 P 只试投一次，不自动加长片尾。";
    const int NoTail=3,CustomTail=4;
    readonly ComboBox mode=new(){ItemsSource=new[]{"按原流程恢复","拆成多 P"},SelectedIndex=0,Width=117};
    readonly TextBox minutes=Number("5",45,"每段原片的分钟数。分、秒合计 1 秒至 120 分钟，不含片尾。");
    readonly TextBox seconds=Number("0",36,"在分钟数上再加 0 至 59 秒。");
    readonly TextBox jitter=Number("0",46,"每段时长可上下浮动的秒数。填 0 表示固定时长，末段可能较短。");
    readonly ComboBox tail=new(){ItemsSource=new[]{"快速","第一档","第二档","不拼接","自选视频"},SelectedIndex=0,Width=94,
        ToolTip="可使用已配置的拼接素材、为这次分段单独选片尾，或直接保留每段正片。"};
    readonly Button pickTail=new(){Content="选择视频…",Padding=new(6,3,6,3),Margin=new(4,0,0,0)};
    readonly WrapPanel details=new();
    readonly Button endings=new(){Content="逐 P 设置…",Padding=new(6,3,6,3),Margin=new(0,1,4,1),
        ToolTip="逐个指定片尾视频。没有单独设置的 P 继续使用默认片尾。"};
    EpisodePartTail[] overrides=[];
    string? tailFile;
    readonly bool optional;
    internal event Action? Changed;

    static TextBox Number(string value,double width,string label)=>new(){
        Text=value,Width=width,Padding=new(4,4,4,4),TextAlignment=TextAlignment.Center,ToolTip=label};
    static StackPanel Group(params UIElement[] controls){
        var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,1,5,1)};
        foreach(var control in controls)row.Children.Add(control);
        return row;
    }
    internal EpisodeSplitEditor(string prefix,bool optional){
        this.optional=optional;
        mode.Name=prefix+"Mode";minutes.Name=prefix+"Minutes";tail.Name=prefix+"Tail";
        seconds.Name=prefix+"Seconds";jitter.Name=prefix+"JitterSeconds";pickTail.Name=prefix+"PickTail";
        AutomationProperties.SetName(mode,"恢复方式");
        AutomationProperties.SetName(minutes,"每段原片分钟数，0 至 120");
        AutomationProperties.SetName(seconds,"每段原片附加秒数，0 至 59");
        AutomationProperties.SetName(jitter,"每段上下浮动秒数，0 为固定长度");
        AutomationProperties.SetName(tail,"每段片尾");
        if(optional){
            mode.Margin=new(0,0,5,0);Children.Add(mode);
            mode.SelectionChanged+=(_,_)=>{UpdateMode();Changed?.Invoke();};
        }
        details.Children.Add(Group(CreatorVisual.Text("每段 "),minutes,CreatorVisual.Text(" 分 "),seconds,CreatorVisual.Text(" 秒")));
        details.Children.Add(Group(CreatorVisual.Text("浮动 ±"),jitter,CreatorVisual.Text(" 秒")));
        details.Children.Add(Group(CreatorVisual.Text("片尾 "),tail,pickTail));
        endings.Name=prefix+"PartTails";
        endings.Click+=(_,_)=>{
            var editor=new PartTailWindow(overrides){Owner=Window.GetWindow(this)};
            if(editor.ShowDialog()==true)SetEndings(editor.Plan);
        };
        details.Children.Add(endings);
        Children.Add(details);
        foreach(var input in new[]{minutes,seconds,jitter})input.TextChanged+=(_,_)=>Changed?.Invoke();
        tail.SelectionChanged+=(_,_)=>{UpdateMode();Changed?.Invoke();};
        pickTail.Click+=(_,_)=>{
            var picker=new OpenFileDialog{Title="选择每段拼接的片尾视频",Filter="本机视频 (*.mp4, *.mkv)|*.mp4;*.mkv",
                CheckFileExists=true,AddToRecent=false,DereferenceLinks=false};
            if(picker.ShowDialog(Window.GetWindow(this))==true)SetTailFile(picker.FileName);
        };
        UpdateMode();
    }
    void UpdateMode(){
        details.Visibility=optional&&mode.SelectedIndex==0?Visibility.Collapsed:Visibility.Visible;
        pickTail.Visibility=tail.SelectedIndex==CustomTail?Visibility.Visible:Visibility.Collapsed;
    }
    internal void SetTailFile(string? path){
        tailFile=path;
        pickTail.ToolTip=path;
        pickTail.Content=path==null?"选择视频…":"更换视频…";
        Changed?.Invoke();
    }
    internal void SetEndings(EpisodePartTail[] plan){
        var copy=new EpisodeSplit(5,AutoTailKind.Quick){PartTails=plan};
        copy.Validate();
        overrides=copy.PartTails??[];
        endings.Content=overrides.Length==0?"逐 P 设置…":$"已单设 {overrides.Length} 个 P…";
        endings.ToolTip=overrides.Length==0?"逐个指定片尾视频。没有单独设置的 P 继续使用默认片尾。":
            string.Join("\n",overrides.Take(12).Select(EndingLabel))+(overrides.Length>12?"\n点击查看其余设置。":"");
        Changed?.Invoke();
    }
    internal static string EndingLabel(EpisodePartTail entry)=>
        $"P{entry.Number}  "+(entry.NoTail?"不拼接":entry.TailFile!=null?Path.GetFileName(entry.TailFile):
            entry.Tail switch{AutoTailKind.First=>"第一档片尾",AutoTailKind.Second=>"第二档片尾",_=>"快速片尾"});
    internal void Reset(){
        mode.SelectedIndex=0;minutes.Text="5";seconds.Text=jitter.Text="0";tail.SelectedIndex=0;
        if(tailFile!=null)SetTailFile(null);
        if(overrides.Length>0)SetEndings([]);
    }
    internal void LoadRecipe(EpisodeSplit recipe){
        recipe.Validate();
        minutes.Text=recipe.Minutes.ToString(CultureInfo.InvariantCulture);
        seconds.Text=recipe.Seconds.ToString(CultureInfo.InvariantCulture);
        jitter.Text=recipe.JitterSeconds.ToString(CultureInfo.InvariantCulture);
        SetTailFile(recipe.TailFile);
        SetEndings(recipe.PartTails??[]);
        tail.SelectedIndex=recipe.NoTail?NoTail:recipe.TailFile!=null?CustomTail:(int)recipe.Tail;
        if(optional)mode.SelectedIndex=1;
        UpdateMode();
    }
    internal bool TryRead(out EpisodeSplit? recipe,out string error){
        recipe=null;error="";
        if(optional&&mode.SelectedIndex==0)return true;
        static bool Parse(TextBox box,out int value)=>
            int.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out value);
        if(!Parse(minutes,out var m)||!Parse(seconds,out var s)||!Parse(jitter,out var j)){
            error="请用非负整数填写分、秒和浮动范围。时长固定时，浮动填 0。";return false;
        }
        int choice=tail.SelectedIndex;
        if(choice is <0 or >CustomTail){error="请选择片尾方式。";return false;}
        if(choice==CustomTail&&tailFile==null){error="请点击“选择视频…”指定 MP4 或 MKV 片尾。";return false;}
        var chosen=new EpisodeSplit(m,choice<NoTail?(AutoTailKind)choice:AutoTailKind.Quick){
            Seconds=s,JitterSeconds=j,NoTail=choice==NoTail,TailFile=choice==CustomTail?tailFile:null,PartTails=overrides};
        try{chosen.Validate();}
        catch(InvalidDataException ex){error=ex.Message;return false;}
        recipe=chosen;
        return true;
    }
    internal static string Describe(EpisodeSplit split,bool bySeries=false){
        static string Duration(int t)=>t<60?$"{t} 秒":t%60==0?$"{t/60} 分钟":$"{t/60} 分 {t%60} 秒";
        int t=split.TargetSeconds,j=split.JitterSeconds;
        var range=j==0?"":$" ±{j} 秒（{Duration(t-j)}至{Duration(t+j)}）";
        var preset=split.Tail switch{AutoTailKind.First=>"第一档",AutoTailKind.Second=>"第二档",_=>"快速"};
        var end=split.NoTail?"不拼接片尾":split.TailFile is {} path?$"每段拼接「{Path.GetFileName(path)}」":
            preset=="快速"?"每段拼快速片尾":$"不预拼快速版，每段拼{preset}片尾";
        if(split.PartTails is {Length:>0} perPart){
            end="默认"+end.Replace("每段","",StringComparison.Ordinal)+"。单独设置 "+
                string.Join("、",perPart.Take(4).Select(EndingLabel))+(perPart.Length>4?$" 等 {perPart.Length} 项":"");
        }
        return $"原片每段 {Duration(t)}{range}，末段可较短。{end}。"+(bySeries?"":"按顺序投为一条多 P 稿件。");
    }
}
