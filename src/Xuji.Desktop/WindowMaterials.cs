using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Xuji.Desktop;

// Let the desktop compositor provide the backdrop. Do not sample, blur, or retain
// desktop pixels. An ordinary opaque WPF surface remains on unsupported systems.
internal static class WindowMaterials {
    const int SystemBackdropType=38;
    [StructLayout(LayoutKind.Sequential)]
    struct Margins { public int Left,Right,Top,Bottom; }
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(nint hwnd,ref Margins margins);
    [DllImport("dwmapi.dll")]
    static extern int DwmIsCompositionEnabled([MarshalAs(UnmanagedType.Bool)]out bool enabled);
    internal static bool SetMain(Window target,bool enabled){
        if(enabled&&Apply(target,false)!=null)return true;
        var hwnd=new WindowInteropHelper(target).Handle;
        if(hwnd==0)return false;
        if(OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)){
            try{
                int flat=1;
                DwmSetWindowAttribute(hwnd,SystemBackdropType,ref flat,sizeof(int));
                var margins=new Margins();
                DwmExtendFrameIntoClientArea(hwnd,ref margins);
            }catch(Exception ex)when(ex is DllNotFoundException or EntryPointNotFoundException or COMException){}
        }
        if(HwndSource.FromHwnd(hwnd)?.CompositionTarget is {} host)host.BackgroundColor=Colors.White;
        target.Background=Brushes.White;
        return false;
    }
    internal static Brush? Apply(Window target,bool transient){
        var hwnd=new WindowInteropHelper(target).Handle;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22621)||SystemParameters.HighContrast||
           SystemParameters.IsRemoteSession||target.AllowsTransparency||target.Opacity<1||
           hwnd==0)return null;
        if(HwndSource.FromHwnd(hwnd)?.CompositionTarget is not { } host)return null;
        try{
            if(DwmIsCompositionEnabled(out var enabled)!=0||!enabled)return null;
            var kind=transient?3:2;
            if(DwmSetWindowAttribute(hwnd,SystemBackdropType,ref kind,sizeof(int))!=0)return null;
            var margins=new Margins{Left=-1,Right=-1,Top=-1,Bottom=-1};
            if(DwmExtendFrameIntoClientArea(hwnd,ref margins)!=0){
                kind=1;DwmSetWindowAttribute(hwnd,SystemBackdropType,ref kind,sizeof(int));
                return null;
            }
            host.BackgroundColor=Colors.Transparent;
            target.Background=Brushes.Transparent;
            var tint=new SolidColorBrush(transient?Color.FromArgb(224,248,249,255):Color.FromArgb(164,243,246,255));
            tint.Freeze();
            return tint;
        }catch(Exception e)when(e is DllNotFoundException or EntryPointNotFoundException or COMException){
            return null;
        }
    }
}
