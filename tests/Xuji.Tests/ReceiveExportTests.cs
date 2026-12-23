using System.Text;
using Xuji.Core;

public static class ReceiveExportTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"周投递清单 · "+label);
        static bool Refused<T>(Action act) where T:Exception {
            try{act();return false;}catch(T){return true;}
        }
        using var s=new ReceiveSandbox(temp,fixture,ffmpeg);
        var board=s.Board();
        var root=Directory.CreateDirectory(Path.Combine(temp,"receipts-"+Guid.NewGuid().ToString("N"))).FullName;
        string Target(string name)=>Path.Combine(root,name);
        var a=board.Filter("可投递","星港").Single();
        var b=board.Filter("可投递","雲帆").Single();
        var selected=board.Filter("可投递","第３集");
        Test(selected.Length==2&&selected.Contains(a)&&selected.Contains(b)&&a.CanBind&&!b.CanBind&&
            board.Filter("可投递","fsdm").Single()==a&&board.Filter("可投递","XFDMNEXT").Single()==b,
            "两番同集按简繁、集号及来源定位，模拟投稿权限与收件资格独立");
        Test(board.Filter("全部",b.FileName).Single()==b&&board.Filter("不可投递",b.FileName).Length==0&&
            board.Filter("全部","《》").Length==0&&Refused<ArgumentException>(()=>board.Filter("已交接","")),
            "按文件名精确缩小范围，空标点和未知筛选不得扩大选择");
        var path=Target("按番投递.CSV");
        Store.ExportWeekReceipt(path,[b,a]);
        var bytes=File.ReadAllBytes(path);
        const string header="文件名,季号,集号,来源,范围";
        const string first="WeekB40-S01E03.mp4,1,3,xfdmnext,本机投递清单";
        const string second="WeekA40-S01E03.mp4,1,3,原站 FSDM,本机投递清单";
        Test(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)&&
            File.ReadAllText(path,new UTF8Encoding(true,true))==$"{header}\r\n{first}\r\n{second}\r\n",
            "按所选顺序输出两种来源和规范投递名，兼容 Windows 表格编码及换行");
        var only=Target("单番.csv");
        Store.ExportWeekReceipt(only,board.Filter("可投递","雲帆"));
        Test(File.ReadAllLines(only).SequenceEqual([header,first]),"单番筛选导出不混入另一番的同集条目");
        var masked=Target("自定义源.csv");
        var hidden=a with{Title="=1+1",Provider="+地址,\r\n"+s.Folder,Line=s.Tail,Gap=board.Stamp,Reason=s.Database};
        Store.ExportWeekReceipt(masked,[hidden]);
        Test(File.ReadAllLines(masked).SequenceEqual([header,"WeekA40-S01E03.mp4,1,3,自定义来源,本机投递清单"]),
            "自定义源只留通用标签，公式、多行文本、路径、诊断和快照均不导出");
        Test(Refused<IOException>(()=>Store.ExportWeekReceipt(path,[a]))&&File.ReadAllBytes(path).SequenceEqual(bytes),
            "重复导出不覆盖原清单");
        var invalid=Target("无效.csv");
        bool Reject(WeekReceiptLine[] rows)=>Refused<InvalidDataException>(()=>Store.ExportWeekReceipt(invalid,rows))&&!File.Exists(invalid);
        var tooMany=Enumerable.Range(1,201).Select(i=>a with{Episode=i,FileName=$"{a.Show}-S01E{i:00}.mp4"}).ToArray();
        Test(Reject([])&&Reject(tooMany)&&Reject([a,board.Filter("不可投递","").First()]),
            "空选、超过上限或混入已收录集时不发布部分清单");
        Test(Reject([a,a])&&Reject([a,a with{Show="weeka40",FileName="weeka40-S01E03.mp4"}])&&
            Reject([a,b with{FileName=a.FileName}])&&Reject([b with{Show="=B",FileName="=B-S01E03.mp4"}]),
            "拒绝重复、大小写冲突、跨番冒名及公式番号");
        Test(new[]{"表格.xlsx","同名~1.csv","LPT1.csv"," 选集.csv","混淆\u202E.csv"}.All(name=>
            Refused<InvalidDataException>(()=>Store.ExportWeekReceipt(Target(name),selected)))&&
            Directory.EnumerateFileSystemEntries(root).ToHashSet().SetEquals([path,only,masked]),
            "拒绝保留名、混淆名及非 CSV 路径，所有导出成功或失败均无暂存残留");
        Test(s.Db.WeekIntakeHistory().Length==0&&s.Db.Inbox().Count==0&&s.Db.Intakes().Count==0&&
            s.Db.Submissions().Count==0&&s.Board().Stamp==board.Stamp,"投递清单不是授权，不登记收件、不排队、不改变投递依据");
        s.Db.Stop();
        var stopped=s.Board();
        Test(stopped.Filter("可投递","").Length==0&&Reject([stopped.Rows.Single(r=>r.FileName==a.FileName)]),
            "停机后重新读取的同集不再可投递，不生成清单");
    }
}
