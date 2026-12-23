using System.Globalization;
using System.Text;
using Xuji.Core;

public static class EpisodeExportTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"episodes-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(root,"逐集证据.csv");
        var captured=DateTimeOffset.Parse("2026-12-15T10:01:02.123+08:00",CultureInfo.InvariantCulture);
        var gap=new EpisodeCell(3,true,false,false,"清单未见","不适用","核对,第\"3\"集","缺口",true);
        var first=new EpisodeCell(1,true,true,true,"公开","顺序一致","已公开且入集，不重传","已有",false){
            Aid=100,Bvid="BV0000000100",Collection="55",Current=1,Proposed=1
        };
        var tail=gap with{Episode=5,Kind="新增",Action="尾部新增"};
        EpisodeCell[] data=[tail,gap,first];
        void Write(string destination,EpisodeCell[] rows,string site="Main",string id="a1",string status="可信")=>
            EpisodeExport.Write(destination,site,id,1,status,captured,rows);
        Write(path,data);
        var bytes=File.ReadAllBytes(path);
        var lines=File.ReadAllLines(path,new UTF8Encoding(true,true));
        check(bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})&&lines.Length==4&&lines[0]==EpisodeExport.Header&&
            lines[0].Split(',').Length==20,"03-15 逐集导出 UTF-8 BOM 及中文表头");
        check(lines[1].StartsWith("\"Main\",\"a1\",1,1,有,有,有,")&&lines[2].StartsWith("\"Main\",\"a1\",1,3,")&&
            lines[3].StartsWith("\"Main\",\"a1\",1,5,")&&data[0].Episode==5,"03-15 保留离散集号，按数值排序，不改写原列表");
        check(lines.Skip(1).All(line=>line.Contains(captured.ToString("O",CultureInfo.InvariantCulture))&&line.Contains("离线核对")&&line.Contains("可信")),
            "03-15 逐行标记采集时间、时区、证据状态和离线性");
        check(lines[1].Contains(",100,BV0000000100,55,1,1,")&&lines[1].Contains(",已有,否,")&&
            lines[2].Contains(",缺口,是,")&&lines[3].Contains(",新增,是,"),"03-15 导出稿件双 ID、合集位置、缺口和新增");
        check(lines[2].Contains("\"核对,第\"\"3\"\"集\""),"03-15 逗号与双引号安全转义");
        static bool Reject(Action action){
            try{action();return false;}catch(Exception ex)when(ex is InvalidDataException or IOException or ArgumentException){return true;}
        }
        check(Reject(()=>Write(path,[gap]))&&bytes.SequenceEqual(File.ReadAllBytes(path)),"03-15 禁止覆盖已有逐集表");
        var invalid=Path.Combine(root,"invalid.csv");
        check(Reject(()=>Write(invalid,[]))&&Reject(()=>Write(invalid,[first,first]))&&
            Reject(()=>Write(invalid,[gap with{Episode=0}]))&&Reject(()=>Write(invalid,[gap with{Episode=100000}])),
            "03-15 空列表、重复集号和越界集号拒绝");
        check(Reject(()=>Write(invalid,[gap],site:"=1+1"))&&Reject(()=>Write(invalid,[gap],id:"-1"))&&
            Reject(()=>Write(invalid,[gap],status:" ＋SUM(1)"))&&Reject(()=>EpisodeExport.Write(invalid,"Main","a1",0,"可信",captured,[gap]))&&
            Reject(()=>EpisodeExport.Write(invalid,"Main","a1",1,"可信",default,[gap])),"03-15 身份、证据时间及公式前缀校验");
        check(new[]{"=1+2","@SUM(1,2)","-4+2"," +1","\t=1","\u200b=1","一行\r\n另一行","＝1+1"}.All(value=>
            Reject(()=>Write(invalid,[first,gap with{Action=value}]))),"03-15 公式、控制符、全角及不可见前缀拒绝");
        check(Reject(()=>Write(invalid,[first with{Bvid="=123"}]))&&Reject(()=>Write(invalid,[first with{Collection="=55"}]))&&
            Reject(()=>Write(invalid,[first with{Proposed=0}]))&&Reject(()=>Write(invalid,[first with{Membership="@SUM()"}])),
            "03-15 稿件标识、合集位置和状态拒绝非法值");
        check(Reject(()=>Write("relative.csv",[first]))&&Reject(()=>Write(Path.Combine(root,"bad.txt"),[first]))&&
            Reject(()=>Write(Path.Combine(root,"bad.csv:extra.csv"),[first])),"03-15 路径必须为固定盘新 CSV，拒绝旁路数据流");
        check(!File.Exists(invalid)&&Directory.GetFiles(root).Length==1,"03-15 导出失败不留下半份 CSV 或临时文件");
    }
}
