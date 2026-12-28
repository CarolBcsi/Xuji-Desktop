using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;

namespace Xuji.Desktop;

public partial class MainWindow {
    void OpenMediaFolders(object sender,RoutedEventArgs args){
        try{
            using var db=new Store(RuntimePaths.Database);
            if(MediaFoldersWindow.Edit(this,db,Status)){
                if(ActiveKey=="剪辑与投稿工具")ShowMediaLocations();
                if(ActiveKey=="环境与路径")InspectTools(sender,args);
                if(ActiveKey=="实际逐集进度")LiveEpisodes.Refresh();
            }
        }catch(Exception ex){Status.Text="无法打开目录设置。"+ex.Message;}
    }
}

internal sealed class MediaFoldersWindow:Window {
    readonly TextBlock notice=new(){Name="FolderNotice",TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
    readonly Button save=new(){Name="SaveMediaFolders",Content="保存目录",IsDefault=true,Padding=new Thickness(18,7,18,7),
        Margin=new Thickness(12,0,0,0)};
    readonly TextBox download,output;
    readonly MediaFolders expected;
    readonly Store db;
    internal bool Saved{get;private set;}

    internal static bool Edit(Window owner,Store db,TextBlock status){
        var dialog=new MediaFoldersWindow(db){Owner=owner};
        dialog.ShowDialog();
        if(dialog.Saved){
            var folders=MediaLibraryPaths.Read();
            status.Text=$"目录已保存。下载　{folders.Download}　出片　{folders.Output}";
        }
        return dialog.Saved;
    }

    internal MediaFoldersWindow(Store store){
        db=store;
        expected=MediaLibraryPaths.ReadForEdit();
        bool stopped=db.Control().Intent=="stopped";
        Title="下载与出片目录";
        Width=700;Height=410;MinWidth=490;MinHeight=366;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        MediaSurface.Setup(this);
        var root=new DockPanel{Margin=new Thickness(14),MaxWidth=960,VerticalAlignment=VerticalAlignment.Center};
        var footer=new DockPanel{Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
        var cancel=new Button{Name="CancelMediaFolders",Content=stopped?"取消":"关闭",IsCancel=true,Padding=new Thickness(16,7,16,7),Margin=new Thickness(12,0,0,0)};
        cancel.Click+=(_,_)=>Close();
        save.Click+=(_,_)=>Save();
        MediaSurface.Highlight(save);
        save.VerticalAlignment=cancel.VerticalAlignment=VerticalAlignment.Center;
        DockPanel.SetDock(save,Dock.Right);footer.Children.Add(save);
        DockPanel.SetDock(cancel,Dock.Right);footer.Children.Add(cancel);
        footer.Children.Add(MediaSurface.Notice(notice,58));
        AutomationProperties.SetLiveSetting(notice,AutomationLiveSetting.Polite);
        var body=new StackPanel();
        root.Children.Add(MediaSurface.Card(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}));
        body.Children.Add(MediaSurface.Heading("媒体保存位置","\uE8E5"));
        body.Children.Add(new TextBlock{Text="请选择 C 盘外两个独立的本机目录，不能相同或互相包含。",
            TextWrapping=TextWrapping.Wrap,Foreground=MediaSurface.Muted,FontSize=13});
        TextBox Row(string key,string label,string path){
            var box=new TextBox{Name=key+"Folder",Text=path,IsReadOnly=!stopped,Padding=new Thickness(8,7,8,7),
                TextWrapping=TextWrapping.Wrap,MaxLines=3,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalContentAlignment=VerticalAlignment.Center};
            box.SetBinding(ToolTipProperty,new System.Windows.Data.Binding("Text"){Source=box});
            AutomationProperties.SetName(box,label);
            body.Children.Add(new Label{Content=label,Target=box,FontWeight=FontWeights.SemiBold,Padding=new Thickness(0,10,0,5)});
            var row=new DockPanel();
            var browse=new Button{Name="Browse"+key,Content="选择…",IsEnabled=stopped,Padding=new Thickness(14,6,14,6),
                Margin=new Thickness(10,0,0,0),VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(browse,"选择"+label);
            browse.Click+=(_,_)=>Browse(box,label);
            DockPanel.SetDock(browse,Dock.Right);row.Children.Add(browse);row.Children.Add(box);
            body.Children.Add(row);
            return box;
        }
        download=Row("Download","下载目录",expected.Download);
        output=Row("Output","出片目录",expected.Output);
        body.Children.Add(new TextBlock{Text="保存时创建缺少的目录。工作副本和演练使用出片盘，已有文件保留在原处。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0),FontSize=13,Foreground=MediaSurface.Muted});
        Content=root;
        save.IsEnabled=false;
        if(!stopped){
            notice.Text="请先全部停止，再重新打开此窗口修改目录。";
            return;
        }
        void Changed(object sender,TextChangedEventArgs args){
            notice.Text="";
            save.IsEnabled=download.Text.Trim().Length>0&&output.Text.Trim().Length>0&&Value()!=expected;
        }
        download.TextChanged+=Changed;
        output.TextChanged+=Changed;
    }
    MediaFolders Value()=>new(download.Text.Trim(),output.Text.Trim());
    void Browse(TextBox box,string label){
        try{
            var picker=new OpenFolderDialog{Title="选择"+label,Multiselect=false,AddToRecent=false,DereferenceLinks=false};
            var current=box.Text.Trim();
            if(Path.IsPathFullyQualified(current)&&current.Length>=3&&char.IsAsciiLetter(current[0])&&current[1]==':'&&Directory.Exists(current))picker.InitialDirectory=current;
            if(picker.ShowDialog(this)==true)box.Text=picker.FolderName;
        }catch(Exception ex){Error(ex);}
    }
    void Save(){
        try{
            MediaLibraryPaths.Save(db,expected,Value());
            Saved=true;
            Close();
        }catch(Exception ex){Error(ex);}
    }
    void Error(Exception ex){
        notice.Foreground=MediaSurface.Danger;
        notice.Text=ex.Message;
    }
}
