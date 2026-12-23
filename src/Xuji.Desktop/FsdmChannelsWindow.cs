using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class FsdmChannelsWindow:Window {
    public int Saved{get;private set;}
    public FsdmChannelsWindow(Store db,BangumiWatchRow[] rows){
        Title="番薯动漫 · 批量订阅";Width=790;Height=600;MinWidth=570;MinHeight=440;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var body=new DockPanel{Margin=new Thickness(18)};Content=body;
        var url=new TextBox{Padding=new Thickness(7),MaxLength=1900,Margin=new Thickness(0,10,0,4)};
        var preview=new Button{Content="核对所选名单",Padding=new Thickness(10,6,10,6),HorizontalAlignment=HorizontalAlignment.Left};
        var top=new StackPanel{Children={
            new TextBlock{Text="填入番薯动漫提供的 RSS / Atom 公开频道地址规则。把番剧编号替换为 {id}，不要填登录信息或播放地址。仅处理所选的已关联追踪条目。",TextWrapping=TextWrapping.Wrap},url,preview}};
        var list=new ListBox{Margin=new Thickness(0,10,0,10)};
        var export=new Button{Content="导出站点供片目录…",Padding=new Thickness(10,6,10,6),Margin=new Thickness(6,0,0,0),
            ToolTip="导出映射供站点部署，只含旧站编号、番名、季号与空的已发布集列表，不含登录数据。"};
        var useSite=new Button{Content="填入已部署的自有接口",Padding=export.Padding,Margin=export.Margin,
            ToolTip="仅限站点已部署 Xuji.SiteFeed 并启用 HTTPS 反代后使用，不代表在线可用。"};
        top.Children.Remove(preview);
        top.Children.Add(new WrapPanel{Children={preview,export,useSite}});
        var link=new CheckBox{Content="确认可用项的旧站编号、番名及季号，保存绑定并允许持续读取这些频道"};
        var media=new CheckBox{Content="同时允许同站 MP4 附件接收（仅对已开启下载的番剧）",Margin=new Thickness(0,7,0,5)};
        var notice=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,6)};
        var save=new Button{Content="保存可用项",IsEnabled=false,Padding=new Thickness(12,7,12,7),HorizontalAlignment=HorizontalAlignment.Right};
        var bottom=new StackPanel{Children={link,media,notice,save}};
        DockPanel.SetDock(top,Dock.Top);DockPanel.SetDock(bottom,Dock.Bottom);
        body.Children.Add(top);body.Children.Add(bottom);body.Children.Add(list);
        var approved=new List<FsdmFeedTarget>();
        void Reset(){
            approved.Clear();list.Items.Clear();link.IsChecked=media.IsChecked=false;
            save.IsEnabled=false;notice.Text="仅核对本机映射，不请求网络，不替换或恢复已有订阅。";
        }
        Reset();url.TextChanged+=(_,_)=>Reset();
        useSite.Click+=(_,_)=>{
            url.Text=OwnerChannel.Template;Reset();
            notice.Text="这是自有站点组件的约定路径，不是探测结果。仅在已部署并接入真实供片目录后订阅。";
        };
        export.Click+=(_,_)=>{
            try{
                var selected=new List<FsdmFeedTarget>();
                foreach(var row in rows){
                    try{selected.Add(db.FsdmSubscriptionTarget(row.Show,row.Subject));}
                    catch(InvalidOperationException){/* conflicts and paused rows remain out of the export */}
                }
                if(selected.Count==0){notice.Text="没有可精确对应的原站条目，未导出。";return;}
                var bodyText=OwnerChannel.Export(selected);
                var picker=new Microsoft.Win32.SaveFileDialog{FileName="xuji-series.json",Filter="站点目录|*.json",AddExtension=true};
                if(picker.ShowDialog(this)!=true)return;
                using(var file=new System.IO.FileStream(picker.FileName,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write))
                    file.Write(System.Text.Encoding.UTF8.GetBytes(bodyText));
                notice.Text=$"导出 {selected.Count} 部，跳过 {rows.Length-selected.Count} 部。请由站点发布流程填充 Released；没有上传目录或修改订阅。";
            }catch(System.IO.IOException){notice.Text="写入失败。请使用新文件名，不覆盖已发布目录。";}
            catch(Exception){notice.Text="无法导出，请检查旧站编号、季号和标题。";}
        };
        preview.Click+=(_,_)=>{
            Reset();
            try{
                var prior=db.AutoFeeds().Where(x=>x.Source=="FSDM").Select(x=>(x.Show,x.Season)).ToHashSet();
                foreach(var row in rows){
                    try{
                        var target=db.FsdmSubscriptionTarget(row.Show,row.Subject);
                        var hit=target.Hit;
                        if(prior.Contains((hit.Show,hit.Season)))throw new InvalidOperationException("已有订阅或撤销记录");
                        var address=Store.FsdmChannelAddress(target,url.Text.Trim());
                        list.Items.Add($"可用 · {row.Name}  S{hit.Season}  {hit.Show} · {(target.CanDownload?"允许下载":"仅追踪")}\n{address}");
                        approved.Add(target);
                    }catch(InvalidOperationException e){list.Items.Add($"跳过 · {row.Name} · {e.Message}");}
                }
                notice.Text=$"可用 {approved.Count} 部，跳过 {rows.Length-approved.Count} 部。仅保存订阅，不会启动队列或投稿。";
            }catch(Exception e){Reset();notice.Text=e.Message;}
        };
        link.Click+=(_,_)=>save.IsEnabled=approved.Count>0&&link.IsChecked==true;
        save.Click+=(_,_)=>{
            try{
                db.SaveFsdmChannels(approved.ToArray(),url.Text.Trim(),link.IsChecked==true,media.IsChecked==true);
                Saved=approved.Count;DialogResult=true;
            }catch(Exception e){Reset();notice.Text="没有保存本批，请重新核对。"+e.Message;}
        };
    }
}
