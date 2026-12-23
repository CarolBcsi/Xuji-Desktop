using System.Text;
using Xuji.Core;

public static class HealthExportTests {
    public static void Run(string temp,string fixture,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"日报导出 · "+label);
        static bool Refused<T>(Action act) where T:Exception {
            try{act();return false;}catch(T){return true;}
        }
        var root=Directory.CreateDirectory(Path.Combine(temp,"report-"+Guid.NewGuid().ToString("N"))).FullName;
        string Target(string name)=>Path.Combine(root,name);
        var when=new DateTimeOffset(2026,12,31,16,12,34,TimeSpan.Zero);
        var changed=new ShelfHealth(32,"BlueSky81",2,"雲帆","AF555","简中源","字幕甲","等待","正常更新",
            "临时信息",when,when,[1,3,8],[3,8],when.AddDays(1),false);
        var failed=new ShelfHealth(17,"Harbor09",1,"星港","FSDM","原站","主线","待复核","待复核",
            "=1+3,\r\n临时信息 "+root,when,when.AddDays(-1),[3,7],[],null,true){Revision="private-marker"};
        var idle=changed with{Id=11,Result="未检查",State="已失效",Checked=null,Trusted=null,Episodes=[],Added=[],Next=null};
        var report=new ShelfReport("stopped",6,[changed,failed,idle]);
        Test(report.Filter("全部","云 帆").SequenceEqual([changed,idle])&&
            report.Filter("正常更新","簡中").SequenceEqual([changed])&&report.Filter("未检查","星港").Length==0,
            "简繁番名、来源与观察结果联合筛选，保留原行顺序");
        Test(report.Filter("全部","ＢＬＵＥＳＫＹ８１").Length==2&&report.Filter("全部","fsdm").Single()==failed&&
            report.Filter("待复核","主線").Single()==failed&&report.Filter("全部","临时信息").Length==0,
            "可查番号、源代号和线路，不按诊断文本误命中");
        Test(report.Filter("全部","《》").Length==0&&Refused<ArgumentException>(()=>report.Filter("已失效","")),
            "无效检索不全选，计划状态不能冒充观察结果");
        var path=Target("观察明细.CSV");
        var selected=report.Filter("全部","").Reverse().ToArray();
        Store.ExportHealth(path,selected);
        var bytes=File.ReadAllBytes(path);
        var lines=File.ReadAllLines(path,new UTF8Encoding(true,true));
        Test(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)&&lines.Length==4&&lines.All(s=>s.Split(',').Length==11)&&
            lines[0].Contains("最近可信时间（上海）")&&lines[1]=="11,2,已失效,未检查,—,—,—,未知,—,未知,离线观察",
            "UTF-8 表头与倒序选择一致，未检查不虚构零集或检查时间");
        Test(lines[2]=="17,1,待复核,待复核,2027-01-01 00:12,2026-12-31 00:12,—,未知,2,未知,离线观察"&&
            lines[3]=="32,2,等待,正常更新,2027-01-01 00:12,2027-01-01 00:12,2027-01-02 00:12,3,3,2,离线观察",
            "上海跨年时钟、失败前可信数量与非连续集数分别导出");
        var only=Target("筛选.csv");
        Store.ExportHealth(only,report.Filter("待复核","星港"));
        Test(File.ReadAllLines(only).SequenceEqual([lines[0],lines[2]])&&
            new[]{failed.Title,failed.Show,failed.Source,failed.Provider,failed.Line,failed.Revision,root,"=1+3"}
                .All(secret=>!File.ReadAllText(only).Contains(secret)),
            "只导出筛选命中，番源身份、路径、修订号及多行公式诊断均不入表");
        Test(Refused<IOException>(()=>Store.ExportHealth(path,[failed]))&&File.ReadAllBytes(path).SequenceEqual(bytes),
            "已有报告不覆盖，原始字节不变");
        var invalid=Target("不完整.csv");
        Test(Refused<InvalidDataException>(()=>Store.ExportHealth(invalid,[]))&&
            Refused<InvalidDataException>(()=>Store.ExportHealth(invalid,[changed,failed with{State="=1+3"}]))&&
            Refused<InvalidDataException>(()=>Store.ExportHealth(invalid,[changed,failed with{Result="正常,已确认"}]))&&
            !File.Exists(invalid),"空选或后续行状态异常时不发布部分结果");
        Test(new[]{"明细.xlsx","明细~1.csv","明细\u202E.csv"," 明细.csv"}.All(name=>
            Refused<InvalidDataException>(()=>Store.ExportHealth(Target(name),selected)))&&
            Directory.EnumerateFileSystemEntries(root).ToHashSet().SetEquals([path,only]),
            "拒绝错误后缀、短名和混淆文件名，成功与失败后均无临时残留");
    }
}
