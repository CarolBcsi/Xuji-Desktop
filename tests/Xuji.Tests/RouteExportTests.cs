using Xuji.Core;

public static class RouteExportTests {
    public static void Run(string temp,string fixture,string ffmpeg,Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"选源导出 · "+label);
        static bool Rejects<T>(Action action) where T:Exception {
            try{action();return false;}
            catch(Exception ex) when(ex is T){return true;}
        }
        using var s=new RouteSandbox(temp,fixture,ffmpeg);
        var report=s.Report();
        var folder=Directory.CreateDirectory(Path.Combine(temp,"routes-"+Guid.NewGuid().ToString("N"))).FullName;
        string FileFor(string name)=>Path.Combine(folder,name);
        Test(report.Filter("全部").Select(x=>x.Source).SequenceEqual([s.FlowId,s.FlowId,"FSDM",s.FlowId,"AniCh"])&&
            report.Filter("回落").Select(x=>x.Episode).SequenceEqual([3,5])&&
            report.Filter("回落",3).Single().Source=="FSDM"&&report.Filter("回落",2).Length==0,
            "按已关联来源逐集回落，集号与类别取交集");
        Test(new[]{"无来源","有附件","可投递","可镜像"}.All(group=>report.Filter(group).Length==0)&&
            Rejects<ArgumentException>(()=>report.Filter("未知")),"停机观察不等于收件许可，拒绝未知筛选");
        var options=s.Db.ExplainRoute(report,2);
        Test(options.Select(x=>x.Source).SequenceEqual(report.Sources.Select(x=>x.Id))&&
            options.Single(x=>x.Winner).Source==s.FlowId&&options.Single(x=>x.Source=="FSDM").Reason=="备选"&&
            !options.Any(x=>x.Mirror),"第二集展示完整顺序、简中首选和原站备选，不暗示附件权限");
        var fallback=s.Db.ExplainRoute(report,3);
        Test(fallback.Single(x=>x.Winner).Source=="FSDM"&&fallback.Single(x=>x.Source==s.FlowId).Reason.Contains("缺失")&&
            Rejects<ArgumentException>(()=>s.Db.ExplainRoute(report,999)),
            "第三集说明首选缺集原因，不为不存在的集号生成解释");
        var proposed=s.Db.PreviewRouteOrder(report,[],"FSDM").Proposed;
        Test(proposed.Filter("无来源").Select(x=>x.Episode).SequenceEqual([1,4,5])&&
            proposed.Filter("待核对",1).Single().Changed&&proposed.Filter("回落").Length==0&&
            Rejects<InvalidOperationException>(()=>s.Db.ExplainRoute(proposed,2)),
            "固定原站的预览保留失源分集，不把草稿当作已保存选源");

        const string header="季号,集号,缺口,首选来源,附件来源,来源变化,回落,可投递,可镜像,待核对,范围";
        string csv=FileFor("全季.CSV");
        Store.ExportRouteReview(csv,report);
        byte[] original=File.ReadAllBytes(csv);
        var lines=File.ReadAllLines(csv);
        Test(original.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})&&lines.Length==6&&lines[0]==header&&
            File.ReadAllText(csv)==string.Join("\r\n",lines)+"\r\n"&&lines.Skip(1).All(x=>x.Split(',').Length==11),
            "筛选后仍导出完整五集，表头、列数、UTF-8 BOM 和换行可复核");
        Test(lines.Skip(1).Select(x=>x.Split(',')[3]).SequenceEqual(["xfdmnext","xfdmnext","原站 FSDM","xfdmnext","AniCh 备选"])&&
            lines[3].Contains(",原站 FSDM,—,否,是,否,否,")&&lines.Skip(1).All(x=>x.EndsWith(",离线来源快照")),
            "逐集标明标准来源、回落和离线范围，未见附件保持空缺");
        Test(Rejects<IOException>(()=>Store.ExportRouteReview(csv,proposed))&&
            File.ReadAllBytes(csv).SequenceEqual(original)&&Directory.GetFileSystemEntries(folder).Length==1,
            "同名冲突不覆盖已有摘要且不遗留临时文件");

        const string untrusted="=private,\r\n+hidden";
        var hostile=report.Rows[0] with{Source=untrusted,Provider=untrusted,Attachment=untrusted,Gap=untrusted,
            Line=untrusted,Reason=untrusted,Before=untrusted,Origin=untrusted,Next=untrusted,
            Changed=true,Alternative=false,CanReceive=true,CanMirror=true,Review=false};
        var hidden=report with{Title=untrusted,Show=untrusted,Policy=untrusted,Pin=untrusted,Stamp=untrusted,Catalog=untrusted,
            Rows=[hostile,hostile with{Episode=2,Source="",Attachment="—",CanReceive=false,CanMirror=false,Review=true}]};
        string clean=FileFor("脱敏.csv");
        Store.ExportRouteReview(clean,hidden);
        Test(hidden.Filter("有附件").Single()==hostile&&hidden.Filter("可投递").Single()==hostile&&
            hidden.Filter("可镜像").Single()==hostile&&File.ReadAllLines(clean).SequenceEqual([header,
            "1,1,未核实,自定义来源,自定义来源,是,否,是,是,否,离线来源快照",
            "1,2,未核实,—,—,是,否,否,否,是,离线来源快照"]),
            "构造带公式、分隔符和换行的字段，仅输出允许的来源标签与标志");
        string invalid=FileFor("无效.csv");
        Test(new[]{report with{Season=0},report with{Rows=[]},report with{Rows=[hostile,hostile]},
            report with{Rows=[hostile with{Episode=100000}]}}.All(r=>Rejects<InvalidDataException>(()=>Store.ExportRouteReview(invalid,r)))&&
            !File.Exists(invalid),"季号越界、空表、重复集和非法集号均不产生文件");
        Test(new[]{"摘要.txt","COM1.csv"," 摘要.csv","摘\u202e要.csv","测试~1.csv"}.All(name=>
            Rejects<InvalidDataException>(()=>Store.ExportRouteReview(FileFor(name),report)))&&
            Directory.GetFileSystemEntries(folder).Length==2&&s.Report().Stamp==report.Stamp,
            "拒绝误导扩展名、设备名和伪装文件名，读取与导出不修改来源快照");
    }
}
