using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;

namespace Xuji.Desktop;

internal sealed class FsdmSubscriptionWindow:Window {
    internal FsdmSubscriptionWindow(Store db,FsdmFeedTarget target){
        Title="番薯动漫 · 同站订阅";
        Width=625;Height=525;MinWidth=415;MinHeight=350;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel{Margin=new Thickness(20)};
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        TextBlock Note(string text){
            var note=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,8)};
            panel.Children.Add(note);return note;
        }
        var heading=Note($"{target.Hit.Title} · 第 {target.Hit.Season} 季");
        heading.FontWeight=FontWeights.SemiBold;heading.FontSize=18;
        Note(target.RequiresBinding
            ?$"Bangumi {target.Subject} · 旧名单编号 {target.Hit.Show} · 待确认，尚未读取网站"
            :$"Bangumi {target.Subject} · 已精确绑定 {target.Host}");
        Note("详情页无法读取时，可改用本站正式提供的公开 RSS / Atom 频道。频道标题须与绑定番名一致，包含已有集号，且每集提供同站 MP4 附件。");
        var discover=new Button{Name="FsdmFeedDiscover",Content="从作品页查找",HorizontalAlignment=HorizontalAlignment.Left,
            Padding=new Thickness(10,4,10,4),ToolTip="仅访问一次番薯动漫公开作品页，不执行脚本，不访问频道或媒体。"};
        panel.Children.Add(discover);
        Note($"查找仅访问 {target.Host} 的公开作品页。也可填写本站 HTTPS 频道地址，不含账号、令牌或查询参数。");
        var url=new TextBox{Name="FsdmFeedUrl",MaxLength=2048,Padding=new Thickness(6),Margin=new Thickness(0,0,0,10)};
        panel.Children.Add(url);
        CheckBox Consent(string name,string text){
            var box=new CheckBox{Name=name,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,4,0,6)};
            panel.Children.Add(box);return box;
        }
        var read=Consent("FsdmFeedRead","允许持续读取本频道并在本机保存同站附件链接");
        CheckBox? bind=target.RequiresBinding
            ?Consent("FsdmFeedConfirmBinding",$"确认旧站编号 {target.Hit.Show} 对应此番本季，同意保存订阅时建立原站绑定。")
            :null;
        var download=Consent("FsdmFeedDownload",target.CanDownload?"另授权自动下载本频道的同站正片附件":"此番未开启下载，只能保存链接");
        download.IsEnabled=false;
        CheckBox? replace=null;
        if(target.Replacing){
            Note("现有订阅："+target.PriorStatus);
            replace=Consent("FsdmFeedReplace","确认替换该季原站订阅，重新核验链接和权限");
        }
        Note("保存不会立即联网。启动「仅准备」和自动下载后才会刷新，成功后间隔 15 分钟。使用订阅后不再自动尝试本季原站播放直链，撤销也不会恢复直链。");
        var feedback=Note("");
        var actions=new WrapPanel();
        var save=new Button{Name="FsdmFeedSave",Content="保存订阅",Padding=new Thickness(14,5,14,5),IsEnabled=false};
        var cancel=new Button{Content="取消",IsCancel=true,Padding=new Thickness(14,5,14,5),Margin=new Thickness(8,0,0,0)};
        actions.Children.Add(save);actions.Children.Add(cancel);panel.Children.Add(actions);
        CancellationTokenSource? pending=null;
        Closed+=(_,_)=>pending?.Cancel();
        void Update(){
            bool idle=pending==null;
            url.IsEnabled=read.IsEnabled=idle;
            if(bind!=null)bind.IsEnabled=idle;
            if(replace!=null)replace.IsEnabled=idle;
            download.IsEnabled=idle&&target.CanDownload&&read.IsChecked==true;
            if(!download.IsEnabled)download.IsChecked=false;
            save.IsEnabled=idle&&!string.IsNullOrWhiteSpace(url.Text)&&read.IsChecked==true&&
                (replace==null||replace.IsChecked==true)&&(bind==null||bind.IsChecked==true);
        }
        discover.Click+=async (_,_)=>{
            if(pending!=null){pending.Cancel();return;}
            using var cts=new CancellationTokenSource();
            pending=cts;
            read.IsChecked=false;
            if(bind!=null)bind.IsChecked=false;
            if(replace!=null)replace.IsChecked=false;
            discover.Content="取消查找";feedback.Text="正在核对作品页标题、编号和公开订阅声明…";Update();
            try{
                var channel=await db.DiscoverFsdmChannelAsync(target,cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                if(!IsLoaded)return;
                url.Text=channel.AbsoluteUri;
                feedback.Text="找到唯一同站作品频道，已填入。尚未读取频道或保存订阅，请核对后授权。";
            }catch(OperationCanceledException){feedback.Text="查找已取消，未保存。";}
            catch(HttpRequestException){feedback.Text="作品页连接失败。未重试，未修改地址。";}
            catch(Exception ex){feedback.Text=ex.Message;}
            finally{pending=null;discover.Content="从作品页查找";Update();}
        };
        read.Click+=(_,_)=>Update();
        if(replace!=null)replace.Click+=(_,_)=>Update();
        if(bind!=null)bind.Click+=(_,_)=>Update();
        url.TextChanged+=(_,_)=>{
            read.IsChecked=false;download.IsChecked=false;
            if(replace!=null)replace.IsChecked=false;
            if(bind!=null)bind.IsChecked=false;
            feedback.Text="";Update();
        };
        save.Click+=(_,_)=>{
            try{
                db.SaveFsdmSubscription(target,url.Text.Trim(),read.IsChecked==true,download.IsChecked==true,replace?.IsChecked==true,bind?.IsChecked==true);
                DialogResult=true;
            }catch(Exception ex){feedback.Text=ex.Message;}
        };
    }
}
