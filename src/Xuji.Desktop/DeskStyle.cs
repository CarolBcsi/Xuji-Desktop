using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using Xuji.Core;
namespace Xuji.Desktop;

internal sealed record DeskPalette(string Name,string Accent,string Ink,string Surface,string Active,string Canvas,string Glow){
    internal static readonly DeskPalette[] All=[
        new("鸢尾蓝","#5058D6","#3740A8","#EEF0FF","#DFE4FF","#F1F3FC","#777BF5"),
        new("松石绿","#08796C","#066459","#E3F6F0","#C6EEE3","#EFF7F5","#1AB8A5"),
        new("湖水蓝","#1468BC","#145899","#E6F3FF","#D1E9FF","#EFF6FC","#44A8F7"),
        new("桑葚紫","#8053B6","#693DA1","#F5EDFB","#EBDCFB","#F6F3FA","#B287E1"),
        new("石墨灰","#42556C","#2F435B","#EBF0F4","#DCE6EE","#F0F3F6","#7B92AA")
    ];
    internal static Color Parse(string value)=>(Color)ColorConverter.ConvertFromString(value);
    internal static SolidColorBrush Paint(string value,byte alpha=255){
        var color=Parse(value);color.A=alpha;
        var brush=new SolidColorBrush(color);brush.Freeze();return brush;
    }
}

public partial class MainWindow {
    DeskOptions desk=new();
    readonly List<string> history=[];
    int cursor=-1;
    bool stepping;
    bool material;
    static readonly string[] StartupKeys=["工作台","多源追番与自动下载","实际逐集进度","B站投稿与扫码登录","剪辑与投稿工具","运行记录","环境与路径","后台渲染"];
    static string PageName(string key)=>MenuPages.First(x=>x.Key==key).Label;
    static bool DeskError(Exception e)=>e is System.IO.IOException or System.IO.InvalidDataException or
        InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException;
    void LoadDesk(){
        try{
            using var db=new Store(RuntimePaths.Database);
            desk=db.DeskLayout();
            desk=desk with{
                Pinned=string.Join('|',desk.Pins.Where(k=>MenuPages.Any(p=>p.Key==k))),
                Startup=StartupKeys.Contains(desk.Startup)?desk.Startup:"工作台"
            };
        }catch(Exception ex)when(DeskError(ex)){desk=new();Status.Text="本次以默认外观打开，未覆盖原设置。";}
        if(desk.Startup!="工作台"&&Application.Current is App {OpenCreator:false,LocalStart:false}&&
                Environment.GetCommandLineArgs().Length==1){
            Loaded+=(_,_)=>{if(ActiveKey=="工作台")OpenPage(desk.Startup);};
        }
    }
    void OpenPage(string key){
        if(key=="多源追番与自动下载")ShowWatchLibrary();
        else NavigatePage(key);
    }
    void ApplyDesk(bool backdrop){
        var colors=DeskPalette.All[desk.Accent];
        if(backdrop)material=WindowMaterials.SetMain(this,!desk.Opaque);
        ShellRoot.Background=DeskPalette.Paint(colors.Canvas,material?(byte)167:(byte)255);
        ActivePage=DeskPalette.Paint(colors.Active);ActiveInk=DeskPalette.Paint(colors.Ink);
        Resources["Workspace.Teal"]=StartQueueButton.Background=DeskPalette.Paint(colors.Accent);
        Resources["Workspace.Hover"]=DeskPalette.Paint(colors.Surface);
        Resources["Workspace.Current"]=ActivePage;
        Resources["Workspace.Tone"]=ActiveInk;
        StartQueueButton.BorderBrush=StudioAccount.Foreground=ActiveInk;
        var logo=new LinearGradientBrush(DeskPalette.Parse(colors.Glow),DeskPalette.Parse(colors.Accent),48);
        logo.Freeze();BrandMark.Background=logo;
        Home.Configure(desk,colors);
        compactShell=null;
        FitShell();
        BuildMenu();
        UpdatePin();
        RevealDestination();
    }
    bool SaveDesk(DeskOptions value){
        try{
            using var db=new Store(RuntimePaths.Database);
            db.SaveDeskLayout(value);
        }catch(Exception ex)when(DeskError(ex)){
            MessageBox.Show(this,"外观未保存。"+ex.Message,"工作台设置",MessageBoxButton.OK,MessageBoxImage.Warning);
            return false;
        }
        var change=desk.Opaque!=value.Opaque;
        desk=value;
        ApplyDesk(change);
        return true;
    }
    void Appearance(object sender,RoutedEventArgs e){
        var dialog=new DeskStyleWindow(desk,StartupKeys.Select(key=>(key,PageName(key))).ToArray(),
            desk.Pins.Select(PageName).ToArray()){Owner=this};
        if(dialog.ShowDialog()==true&&SaveDesk(dialog.Result))
            Status.Text="外观与布局已保存。启动页面将在下次普通启动时打开。";
    }
    void UpdatePin(){
        bool pinned=desk.Pins.Contains(ActiveKey);
        PinPage.Content=pinned?"\uE735":"\uE734";
        PinPage.Foreground=pinned?ActiveInk:RailHint;
        string hint=pinned?"取消固定":"固定到常用";
        PinPage.ToolTip=hint+" · Ctrl+D";
        AutomationProperties.SetName(PinPage,hint);
    }
    void TogglePin(object sender,RoutedEventArgs e){
        var list=desk.Pins.ToList();
        var key=ActiveKey;
        bool remove=list.Remove(key);
        if(!remove){
            if(list.Count>=DeskOptions.MaxPins){Status.Text="最多固定 6 个页面。请先取消一个，或打开外观设置整理。";return;}
            list.Add(key);
        }
        if(SaveDesk(desk with{Pinned=string.Join('|',list)}))
            Status.Text=PageName(key)+(remove?"已取消固定。":"已固定，可按 Ctrl+"+list.Count+" 打开。");
    }
    void MarkVisit(){
        if(!stepping&&(cursor<0||history[cursor]!=ActiveKey)){
            if(cursor+1<history.Count)history.RemoveRange(cursor+1,history.Count-cursor-1);
            if(history.Count==32)history.RemoveAt(0);
            history.Add(ActiveKey);cursor=history.Count-1;
        }
        BackPage.IsEnabled=cursor>0;
        ForwardPage.IsEnabled=cursor<history.Count-1;
        UpdatePin();
    }
    void StepPage(int delta){
        int target=cursor+delta;
        if(target<0||target>=history.Count)return;
        stepping=true;
        try{cursor=target;NavigatePage(history[cursor]);}
        finally{stepping=false;}
    }
    void PreviousPage(object sender,RoutedEventArgs e)=>StepPage(-1);
    void NextPage(object sender,RoutedEventArgs e)=>StepPage(1);
    void DeskKeys(KeyEventArgs e){
        if(e.Handled)return;
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        if(Keyboard.Modifiers==ModifierKeys.Alt&&key is Key.Left or Key.Right){
            StepPage(key==Key.Left?-1:1);e.Handled=true;
        }else if(Keyboard.Modifiers==ModifierKeys.Control){
            if(key==Key.OemComma){e.Handled=true;Appearance(this,new());}
            else if(key==Key.D&&Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase){
                e.Handled=true;TogglePin(this,new());
            }else if(key is >=Key.D1 and <=Key.D6&&desk.Pins.ElementAtOrDefault(key-Key.D1) is {} selected){
                OpenPage(selected);e.Handled=true;
            }
        }
    }
}
