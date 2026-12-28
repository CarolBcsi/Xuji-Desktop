using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    // MessageBox is a native modal dialog. Never send keys to the active desktop.
    // Only the test window's owned dialog on this UI thread may receive a click.
    static class UntrackPrompt {
        [DllImport("user32.dll")] static extern nint GetWindow(nint window,uint command);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(nint window,StringBuilder name,int count);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint window,StringBuilder text,int count);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern nint FindWindowEx(nint parent,nint after,string type,string? name);
        [DllImport("user32.dll")] static extern nint GetDlgItem(nint window,int id);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll",ExactSpelling=true)] static extern bool PostMessageW(nint window,uint message,nint wParam,nint lParam);

        public static void Answer(Window owner,bool accept,Action change){
            var handle=new WindowInteropHelper(owner).Handle;
            var thread=GetWindowThreadProcessId(handle,out uint process);
            Check(thread!=0&&process==Environment.ProcessId&&RuntimePaths.TestDirectory is string root&&
                RuntimePaths.Database.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
                !RuntimePaths.IsInstalled&&!CreatorProfile.Exists,"仅操作本次模拟库窗口的确认框");
            using var finished=new ManualResetEventSlim();
            var clicked=Task.Run(()=>{
                var text=new StringBuilder(2048);
                string Read(nint window){GetWindowText(window,text,text.Capacity);return text.ToString();}
                while(!finished.Wait(25)){
                    const uint EnabledPopup=6,Owner=4,ButtonClick=0xf5;
                    var popup=GetWindow(handle,EnabledPopup);
                    if(popup==0||popup==handle||GetWindow(popup,Owner)!=handle||!IsWindowVisible(popup)||
                        GetWindowThreadProcessId(popup,out var pid)!=thread||pid!=process)continue;
                    GetClassName(popup,text,text.Capacity);
                    if(text.ToString()!="#32770")continue;
                    var body=new StringBuilder();
                    nint child=0;
                    while((child=FindWindowEx(popup,child,"Static",null))!=0)body.Append(Read(child));
                    string warning=body.ToString();
                    bool valid=Read(popup)=="关闭追踪并清理本地文件"&&warning.Contains("星港")&&
                        warning.Contains("永久删除")&&warning.Contains("仅想暂停下载");
                    // If the warning or title changes, cancel and fail the test.
                    var button=GetDlgItem(popup,valid&&accept?1:2);
                    if(button!=0&&PostMessageW(button,ButtonClick,0,0))return valid;
                }
                return false;
            });
            try{change();}
            finally{finished.Set();}
            Check(clicked.GetAwaiter().GetResult(),accept?"点击清理警告的确定按钮":"点击清理警告的取消按钮");
        }
    }
}
