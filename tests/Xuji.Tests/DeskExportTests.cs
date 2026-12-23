using System.Text.Json;
using Xuji.Core;

public static class DeskExportTests {
    public static void Run(string temp,Action<bool,string> check){
        void Test(bool ok,string name)=>check(ok,"工作台导出 · "+name);
        var root=Directory.CreateDirectory(Path.Combine(temp,"export-"+Guid.NewGuid().ToString("N"))).FullName;
        var target=Directory.CreateDirectory(Path.Combine(root,"汇总")).FullName;
        string FileFor(string leaf)=>Path.Combine(target,leaf);
        using var db=new Store(Path.Combine(root,"offline.db"));
        if(Store.InstalledVersion is string version)db.ActivateRelease(version);
        const string show="PrivateId39",site="PrivateSource39",title="PrivateTitle39";
        var now=DateTimeOffset.UtcNow.AddMinutes(-1);
        var detail=new SiteDetail(show,title,1,"日本",2,"ok",[1,2,3,4,5],[1,2,4],[],[],[]);
        db.RecordScan(new(site,"main",now,[1,2,3,4,5,6,7],[detail]),now);
        db.ConfirmDiscovery(site,show,1,now);
        var report=db.ReadDesk(show,1);
        var control=db.Control();
        var count=db.Events().Count;
        var output=FileFor("进度.JSON");
        db.ExportDesk(report,output);
        var text=File.ReadAllText(output);
        using var json=JsonDocument.Parse(text);
        var data=json.RootElement;
        var rows=data.GetProperty("rows").EnumerateArray().ToArray();
        Test(data.GetProperty("format").GetString()=="xuji-season-desk-v1"&&
            data.GetProperty("season").GetInt32()==1&&rows.Length==5&&
            rows[2].GetProperty("gap").GetString()=="缺口"&&rows[4].GetProperty("gap").GetString()=="新增"&&
            rows.All(x=>!x.GetProperty("received").GetBoolean()&&!x.GetProperty("archivePublic").GetBoolean()&&
                !x.GetProperty("simulatedReadback").GetBoolean())&&
            data.GetProperty("metrics").GetArrayLength()==report.Metrics.Length,
            "按集导出缺口、新增和汇总，不把库存当接收或线上回执");
        Test(new[]{site,show,title,report.Revision,"revision","origin","provider","http:", "https:", "account", "route", "intakeId","renderId"}
            .All(value=>!text.Contains(value,StringComparison.OrdinalIgnoreCase)),
            "导出剔除身份、来源、凭据、路径与原始任务号");
        bool Refused(DeskReport prior,string file){
            try{db.ExportDesk(prior,file);return false;}
            catch(Exception ex)when(ex is InvalidDataException or IOException or InvalidOperationException){return true;}
        }
        Test(Refused(report,output)&&File.ReadAllText(output)==text,"同名不覆盖，保存失败保留原文件");
        Test(Refused(report with{Title="伪造标题"},FileFor("标题.json"))&&
            Refused(report with{Rows=report.Rows.Select(r=>r with{Completed=true}).ToArray()},FileFor("明细.json"))&&
            Refused(report with{Metrics=[]},FileFor("汇总.json")),"拒绝伪造抬头、逐集状态和汇总");
        Test(new[]{"错误.csv","x.json:ads.json","NUL.json","..\\越界.json","x\u202E.json","a~1.json"}
            .All(name=>Refused(report,FileFor(name)))&&Refused(report,"相对.json"),
            "拒绝伪扩展名、数据流、设备名、路径跳转、方向控制字符和短名称");
        var legacy=Directory.CreateDirectory(Path.Combine(root,"模拟旧目录","重构交接")).FullName;
        Test(Refused(report,Path.Combine(legacy,"禁止.json"))&&!Directory.EnumerateFileSystemEntries(legacy).Any(),
            "模拟旧目录标记拦截，无落盘副作用");
        Test(control==db.Control()&&count==db.Events().Count&&db.Intakes().Count==0,
            "脱敏导出不启动队列、不写事件、不登记任务");
        db.SetPermission(show,"tracking",true);
        Test(Refused(report,FileFor("过期.json"))&&Directory.EnumerateFileSystemEntries(target).Single()==output,
            "权限更新后旧预览不可保存，所有拒绝路径均无临时文件");
    }
}
