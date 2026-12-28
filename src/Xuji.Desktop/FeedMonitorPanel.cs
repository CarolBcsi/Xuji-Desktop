using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using Xuji.Core;
namespace Xuji.Desktop;

public sealed class FeedMonitorPanel : UserControl {
    readonly TextBox source=new(){Name="FeedSource",Width=124,MaxLength=64,ToolTip="同一站点或订阅请固定使用同一来源代号"};
    readonly TextBox show=new(){Name="FeedShow",Width=124,MaxLength=64,ToolTip="详情页使用原站番剧 ID；订阅使用你指定的稳定番剧 ID"};
    readonly TextBox season=new(){Name="FeedSeason",Width=52,MaxLength=4,Text="1"};
    readonly CheckBox consent=new(){Name="FeedAuthorized",Content="我有权使用本次订阅中的 MP4 附件，允许保存直接链接",Margin=new Thickness(0,4,0,8)};
    readonly Button import=new(){Name="FeedImport",Content="导入本机快照",Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(8,127,115))};
    readonly Button refresh=new(){Name="FeedRefresh",Content="刷新观察列表"};
    readonly Button cancel=new(){Name="FeedCancel",Content="取消读取",IsEnabled=false};
    readonly TextBlock status=new(){Name="FeedStatus",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,10)};
    readonly DataGrid table=new(){Name="FeedRows",AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,
        HeadersVisibility=DataGridHeadersVisibility.Column,MinHeight=90,Background=Brushes.White};
    CancellationTokenSource? running;
    WorkNames works=WorkNames.Empty;
    Dictionary<string,string> providers=[];

    public FeedMonitorPanel(){
        NameScope.SetNameScope(this,new NameScope());
        foreach(var e in new FrameworkElement[]{source,show,season,consent,import,refresh,cancel,status,table})RegisterName(e.Name,e);
        var root=new DockPanel{Margin=new Thickness(13)};
        var top=new StackPanel();
        top.Children.Add(new TextBlock{Text="本机快照 · 未联网",FontSize=18,FontWeight=FontWeights.SemiBold});
        top.Children.Add(new TextBlock{Text="选择单番 HTML 详情页或 RSS / Atom 文件。记录已见集号，不推断缺集，不更改番库权限，不下载。来源代号仅限英文字母、数字、短横线和下划线，番剧 ID 仅限英文字母和数字。",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,10)});
        var fields=new WrapPanel();
        foreach(var (name,box) in new[]{("来源代号",source),("番剧 ID",show),("季号",season)}){
            fields.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,7,3)});
            box.Margin=new Thickness(0,0,14,3);fields.Children.Add(box);
            box.TextChanged+=(_,_)=>consent.IsChecked=false;
        }
        top.Children.Add(fields);top.Children.Add(consent);
        var actions=new WrapPanel();
        var pauses=new Button{Name="FeedPauses",Content="分站暂停与复核"};
        RegisterName(pauses.Name,pauses);
        pauses.Click+=(_,_)=>new FeedPauseWindow{Owner=Window.GetWindow(this)}.ShowDialog();
        var multi=new Button{Name="MultiSource",Content="多源追番"};
        RegisterName(multi.Name,multi);
        multi.Click+=async (_,_)=>{
            if(running!=null)return;
            if(Window.GetWindow(this) is MainWindow main){main.ShowSources();return;}
            new MultiSourceWindow{Owner=Window.GetWindow(this)}.ShowDialog();
            await Read(null);
        };
        foreach(var button in new[]{multi,import,refresh,cancel,pauses}){button.Margin=new Thickness(0,0,8,2);actions.Children.Add(button);}
        top.Children.Add(actions);top.Children.Add(status);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        // Imported IDs may be site-specific. Show an exact library lookup
        // alongside the original item title, never replace the feed's key.
        foreach(var (name,key,width) in new[]{("番库对应","Show",170),("季","Season",46),("集","Episode",53),("条目标题","Title",0),
            ("来源","Source",125),("首次观察","LocalTime",162),("媒体来源","Media",128)}){
            var binding=new Binding(key){Mode=BindingMode.OneWay};
            if(name=="番库对应")binding.Converter=new SourceUi.Display<string>(id=>works.ForShow(id));
            if(name=="来源")binding.Converter=new SourceUi.Display<string>(id=>SourceWorkspace.Friendly(providers.GetValueOrDefault(id,id)));
            var style=SourceUi.ReadableCell();
            if(name is "番库对应" or "条目标题"){
                style.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));
                style.Setters.Add(new Setter(MaxHeightProperty,62d));
            }
            table.Columns.Add(new DataGridTextColumn{Header=name,Binding=binding,ElementStyle=style,
                MinWidth=width==0?120:width,Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width)});
        }
        // Technical identities remain inspectable without two repetitive
        // columns. A narrow view keeps the work, episode, title and provider.
        table.RowStyle=new Style(typeof(DataGridRow),TryFindResource(typeof(DataGridRow)) as Style){
            Setters={new Setter(ToolTipProperty,new Binding{Converter=new SourceUi.Display<FeedEntry>(r=>
                $"{r.LocalTime}　{r.Media}　来源代号 {r.Source}　番剧编号 {r.Show}")})}};
        table.SizeChanged+=(_,e)=>{
            if(!e.WidthChanged)return;
            var width=e.NewSize.Width;
            table.Columns[5].Visibility=width>=800?Visibility.Visible:Visibility.Collapsed;
            table.Columns[6].Visibility=width>=975?Visibility.Visible:Visibility.Collapsed;
            double text=width-25-46-53-125-(width>=800?162:0)-(width>=975?128:0);
            double name=Math.Clamp(text*.59,170,420);
            table.Columns[0].Width=name;
            table.Columns[3].Width=Math.Max(120,text-name);
        };
        root.Children.Add(table);Content=root;
        Loaded+=async (_,_)=>await Read(null);
        Unloaded+=(_,_)=>{running?.Cancel();consent.IsChecked=false;};
        cancel.Click+=(_,_)=>running?.Cancel();
        refresh.Click+=async (_,_)=>await Read(null);
        import.Click+=async (_,_)=>{
            if(!int.TryParse(season.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n is <1 or >9999||
                source.Text.Length==0||show.Text.Length==0||!source.Text.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-')||
                !show.Text.All(char.IsAsciiLetterOrDigit)){
                status.Text="请填写有效来源、番剧 ID 和季号（1–9999）。";return;
            }
            var picker=new OpenFileDialog{Title="选择本机 HTML 或 XML 订阅快照",Filter="本机快照|*.html;*.htm;*.xml;*.rss;*.atom",
                AddToRecent=false,CheckFileExists=false,CheckPathExists=false,DereferenceLinks=false};
            if(picker.ShowDialog()==true)await Read(picker.FileName,n);
        };
    }
    internal static string ReadLocal(string file,bool allowJson=false){
        var path=Path.GetFullPath(file);
        if(path.StartsWith(@"\\")||new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable)||
            Path.GetExtension(path).ToLowerInvariant() is not (".html" or ".htm" or ".rss" or ".atom" or ".xml")&&!(allowJson&&Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("仅接受本机 HTML、XML、RSS 或 Atom 文件。");
        var chain=new Stack<string>();
        for(var p=path;!string.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))chain.Push(p);
        foreach(var part in chain)
            if(File.GetAttributes(part).HasFlag(FileAttributes.ReparsePoint))throw new IOException("不读取链接或重解析路径。");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>4*1024*1024)throw new InvalidDataException("文件超过 4 MiB，请选择较小的快照。");
        using var reader=new StreamReader(stream,new UTF8Encoding(false,true),true);
        return reader.ReadToEnd();
    }
    async Task Read(string? path,int n=1){
        if(running!=null)return;
        using var cts=MediaWorkScope.Link();running=cts;
        string label=source.Text,id=show.Text;
        bool authorized=consent.IsChecked==true;
        if(path!=null)consent.IsChecked=false;
        source.IsEnabled=show.IsEnabled=season.IsEnabled=consent.IsEnabled=import.IsEnabled=refresh.IsEnabled=false;
        cancel.IsEnabled=true;status.Text="正在读取本机记录…";
        try{
            var (result,rows,names,sources)=await Task.Run(()=>{
                using var db=new Store(RuntimePaths.Database);
                var report=path==null?null:db.ImportFeedSnapshot(label,id,n,ReadLocal(path),authorized,cts.Token);
                var entries=db.FeedObservations();
                return (report,entries,entries.Count==0?WorkNames.Empty:WorkNames.Read(db),
                    entries.Count==0?new Dictionary<string,string>():db.SourceProviders().ToDictionary(p=>p.Id,p=>p.Name));
            },cts.Token);
            works=names;providers=sources;
            table.ItemsSource=rows;
            var total=rows.Count==0?"暂无观察记录。":$"本机累计 {rows.Count} 条。";
            if(result==null){status.Text=total+" 此操作只刷新本机记录。";return;}
            var outcome=result.Status switch{"ok"=>"已读取","blocked"=>"已中断","partial"=>"部分记录",_=>"未采纳"};
            status.Text=$"{outcome} · 新增 {result.Added} 集。{result.Reason} {total}";
        }catch(OperationCanceledException){status.Text="已取消读取。";}
        catch(Exception ex){status.Text="读取失败："+ex.Message;}
        finally{
            running=null;cancel.IsEnabled=false;
            source.IsEnabled=show.IsEnabled=season.IsEnabled=consent.IsEnabled=import.IsEnabled=refresh.IsEnabled=true;
        }
    }
}
