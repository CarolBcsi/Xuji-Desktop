using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task BatchViewChecks(Func<Window,string,Task> capture,Action<Button> click){
        CreatorQueueItem Entry(int i,string id,string show,int ep)=>
            new(i,id,show,ep,$"『{show}』 第{ep}话 【简中】","样本"+i,"done","pending",false,false,false,false,null,true);
        CreatorQueueItem[] data=[Entry(1,"71","星港 第二季",7),Entry(2,"72","春日",2),Entry(3,"71","星港 第二季",3)];
        var panel=new CreatorBatchPostPanel();
        var rows=Read<DataGrid>(panel,"rows");
        var mode=Read<ComboBox>(panel,"mode");
        var parallel=Read<ComboBox>(panel,"parallel");
        var split=Read<EpisodeSplitEditor>(panel,"split");
        var minutes=Read<TextBox>(split,"minutes");
        var tail=Read<ComboBox>(split,"tail");
        var preview=Read<Button>(panel,"preview");
        var confirm=Read<Button>(panel,"confirm");
        var back=Read<Button>(panel,"back");
        var search=Read<TextBox>(panel,"search");
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        List<BatchPostRequest> requests=[];
        bool cancelled=false;
        panel.SubmitRequested+=request=>{requests.Add(request);return gate.Task;};
        panel.CancelRequested+=()=>cancelled=true;
        panel.SetItems(data);panel.SetState(true,false);
        Check(!preview.IsEnabled&&mode.SelectedIndex==0&&parallel.SelectedIndex==1,"批量默认独立投稿，两份并行，未选不启动");
        rows.SelectedIndex=0;search.Text="春日";rows.SelectedIndex=0;
        Check(Read<TextBlock>(panel,"count").Text.Contains("筛选外 1"),"跨作品切换搜索保留已选并标明筛选外集数");
        click(preview);
        Check(requests.Count==0&&confirm.IsEnabled&&rows.Items.Count==2,"批量核对显示筛选外的全部选中项，尚未启动");
        panel.SetState(false,false,"全流程进行中");
        Check(!confirm.IsEnabled&&!preview.IsEnabled,"启动自动流程后旧批量确认失效");
        panel.SetState(true,false);search.Clear();
        mode.SelectedIndex=2;
        Check(!preview.IsEnabled,"跨合集禁止合并一个稿件");
        rows.SelectedItems.Remove(data[1]);rows.SelectedItems.Add(data[2]);
        click(preview);
        Check(ReferenceEquals(rows.Items[0],data[2])&&ReferenceEquals(rows.Items[1],data[0]),"合并按集号排序");
        click(back);
        mode.SelectedIndex=1;
        Check(!preview.IsEnabled,"单集拆分禁止选择多集");
        rows.SelectedItems.Remove(data[2]);
        Check(preview.IsEnabled&&minutes.Text=="5"&&tail.SelectedIndex==0,"单集拆分默认每段五分钟，快速片尾");
        foreach(string invalid in new[]{"0","121","1.5",""}){
            minutes.Text=invalid;Check(!preview.IsEnabled,"分段时长拒绝无效值 "+invalid);
        }
        var seconds=Read<TextBox>(split,"seconds");
        var jitter=Read<TextBox>(split,"jitter");
        var pickTail=Read<Button>(split,"pickTail");
        var message=Read<TextBlock>(panel,"notice");
        minutes.Text="0";seconds.Text="45";jitter.Text="15";tail.SelectedIndex=3;
        Check(preview.IsEnabled&&message.Text.Contains("不拼接")&&message.Text.Contains("±15")&&
            message.Text.Contains("30 秒")&&message.Text.Contains("1 分"),"每段 45 秒上下浮动 15 秒，预览范围和不拼接");
        click(preview);
        Check(confirm.IsEnabled&&Read<BatchPostRequest>(panel,"pending").Split is
            {Minutes:0,Seconds:45,JitterSeconds:15,NoTail:true,TailFile:null},"确认保存秒级分段与无片尾选项");
        click(back);
        foreach(var invalid in new[]{"-1","45","46","1.5",""}){
            jitter.Text=invalid;Check(!preview.IsEnabled,"不接受无效浮动 "+invalid);
        }
        jitter.Text="0";seconds.Text="60";
        Check(!preview.IsEnabled,"秒数需小于 60");
        minutes.Text="119";seconds.Text="59";jitter.Text="2";
        Check(!preview.IsEnabled,"浮动后不得超出 120 分钟");
        minutes.Text="5";seconds.Text="30";jitter.Text="20";tail.SelectedIndex=4;
        Check(!preview.IsEnabled&&pickTail.Visibility==Visibility.Visible,"自选片尾须先选择文件");
        var path=System.IO.Path.Combine(RuntimePaths.TestDirectory!,"指定片尾.mkv");
        System.IO.File.WriteAllBytes(path,[1]);
        split.SetTailFile(path);
        Check(preview.IsEnabled&&message.Text.Contains("指定片尾.mkv"),"预览自选片尾文件名");
        parallel.SelectedIndex=2;
        async Task Render(string key,double width=640,double height=300){
            var shell=new Window{Content=panel,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
                Width=width,Height=height};
            CreatorVisual.WindowStyle(shell);
            try{await capture(shell,key);}
            finally{shell.Content=null;}
        }
        await Render("batch-custom-tail");
        Check(rows.ActualHeight>=85&&pickTail.IsEnabled,"窄窗中可更换自选片尾并保留排片表");
        click(preview);
        Check(Read<BatchPostRequest>(panel,"pending").Split is {Minutes:5,Seconds:30,JitterSeconds:20,NoTail:false} configured&&
            configured.TailFile==path,"自选片尾、分秒与浮动写入同一投稿请求");
        click(back);
        tail.SelectedIndex=3;
        Check(split.TryRead(out var noTail,out _)&&noTail is {NoTail:true,TailFile:null},"切换不拼接后不再引用旧文件");
        split.Reset();minutes.Text="1";tail.SelectedIndex=1;
        await Render("batch-split");
        Check(rows.ActualHeight>=85&&split.ActualWidth>200,"窄窗分段设置可操作并保留排片表");
        click(preview);await Render("batch-confirm");
        Check(requests.Count==0&&!confirm.IsEnabled,"离开批量页自动取消确认");
        click(preview);click(confirm);
        panel.Report("正在传输第 1 份文件",0.32);
        Check(requests.Count==1&&parallel.Visibility==Visibility.Collapsed&&requests[0] is {Items.Length:1,Mode:BatchPostMode.Split,Parallelism:1,
            Split:{Minutes:1,Tail:AutoTailKind.First}}&&!confirm.IsEnabled&&!preview.IsEnabled&&
            Read<ProgressBar>(panel,"progress").Value==0.32,"仅确认后发送一次，保留分段设置并显示真实进度");
        click(Read<Button>(panel,"stop"));
        Check(cancelled&&!Read<Button>(panel,"stop").IsEnabled,"停止只发送一次");
        gate.SetResult();await panel.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        rows.SelectedItems.Add(data[0]);rows.SelectedItems.Add(data[2]);mode.SelectedIndex=2;
        click(preview);click(confirm);
        Check(requests.Count==2&&requests[1] is {Mode:BatchPostMode.Combined,Split:null}&&
            requests[1].Items.SequenceEqual([data[2],data[0]]),"合并请求保留集号升序，不携带单集拆分配方");
        mode.SelectedIndex=0;rows.SelectAll();
        await Render("batch-independent",1040,490);
        click(preview);click(confirm);
        Check(requests.Count==3&&requests[2].Mode==BatchPostMode.Independent&&requests[2].Items.SequenceEqual(data),
            "独立投稿支持跨作品、跨合集");
        rows.SelectAll();click(preview);panel.SetItems([]);
        Check(!confirm.IsEnabled&&rows.Items.Count==0,"切换账号清除候选和旧确认");
    }
}
