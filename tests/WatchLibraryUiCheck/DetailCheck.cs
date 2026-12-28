using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static void CheckDetails(){
        var row=new ShowRow("2048","2048","星港",true,true,false,"","900");
        Check(WorkNames.WorkTitle(row,null)=="星港"&&
            WorkNames.WorkTitle(row,new(55,"Star","星港特别篇",1,2026))=="星港特别篇",
            "已绑定名称优先，原字段若只有稳定编号则使用本地名");
        Check(!WorkNames.IsName("#55",row.Id,55)&&!WorkNames.IsName("900",row.Id,55,row.Season)&&
            WorkNames.IsName("86",row.Id,55,row.Season),"区分条目号、合集号和合法数字番名");
        Check(!WorkNames.HasText(" — / — ")&&!WorkNames.HasText("  ")&&WorkNames.HasText("0"),"占位横线与有效零值区分");
        var now=DateTimeOffset.UtcNow;
        var wait=new DownloadWaitRow("FSDM",row.Id,row.Local,1,4,"缺集","等待",now,TimeSpan.Zero,0,"—",null);
        var grid=new DataGrid{Name="DownloadWaitRows",AutoGenerateColumns=false,IsReadOnly=true,ItemsSource=new[]{wait}};
        bool Missing(int i)=>(MainWindow.EmptyDetails(grid)&1<<i)!=0;
        Check(Missing(4)&&Missing(5)&&!Missing(6),"没有原因或重试计划时折叠横线，失败次数 0 仍有效");
        grid.ItemsSource=new[]{wait,wait with{Episode=5,Reason="网络等待",RetryAt=now.AddMinutes(3)}};
        Check(!Missing(4)&&!Missing(5),"新增带值的分集时恢复原因与重试时间");
        grid.Name="AssetRows";
        var file=new AssetPreview("作品.mp4",30,"作品.mp4","保留");
        grid.ItemsSource=new[]{file};
        Check(Missing(3)&&Missing(4)&&Missing(6)&&!Missing(0),"没有改名、保护或指纹时保留本地文件操作列");
        grid.ItemsSource=new[]{file with{Target="正片.mp4",Protection="禁止改名",Digest=new string('A',64)}};
        Check(!Missing(3)&&!Missing(4)&&!Missing(6),"改名、保护、指纹动态恢复");
        grid.Name="CatalogRows";
        var catalog=new CatalogWatch(1,"模拟","test",60,12,"暂停","",0,null,null,null,false);
        grid.ItemsSource=new[]{catalog};
        Check(Missing(2)&&Missing(4)&&Missing(5),"目录未运行时不展示空的时间列");
        grid.ItemsSource=new[]{catalog with{LastGood=now,LastAttempt=now,Due=now.AddHours(1)}};
        Check(!Missing(2)&&!Missing(4)&&!Missing(5),"目录开始检查后时间列恢复");
        grid.Name="EpisodeRows";
        var episode=new EpisodePanel.Line(new(1,false,true,false,"待核","—","等待","普通",false),false,"—","—");
        grid.ItemsSource=new[]{episode};
        Check(Missing(6)&&Missing(7)&&Missing(8)&&Missing(10)&&Missing(11)&&Missing(12),"无上传记录的逐集页收起未产生的稿件明细");
        grid.ItemsSource=new[]{episode with{Cell=episode.Cell with{Aid=10,Bvid="BV本地测试",Collection="997",Membership="已加入"}}};
        Check(!Missing(6)&&!Missing(10)&&!Missing(11)&&!Missing(12),"有可靠回执时可以展开查看各稿件明细");
    }
}
