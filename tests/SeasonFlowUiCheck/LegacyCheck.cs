using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task LegacyCheck(string snapshot,string seed,string projection){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("Xuji-ReceiptUI-").FullName;
        Console.WriteLine(RuntimePaths.TestDirectory);
        File.Copy(seed,RuntimePaths.Database,false);
        using var report=JsonDocument.Parse(File.ReadAllBytes(snapshot));
        var directory=report.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        string copy=Path.Combine(AppContext.BaseDirectory,LegacyReceipts.Name);
        File.Copy(projection,copy,false);
        try{
            var panel=new LegacyReceiptPanel();
            var shell=new Window{Opacity=0,ShowActivated=false,ShowInTaskbar=false,Width=1350,Height=800,Content=panel};
            try{
                shell.Show();
                using(var db=new Store(RuntimePaths.Database)){
                    panel.SetData(directory,db);
                    panel.SetData(null,null);
                    panel.SetData(directory,db);
                }
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(70));
                while(Read<object?>(panel,"loading")!=null)await Task.Delay(50,timeout.Token);
                var summary=Read<TextBlock>(panel,"status");
                Console.WriteLine(summary.Text);
                var grid=Read<DataGrid>(panel,"grid");
                var filter=Read<ComboBox>(panel,"filter");
                var text=Read<TextBox>(panel,"query");
                Assert(grid.SelectedItem is LegacyReceiptRow{Status:"公开限流"},"priority");
                filter.SelectedItem="公开限流";
                Assert(grid.Items.Count==21,"limited filter");
                text.Text="恐怖收集者";
                Assert(grid.Items.Count==2&&grid.Items.OfType<LegacyReceiptRow>().All(x=>x.Candidates.Length==1),"search");
                text.Text="";
                filter.SelectedItem="旧成片缺失";
                Assert(grid.Items.OfType<LegacyReceiptRow>().Count(x=>x.Status=="公开限流")==20,"render");
                filter.SelectedItem="精确回执";
                Assert(grid.Items.Count==212,"matched");
                filter.SelectedItem="有原片候选";
                Assert(grid.Items.OfType<LegacyReceiptRow>().Count(x=>x.Status=="公开限流")==6,"local");
                panel.SetData(null,null);
                Assert(grid.Items.Count==0&&!Read<Button>(panel,"export").IsEnabled&&Read<TextBox>(panel,"detail").Text=="","logout");
                Console.WriteLine("PASS WPF 旧回执同步、切换数据取消、限流优先、关键词、候选与缺失筛选、断开清空");
            }finally{shell.Close();}
        }finally{File.Delete(copy);}
    }
}
