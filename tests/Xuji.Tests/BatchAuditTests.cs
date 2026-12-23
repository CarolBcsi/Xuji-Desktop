using System.Text;
using Xuji.Core;

public static class BatchAuditTests {
    public static Task Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"audit-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(folder,"镜像记录.CSV");
        var first=new DateTimeOffset(2026,2,3,12,34,56,TimeSpan.FromHours(8));
        var digest=new string('B',64);
        const string hidden="DO_NOT_EXPORT";
        MirrorJob Job(int episode,string source){
            var route=new SourceRoute("X36",2,episode,source,hidden,"=1+1",hidden,0,true){Line=hidden};
            var gap=new DiscoveryEpisode(hidden,"X36",2,episode,hidden,first);
            var ticket=new ArrivalTicket(gap,hidden,hidden,4,5,6);
            var offer=new MirrorOffer(route,gap,6,@"C:\DO_NOT_EXPORT\one.mp4","https://site.invalid/movie",digest,
                new string('C',64),8000000000,ticket);
            return new(episode+10,offer,true,"退避","=1+1,\n"+hidden,400,0,1,first.AddHours(1),0);
        }
        var later=Job(5,"-AF36");
        var earlier=Job(3,"AniCh") with{State="已交接",IntakeId=101,Received=8000000000,Resumed=200,Retry=null};
        var batch=new BatchHistory(2,"X36",2,false,true,first,[later,earlier]);
        void Test(bool ok,string label)=>check(ok,"批量镜像核对表 · "+label);
        BatchAudit.SaveNew(file,batch);
        var bytes=File.ReadAllBytes(file);
        var text=File.ReadAllText(file);
        var lines=text.Split("\r\n");
        Test(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)&&lines.Length==4&&lines[0]==BatchAudit.Header&&lines[3]=="",
             "Excel UTF-8 BOM、CRLF、单行表头和两条明细");
        var a=lines[1].Split(',');var b=lines[2].Split(',');
        Test(a.Length==19&&b.Length==19&&a[4]=="3"&&a[5]=="AniCh"&&a[7]=="是"&&a[9]=="已交接"&&a[10]=="101"&&
             a[13]==""&&a[14]=="8000000000"&&a[16]=="200"&&a[17]==digest&&a[18]==earlier.Offer.TailDigest,
             "按集号排序，保留本机接收号、模拟授权、64 位大小、复用字节与双指纹");
        Test(b[4]=="5"&&b[5]=="'-AF36"&&b[9]=="退避"&&b[10]==""&&b[11]==first.ToString("O")&&b[12]=="1"&&
             b[13]==first.AddHours(1).ToString("O"),"负号前缀转文本，未交接不填接收号，首见与重试保留时区");
        Test(!text.Contains(hidden)&&!text.Contains("https:")&&!text.Contains("=1+1")&&!text.Contains("C:"),
             "不写目录、地址、账户、标题、线路、来源展示名和备注");
        bool blocked=false;
        try{BatchAudit.SaveNew(file,batch with{Id=9});}catch(IOException){blocked=true;}
        Test(blocked&&bytes.SequenceEqual(File.ReadAllBytes(file))&&Directory.GetFiles(folder).Length==1,
             "不覆盖原文件，失败后不残留临时文件");
        void Deny(string name,BatchHistory candidate,string label){
            bool denied=false;
            try{BatchAudit.SaveNew(Path.Combine(folder,name),candidate);}catch(InvalidDataException){denied=true;}
            Test(denied&&Directory.GetFiles(folder).Length==1,label);
        }
        foreach(var name in new[]{"错格式.json","NUL.csv","A~1.csv","run.csv:data.csv",Path.Combine("..","x.csv")})
            Deny(name,batch,"拒绝无效目标 "+name);
        Deny("x.csv",batch with{Jobs=[]},"拒绝空批次");
        Deny("x.csv",batch with{Jobs=[later,later with{Id=100}]},"拒绝重复集号");
        Deny("x.csv",batch with{Jobs=[earlier,later with{State="=1+1"}]},"状态字段不能注入公式，整批不落盘");
        Deny("x.csv",batch with{Jobs=[Job(3,"+X")]},"拒绝带运算符的来源");
        Deny("x.csv",batch with{Jobs=[later with{Offer=later.Offer with{Digest=new string('=',64)}}]},"校验摘要格式");
        Deny("x.csv",batch with{Season=3},"拒绝混季");
        Deny("x.csv",batch with{Full=true},"整部补全不得标记模拟投递授权");
        BatchAudit.SaveNew(Path.Combine(folder,"整部.csv"),batch with{Full=true,Bind=false,Jobs=[later with{Bind=false}]});
        Test(File.ReadAllText(Path.Combine(folder,"整部.csv")).Contains(",整部补全,否,"),"整部补全仅准备");
        return Task.CompletedTask;
    }
}
