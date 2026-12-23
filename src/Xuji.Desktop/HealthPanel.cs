using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;
public partial class MainWindow {
    void InspectInstallation(object sender,RoutedEventArgs e)=>new InstallAuditWindow{Owner=this}.ShowDialog();
    void DiagnoseMedia(object sender,RoutedEventArgs e)=>new ToolCheckWindow{Owner=this}.ShowDialog();
    string? referenceRoot;
    int healthRequest;
    bool healthStyled;
    internal static List<HealthItem> CheckWorkspace(string? legacy,string? encoder){
        var rows=EnvironmentCheck.Read(legacy,encoder,RuntimePaths.Data);
        // Keep optional script-era checks with the explicit legacy directory.
        if(string.IsNullOrWhiteSpace(legacy))rows.RemoveAll(r=>r.Name is "旧根目录" or "Node");
        rows=rows.Select(r=>r.Name=="数据盘"?r with{Name="资料库盘",Action="本地账号设置、任务记录与回执"}:r).ToList();
        try{
            var folders=MediaLibraryPaths.Normalize(MediaLibraryPaths.ReadForEdit());
            HealthItem Folder(string name,string path,string usage){
                try{
                    var disk=new DriveInfo(Path.GetPathRoot(path)!);
                    bool exists=Directory.Exists(path);
                    return new(name,exists,path,$"{usage} · 可用 {disk.AvailableFreeSpace/1073741824d:N1} GiB"+
                        (exists?"":" · 目录尚未创建"));
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException){
                    return new(name,false,path,"无法读取磁盘容量，请检查目录和权限");
                }
            }
            rows.Insert(0,Folder("出片目录",folders.Output,"成片与工作副本"));
            rows.Insert(0,Folder("原片目录",folders.Download,"按番名保存原片"));
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException){
            rows.Insert(0,new("媒体目录",false,e.Message,"检查出片盘及下载与出片目录设置"));
        }
        return rows;
    }
    void CheckLegacy(object sender,RoutedEventArgs e){
        var dialog=new OpenFolderDialog{Title="选择旧系统工具根目录（只读目录结构）"};
        if(dialog.ShowDialog(this)==true){referenceRoot=dialog.FolderName;InspectTools(sender,e);}
    }
    string? PickEncoder(){
        var dialog=new OpenFileDialog{Title="请选择可信的本机 ffmpeg.exe（同目录需有 ffprobe.exe）",Filter="FFmpeg|ffmpeg.exe"};
        if(dialog.ShowDialog(this)!=true)return null;
        using var s=new Store(RuntimePaths.Database);s.ConfigureEncoder(dialog.FileName);return dialog.FileName;
    }
    void SetTools(object sender,RoutedEventArgs e){
        try{if(PickEncoder()!=null){HealthEncoder.RefreshPairs();InspectTools(sender,e);}}catch(Exception ex){HealthSummary.Text=ex.Message;}
    }
    void ClearTools(object sender,RoutedEventArgs e){
        try{using var s=new Store(RuntimePaths.Database);s.ConfigureEncoder(null);HealthEncoder.RefreshPairs();InspectTools(sender,e);}catch(Exception ex){HealthSummary.Text=ex.Message;}
    }
    async void InspectTools(object sender,RoutedEventArgs e){
        int request=++healthRequest;
        try{
            if(!healthStyled){
                healthStyled=true;
                HealthRows.RowHeight=double.NaN;
                HealthRows.HeadersVisibility=DataGridHeadersVisibility.Column;
                HealthRows.SelectionMode=DataGridSelectionMode.Single;
                HealthRows.MinColumnWidth=66;
                var props=new[]{"Name","Status","Detail","Action"};
                for(int i=0;i<HealthRows.Columns.Count&&i<props.Length;i++)
                    if(HealthRows.Columns[i] is DataGridTextColumn column){
                        column.ElementStyle=MediaSurface.Cell(props[i],true);
                        column.Width=i switch{0=>new DataGridLength(112),1=>new DataGridLength(84),
                            _=>new DataGridLength(i==2?1.2:1,DataGridLengthUnitType.Star)};
                    }
                HealthSummary.Foreground=MediaSurface.Muted;
            }
            var root=referenceRoot;
            HealthSummary.Text="正在只读检查…";
            var result=await Task.Run(()=>{
                using var s=new Store(RuntimePaths.Database);
                var encoder=s.ConfiguredEncoder();
                return (Rows:CheckWorkspace(root,encoder),Configured:encoder!=null,Valid:encoder!=null&&EnvironmentCheck.Pair(encoder));
            });
            if(request!=healthRequest||exiting)return;
            HealthRows.ItemsSource=result.Rows;
            HealthSummary.Text=(result.Valid?"已定位指定的 FFmpeg 和 ffprobe。":result.Configured?
                "已保存的工具路径不可用，请重新指定 FFmpeg。":"请指定 FFmpeg，自动发现的工具不会直接启用。")+
                "本次只读检查不启动外部工具或访问账号。";
        }catch(Exception ex){if(request==healthRequest){HealthRows.ItemsSource=null;HealthSummary.Text=ex.Message;}}
    }
}
