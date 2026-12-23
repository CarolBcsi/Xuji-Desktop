using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class RenderPreferencesPanel : UserControl {
    static readonly int[] presetFactors=[RenderPreferences.Default.Factor,29,30,31];
    static readonly Brush Accent=new SolidColorBrush(Color.FromRgb(81,88,214));
    static readonly Brush Muted=new SolidColorBrush(Color.FromRgb(88,105,130));
    readonly Expander options=new(){Name="RenderSettings",Header="出片设置 · 展开调整新任务",Margin=new Thickness(0,3,0,6)};
    readonly CheckBox fast=new(){Name="RenderPreferCopy",Content="优先流拷贝",VerticalAlignment=VerticalAlignment.Center,
        ToolTip="可直接复制正片时避免重编码。仅在实际编码时使用质量和速度设置。"};
    readonly ComboBox route=new(){Name="RenderRouteChoice",Width=215,ToolTip="仅影响新任务，不会启动队列。"};
    readonly ComboBox speed=new(){Name="RenderSpeedChoice",Width=122,
        ToolTip="仅 NVIDIA 编码时使用。P3 优先速度，P4 均衡，P5 更注重编码效率。"};
    readonly ComboBox cq=new(){Name="RenderCqChoice",Width=162,
        Items={"自动 CQ 24–26","固定 CQ 24","固定 CQ 25","固定 CQ 26","高级自定义"},
        ToolTip="数值越小，通常细节更多、体积更大。自动档依据素材选择 24 到 26。"};
    readonly TextBox factor=new(){Name="RenderFactor",Width=62,MaxLength=2,Padding=new Thickness(5,3,5,3),
        HorizontalAlignment=HorizontalAlignment.Left};
    readonly TextBlock quality=new(){Name="RenderQualityLabel",Foreground=Muted,FontSize=13};
    readonly TextBlock help=new(){TextWrapping=TextWrapping.Wrap,Foreground=Muted,FontSize=13,Margin=new Thickness(0,0,4,6)};
    readonly TextBlock status=new(){Name="RenderSettingsStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,0)};
    readonly Button save=new(){Name="SaveRenderPreferences",Content="保存出片设置",Padding=new Thickness(10,4,10,4)};
    readonly Button reset=new(){Name="ResetRenderPreferences",Content="填入默认值",Padding=new Thickness(10,4,10,4)};
    readonly FrameworkElement speedField,cqField,numberField;
    bool initialized,filling;
    RenderPreferences? applied;
    public RenderPreferencesPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var element in new FrameworkElement[]{options,fast,factor,quality,status,save,reset,route,speed,cq})
            RegisterName(element.Name,element);
        Foreground=new SolidColorBrush(Color.FromRgb(25,37,61));
        FontFamily=new FontFamily("Microsoft YaHei UI");FontSize=14;
        route.ItemsSource=Enum.GetValues<RenderRoute>().Select(x=>x.Label()).ToArray();
        speed.ItemsSource=Enum.GetValues<RenderSpeed>().Select(x=>x.Label()).ToArray();
        var content=new StackPanel{Margin=new Thickness(6,5,0,3)};
        var fields=new WrapPanel();
        FrameworkElement Add(string title,FrameworkElement input,TextBlock? caption=null){
            var label=caption??new TextBlock{Text=title,FontSize=13,Foreground=Muted};
            label.Margin=new Thickness(0,0,0,4);
            System.Windows.Automation.AutomationProperties.SetName(input,title);
            var field=new StackPanel{Margin=new Thickness(0,0,10,7),Children={label,input}};
            fields.Children.Add(field);
            return field;
        }
        Add("编码方式",route);
        speedField=Add("显卡速度",speed);
        cqField=Add("画质与体积",cq);
        numberField=Add("自定义质量参数",factor,quality);
        save.Foreground=Brushes.White;save.Background=save.BorderBrush=Accent;
        var actions=new WrapPanel();
        foreach(var e in new FrameworkElement[]{fast,save,reset}){
            e.Margin=new Thickness(0,0,10,4);e.VerticalAlignment=VerticalAlignment.Center;actions.Children.Add(e);
        }
        content.Children.Add(fields);content.Children.Add(help);content.Children.Add(actions);content.Children.Add(status);
        options.Content=content;Content=options;
        route.SelectionChanged+=(_,_)=>{if(!filling){SyncPreset();ShowQuality();}};
        speed.SelectionChanged+=(_,_)=>ShowDraft();
        fast.Checked+=(_,_)=>ShowDraft();
        fast.Unchecked+=(_,_)=>ShowDraft();
        cq.SelectionChanged+=(_,_)=>{
            if(filling)return;
            int index=cq.SelectedIndex;
            if(index>=0&&index<presetFactors.Length)factor.Text=presetFactors[index].ToString(CultureInfo.InvariantCulture);
            ShowQuality();
            if(index==presetFactors.Length){factor.Focus();factor.SelectAll();}
        };
        factor.TextChanged+=(_,_)=>{
            if(filling)return;
            // The advanced editor remains open while typing, even when its value
            // matches a preset. Programmatic edits still update the selector.
            if(cq.SelectedIndex!=presetFactors.Length)SyncPreset();
            ShowQuality();
        };
        Fill(RenderPreferences.Default);
        Loaded+=(_,_)=>{if(!initialized)LoadSettings();};
        options.Expanded+=(_,_)=>{if(!initialized)LoadSettings();};
        SizeChanged+=(_,_)=>{if(applied!=null)Header(applied);};
        save.Click+=(_,_)=>SaveSettings();
        reset.Click+=(_,_)=>{Fill(RenderPreferences.Default);Message("已填入默认值，点击保存后生效。");};
    }
    void Message(string text,bool failed=false){
        status.Foreground=failed?CreatorVisual.Danger:CreatorVisual.Success;
        status.Text=text;
    }
    bool ValidFactor(out int n)=>int.TryParse(factor.Text,NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n is >=1 and <=51;
    RenderPreferences Selection(int n){
        var selected=(RenderRoute)route.SelectedIndex;
        return new(fast.IsChecked==true,n){Route=selected,
            Speed=selected==RenderRoute.Nvenc?(RenderSpeed)speed.SelectedIndex:RenderSpeed.Balanced};
    }
    void ShowDraft(){
        if(filling||applied==null)return;
        Header(applied);
        bool pending=!ValidFactor(out var n)||Selection(n)!=applied;
        status.Foreground=Muted;
        status.Text=pending?"修改尚未保存，排队和重试任务不会改变。":"";
    }
    void SyncPreset(){
        int index=ValidFactor(out var n)?Array.IndexOf(presetFactors,n):-1;
        filling=true;
        try{cq.SelectedIndex=index>=0?index:presetFactors.Length;}
        finally{filling=false;}
    }
    void ShowQuality(){
        var selected=(RenderRoute)route.SelectedIndex;
        bool gpu=selected==RenderRoute.Nvenc;
        fast.IsEnabled=selected is RenderRoute.Standard or RenderRoute.Nvenc;
        speedField.Visibility=cqField.Visibility=gpu?Visibility.Visible:Visibility.Collapsed;
        numberField.Visibility=!gpu||cq.SelectedIndex==presetFactors.Length?Visibility.Visible:Visibility.Collapsed;
        quality.Text=!gpu?"CRF (1–51)":ValidFactor(out var n)?$"参数 ({RenderRoutes.NvencLabel(n)})":"参数 (1–51)";
        factor.ToolTip=gpu?"沿用旧版 1–51 参数。26 为自动，其余按参数减 5 换算 CQ，最低为 1。":"CRF 范围为 1 到 51。";
        help.Text=(selected switch{
            RenderRoute.Nvenc when cq.SelectedIndex==presetFactors.Length=>"自定义沿用旧版参数。26 为自动，其余按参数减 5 换算 CQ，最低为 1。",
            RenderRoute.Nvenc=>"流拷贝保留原画。重新编码时应用所选速度和画质，显卡不可用时暂停。",
            RenderRoute.Vulkan=>"Vulkan 仅加速解码，失败时改用软解。",
            RenderRoute.Resolve=>"Resolve 需逐条授权并打开指定空白工程，否则使用 FFmpeg。",
            _=>"流拷贝保留原画，重新编码时按所选 CRF 输出。"
        })+"全部停止后保存，仅影响新任务。";
        ShowDraft();
    }
    void Fill(RenderPreferences prefs){
        filling=true;
        try{
            route.SelectedIndex=(int)prefs.Route;speed.SelectedIndex=(int)prefs.Speed;
            fast.IsChecked=prefs.PreferCopy;factor.Text=prefs.Factor.ToString(CultureInfo.InvariantCulture);
        }finally{filling=false;}
        SyncPreset();ShowQuality();
    }
    void Header(RenderPreferences prefs){
        bool pending=!ValidFactor(out var n)||Selection(n)!=prefs;
        string title=pending?"出片设置 · 已保存":"出片设置";
        options.Header=ActualWidth is >0 and <490&&prefs.Route==RenderRoute.Nvenc
            ?$"{title} · NVENC · {RenderRoutes.NvencLabel(prefs.Factor)} · {prefs.Speed.Label()}"
            :title+" · "+prefs.Description();
    }
    void ShowCurrent(RenderPreferences prefs){
        Fill(prefs);
        applied=prefs;
        Header(prefs);
        save.IsEnabled=initialized=true;
    }
    void LoadSettings(){
        try{
            using var store=new Store(RuntimePaths.Database);
            ShowCurrent(store.GetRenderPreferences());
            Message("");
        }catch(Exception ex){
            options.Header="出片设置 · 读取失败，重新展开以重试";
            save.IsEnabled=false;
            Message(ex.Message,true);
        }
    }
    void SaveSettings(){
        if(!ValidFactor(out var n)){
            Message("请输入 1 到 51 的整数。",true);factor.Focus();factor.SelectAll();return;
        }
        try{
            using var store=new Store(RuntimePaths.Database);
            store.SetRenderPreferences(Selection(n));
            ShowCurrent(store.GetRenderPreferences());
            Message("已保存。排队中和重试的任务仍使用原设置。");
        }catch(Exception ex){Message(ex.Message,true);}
    }
}
