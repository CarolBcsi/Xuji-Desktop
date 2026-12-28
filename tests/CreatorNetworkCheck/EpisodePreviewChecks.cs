using System.IO;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task EpisodePreviewChecks(NativeMapPanel map,Func<string,Task> capture,
        Func<Window,string,Task> captureDialog,Action<Button> click){
        var video=new NativeDetail(31,"BV0000000031","第11话『星港 第二季』【简中字幕】",0,"已公开","",
            27,"动画",1,1440,null,null,null,1,1024,53,"星の海をめざして。"){DescriptionReceived=true};
        var archive=new DirectoryVideo(video.Aid,video.Bvid,video.Title,0,"");
        var season=new DirectorySeason(71,"星港 第二季 周二更新",0,1,[31],true);
        var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[archive],[season],1);
        var post=new NativePost(99,71,11,video.Title,"isolated",31,video.Bvid,"已公开入集并核序",directory.Captured);
        var show=new ShowRow("star","星港 第二季","星港 第二季",true,true,true,"","71");
        Dictionary<string,string[]> aliases=new(){{"71",[show.Site]}};
        Dictionary<string,int> subjects=new(){{show.Id,9101}};
        var preview=Read<Button>(map,"preview");
        var filter=Read<ComboBox>(map,"filter");
        var detail=Read<TextBox>(map,"detail");
        var pending=directory with{Seasons=[season with{Count=0,Members=[]}]};
        void Load(NativePost[]? posts=null,CreatorDirectory? group=null,Dictionary<string,int>? bindings=null,
            NativeDetail? row=null,ShowRow[]? shows=null){
            map.SetData([row??video],group??directory,shows??[show],aliases,99,posts??[post],bindings??subjects,_=>true);
        }
        Load();
        Check(preview.IsEnabled&&map.SelectedTarget is {Subject:9101,Pending:false}&&detail.Text.Contains(video.Description),
            "仅在当前账号本机回执、合集成员、Bangumi 和集号全部核对后可查中文");
        var target=map.SelectedTarget!;
        foreach(var (name,number) in new[]{("僵尸搜寻中",11),("乱马1/2 第三季",12),("东京复仇者 三天战争篇",12),("七叶树王国的七名骑士",11)}){
            string title=$"第{number}话『{name}』【简中字幕】";
            var evidence=CreatorEpisodeTarget.Index(99,directory with{
                Videos=[archive with{Title=title}],Seasons=[season with{Title=name+" 周二更新"}]},
                [video with{Title=title}],[post with{Title=title,Episode=number}],
                [show with{Site=name,Local=name}],subjects,new(){{"71",[name]}});
            Check(evidence.GetValueOrDefault(post.Aid)?.Post.Episode==number,$"离线双编号样本：{name} 片名与集号分开识别");
        }
        filter.SelectedIndex=6;
        await capture("episode-match");
        Check(preview.IsVisible&&preview.ActualWidth>=100,"窄窗显示中文核对操作");
        Load([]);
        Check(!preview.IsEnabled&&map.SelectedTarget==null,"无本机回执不开放中文核对");
        foreach(var invalid in new[]{post with{Uid=12},post with{Bvid="BV0000000032"},post with{Aid=72},
            post with{Episode=12},post with{Collection=72},post with{Title="第11话『春日』"},post with{Stage="传输中"}}){
            Load([invalid]);Check(map.SelectedTarget==null,"账号、双编号、集号、合集、标题或受理阶段冲突时关闭入口");
        }
        Load([post,post]);Check(!preview.IsEnabled,"重复回执不可用");
        Load(bindings:new());Check(!preview.IsEnabled,"未绑定 Bangumi 不猜测");
        Load(shows:[show,show with{Id="other"}]);Check(!preview.IsEnabled,"多条本地合集映射不可用");
        Load(group:directory with{Seasons=[season with{Complete=false}]});
        Check(!preview.IsEnabled,"合集成员未完整核对不可用");
        Load(group:pending);Check(!preview.IsEnabled,"已完成回执丢失成员不能推断待入集");
        var queued=post with{Stage="等待排序"};
        Load([queued],pending);
        Check(preview.IsEnabled&&map.SelectedTarget is {Pending:true}&&detail.Text.Contains("回执待核入集"),
            "已受理回执待排序且成员未出现时明确标明，仅提供只读核对");
        var queuedTarget=map.SelectedTarget!;
        Load([queued],pending with{Seasons=[pending.Seasons[0],season with{Id=72}]});
        Check(!preview.IsEnabled,"已在其他合集的待排序回执不使用原合集查简介");
        filter.SelectedIndex=7;
        Load(row:video with{DescriptionReceived=false,Description=""});
        Check(detail.Text.Contains("未返回简介字段")&&!detail.Text.Contains("内容为空"),"缺少 desc 不误报平台为空白");
        filter.SelectedIndex=8;
        Load(row:video with{Description=""});
        Check(detail.Text.Contains("内容为空"),"明确返回空白简介可以筛选");
        filter.SelectedIndex=0;Load();
        const string chinese="穿过漫长的夜航，少年们终于抵达星港。";
        int count=0;string copied="";bool active=true;
        Task<string> Fetch(int id,int ep,CancellationToken token){
            Check(id==9101&&ep==11&&!token.IsCancellationRequested,"仅查询已核对的 Bangumi 单集");
            return ++count switch{
                1=>Task.FromException<string>(new IOException("isolated")),
                2=>Task.FromResult(video.Description),
                3=>Task.FromResult(""),
                _=>Task.FromResult(chinese)
            };
        }
        var library=new NativeArchivePanel();
        int visits=0;
        bool Locate(CreatorEpisodeTarget selected){
            visits++;
            return ReferenceEquals(target,selected)&&library.LocateOriginal(selected);
        }
        library.SetDirectory(directory);
        var dialog=new CreatorEpisodeWindow(target,()=>active,Fetch,text=>copied=text,Locate);
        var edit=Read<Button>(dialog,"editOriginal");
        var copy=Read<Button>(dialog,"copy");
        var retry=Read<Button>(dialog,"retry");
        var status=Read<TextBlock>(dialog,"status");
        var candidate=Read<TextBox>(dialog,"candidate");
        await dialog.RefreshAsync();
        Check(status.Text.Contains("待译")&&retry.IsEnabled&&!copy.IsEnabled,"待译失败可重试，禁止复制");
        click(retry);
        Check(count==2&&!copy.IsEnabled&&candidate.Text.Length==0,"外文不能作为中文候选");
        click(retry);
        Check(count==3&&!copy.IsEnabled&&status.Text.Contains("暂无"),"无单集简介不使用合集简介代替");
        click(retry);
        Check(count==4&&copy.IsEnabled&&candidate.Text==chinese&&Read<TextBox>(dialog,"online").Text==video.Description,
            "重试成功后保留原文并独立显示中文");
        click(copy);
        Check(copied==chinese,"仅将单集中文交给隔离剪贴板");
        copied="";active=false;click(edit);
        Check(!edit.IsEnabled&&visits==0,"账号变化时关闭原稿入口");
        Check(copied==""&&!copy.IsEnabled&&candidate.Text=="","账号变化清空旧账号内容并阻止复制");
        dialog.Close();
        active=true;
        var local=new CreatorEpisodeWindow(target,()=>active,Fetch,locateOriginal:Locate);
        await local.RefreshAsync();
        click(Read<Button>(local,"editOriginal"));
        Check(visits==1&&library.SelectedCodes(true).SequenceEqual(["31"])&&
            library.SelectedCodes(false).SequenceEqual([video.Bvid])&&
            Read<TextBox>(library,"detail").Text.Contains("平台简介未更改"),
            "仅在原生稿件页选中同一 AID、BV 和标题，简介和原稿保持不变");
        foreach(var wrong in new[]{archive with{Aid=32},archive with{Bvid="BV0000000032"},archive with{State=-2},
                archive with{Title="无关稿件"}}){
            library.SetDirectory(directory with{Videos=[wrong]});
            Check(!library.LocateOriginal(target),"原稿编号、状态或标题有变化时不定位");
        }
        library.SetVideos([archive]);
        Check(!library.LocateOriginal(target),"未读取完整账号目录时不使用孤立稿件列表定位");
        var detached=new CreatorEpisodeWindow(target,()=>true,Fetch);
        await detached.RefreshAsync();
        Check(Read<Button>(detached,"editOriginal").Visibility==Visibility.Collapsed,"没有工作台时不显示失效的原稿操作");
        detached.Close();
        var suspended=new TaskCompletionSource<string>();
        CancellationToken cancellation=default;
        var delayed=new CreatorEpisodeWindow(target,()=>true,(_,_,token)=>{cancellation=token;return suspended.Task;});
        var lookup=delayed.RefreshAsync();
        delayed.Close();suspended.SetResult(chinese);await lookup;
        Check(cancellation.IsCancellationRequested&&Read<TextBox>(delayed,"candidate").Text=="","关闭核对窗口取消查询并丢弃迟到结果");
        await captureDialog(new CreatorEpisodeWindow(target,()=>true,Fetch),"episode-description");
        await captureDialog(new CreatorEpisodeWindow(queuedTarget,()=>true,Fetch){Width=510,Height=466},"episode-pending");
        await EpisodeTermChecks(target,captureDialog,click);
    }
}
