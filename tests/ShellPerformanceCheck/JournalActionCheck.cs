using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void JournalActionCheck(Store store){
        Check(RuntimePaths.TestDirectory!=null,"回执快捷筛选使用隔离目录");
        var control=store.Control();
        var workspace=new CreatorWorkspace();
        const BindingFlags access=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(CreatorWorkspace);
        T Field<T>(string key)=>(T)type.GetField(key,access)!.GetValue(workspace)!;
        void Bind(long uid,NativeReceiptView[] items,int length)=>
            type.GetMethod("BindJournal",access)!.Invoke(workspace,[uid,items,length]);
        var grid=Field<DataGrid>("journal");
        var query=Field<TextBox>("journalQuery");
        var filter=Field<ComboBox>("journalFilter");
        var quick=Field<WrapPanel>("receiptShortcuts");
        var scope=Field<TextBlock>("localScope");
        var detail=Field<TextBlock>("journalDetail");
        var now=DateTimeOffset.Now;
        NativeReceiptView Item(int ep,string online,string stage="已公开入集并核序",bool sent=true)=>
            new("星港 第"+ep+"话",stage,online,"星港",ep,sent?ep:0,sent?"BV"+ep.ToString("D10"):"",now,"");
        NativeReceiptView[] data=[
            Item(1,"已公开 · 已入集"),Item(2,"公开限流 · 已入集"),Item(3,"未确认受理","提交待核",false),
            Item(4,"未提交，待复核","未提交，待复核",false) with{PreuploadReviewAt=now.AddMinutes(-1)},Item(5,"尚未提交","传输中",false),
            Item(6,"审核中"),Item(7,"转码中"),Item(8,"缺失待回查"),Item(9,"已删除 · 版权待核"),
            Item(10,"锁定"),Item(11,"已公开 · 待核入集"),Item(12,"未确认受理","提交待核",false)];
        void ClickLink(int index){
            var link=quick.Children.OfType<Button>().Single(x=>x.Name=="ReceiptFilter"+index&&x.Visibility==Visibility.Visible);
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        int[] Shown()=>grid.Items.Cast<NativeReceiptView>().Select(r=>r.Episode).ToArray();
        try{
            Check(workspace.OpenReceiptFilter("pending",true),"本机回执尚未读取也可预选待核入口");
            Bind(91,data,11);
            Check(Shown().SequenceEqual([3])&&filter.SelectedIndex==7&&scope.Visibility==Visibility.Visible,
                "首屏读取后保留快捷入口，本机范围可见并排除试投");
            scope.Inlines.OfType<Hyperlink>().Single().RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Check(Shown().SequenceEqual([3,12])&&scope.Visibility==Visibility.Collapsed,
                "可直接取消本机范围，保留已选状态");
            foreach(var (key,expected) in new (string,int[])[]{
                ("pending",[3]),("interrupted",[4]),("transfer",[5]),("audit",[6]),("transcoding",[7]),
                ("missing",[8]),("protected",[9]),("restricted",[2,10]),("membership",[11]),("member",[1,2]),("published",[1])}){
                Check(workspace.OpenReceiptFilter(key,true)&&Shown().SequenceEqual(expected)&&
                    data.Take(11).Where(row=>CreatorWorkspace.MatchesReceiptFilter(row,key))
                        .Select(row=>row.Episode).SequenceEqual(expected),"回执分类与精确入口一致 · "+key);
            }
            Check(workspace.OpenReceiptFilter("verify",true)&&!Shown().Contains(9)&&
                Shown().SequenceEqual(data.Take(11).Where(row=>CreatorWorkspace.HomeReceiptKey(row)=="verify").Select(row=>row.Episode)),
                "原稿保护单列，旧核序稿删除后不计为正常入集或普通待核");
            Check(!workspace.OpenReceiptFilter("invalid",true)&&filter.SelectedIndex==15,
                "未知入口不重置当前状态");
            workspace.OpenReceiptFilter("all");
            query.Text="星港";
            var pagePicker=Field<ComboBox>("pagePicker");
            pagePicker.IsEnabled=false;
            Check(!workspace.OpenReceiptFilter("pending",true)&&!workspace.TryBrowsePostPage(5,true)&&
                  query.Text=="星港"&&filter.SelectedIndex==0,"正在核对时，直达入口不能改动当前页面和筛选条件");
            pagePicker.IsEnabled=true;
            grid.SelectedItem=data[2];
            ClickLink(7);
            Check(query.Text=="星港"&&Shown().SequenceEqual([3,12])&&ReferenceEquals(grid.SelectedItem,data[2])&&
                detail.Text.Contains("暂不重发")&&!Field<Button>("journalLocate").IsEnabled,
                "点击待核数量保持搜索和当前记录，不放行定位或重复提交");
            ClickLink(8);
            Check(Shown().SequenceEqual([4])&&grid.SelectedItem==null&&detail.Text.Length==0,
                "直接切换到提交前中断，移除不再匹配的选择和指引");
            query.Text="406";
            grid.SelectedIndex=0;
            Check(Shown().SequenceEqual([4])&&detail.Text.Contains("复核时间已到")&&detail.Text.Contains("不能直接重投"),
                  "按 406 搜索本机预上传拒绝，点选显示复核条件");
            query.Text="星港";
            ClickLink(8);
            Check(grid.Items.Count==data.Length&&query.Text=="星港","再次点同一数量取消筛选，保留搜索");
            grid.SelectedItem=data[8];
            Check(detail.Text.Contains("版权")&&detail.Text.Contains("本机进度")&&detail.Text.Contains("暂不重发"),
                "显示删除后实际待核事项，并保留本机历史进度");
            filter.SelectedIndex=6;
            Check(Shown().SequenceEqual([12]),"保留原有仅试投筛选编号");
            quick.Measure(new Size(430,double.PositiveInfinity));
            Check(quick.DesiredSize.Width<=430&&quick.DesiredSize.Height is >0 and <100,"窄窗快捷状态换行，保留表格空间");
            workspace.OpenReceiptFilter("pending",true);
            query.Text="星港";
            Bind(92,[Item(22,"审核中")],1);
            Check(filter.SelectedIndex==0&&query.Text==""&&scope.Visibility==Visibility.Collapsed&&Shown().SequenceEqual([22]),
                "账号更换时清除旧搜索和筛选范围");
            Check(control==store.Control()&&Field<NativeCreator?>("client")==null,"回执操作不建立登录或更改队列");
        }finally{workspace.EndSession();}
        Check(!workspace.OpenReceiptFilter("all")&&quick.Visibility==Visibility.Collapsed,"工作台关闭后不接受旧跳转");
    }
}
