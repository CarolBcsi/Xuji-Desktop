using System.Text;
using Xuji.Core;

public static class CaptureImportTests {
    public static void Run(string temp,Action<bool,string> check){
        var folder=Directory.CreateDirectory(Path.Combine(temp,"pages-"+Guid.NewGuid().ToString("N"))).FullName;
        var file=Path.Combine(folder,"page.csv");var tsv=Path.Combine(folder,"members.tsv");
        const string at="2026-12-15T12:00:00+08:00";
        const string prefix="301,"+at+",";
        const string first=prefix+"1,2,3,100,BV0000000100,a1,1,2,55,公开";
        const string second=prefix+"1,2,3,101,BV0000000101,a1,1,3,55,-30";
        const string last=prefix+"2,2,3,102,BV0000000102,a1,1,1,55,0";
        const string member=prefix+"55,a1,1,2,";
        const string none=prefix+"88,a2,1,0,,";
        const string secret="sensitive-test-only";
        string Page(params string[] content)=>CaptureImport.PageHeader+"\r\n"+string.Join("\r\n",content)+"\r\n";
        string Group(params string[] content)=>(CaptureImport.CollectionHeader+"\n"+string.Join("\n",content)).Replace(',','\t');
        bool Reject(string text,bool group=false){
            var input=group?tsv:file;
            File.WriteAllText(input,text,new UTF8Encoding(false));
            try{if(group)CaptureImport.ReadCollection(input);else CaptureImport.ReadPage(input);return false;}
            catch(InvalidDataException ex){return !ex.Message.Contains(secret);}
        }
        var csv=Page(first,second);
        File.WriteAllText(file,csv,new UTF8Encoding(true));
        var before=File.ReadAllBytes(file);
        var a=CaptureImport.ReadPage(file);
        check(a is {Page:1,PageCount:2,Total:3,Account:"301"}&&a.Captured.Offset==TimeSpan.FromHours(8)&&
            a.Videos.Select(v=>v.State).SequenceEqual(new[]{"public","review"})&&before.SequenceEqual(File.ReadAllBytes(file)),
            "05-27 Excel UTF-8 BOM 档案 CSV 只读导入并规范状态");
        File.WriteAllText(file,Page(last).Replace("\r\n","\n").Replace("BV0000000102","\"BV0000000102\""));
        var b=CaptureImport.ReadPage(file);
        check(b.Page==2&&b.Videos.Single().Aid==102,"05-27 UTF-8 无 BOM、LF 和标准引号单元格");
        File.WriteAllText(tsv,Group(member+"2,100",member+"1,102"),new UTF8Encoding(true));
        var collection=CaptureImport.ReadCollection(tsv);
        check(collection.Members.SequenceEqual(new long[]{102,100}),"05-27 TSV 按明确位置而非文件行序还原成员");
        File.WriteAllText(tsv,Group(none));
        var empty=CaptureImport.ReadCollection(tsv);
        check(empty.Count==0&&empty.Members.Length==0,"05-27 明确空合集声明");
        check(ArchiveCapture.Evaluate("301",2,[b,a],[empty,collection],a.Captured.AddMinutes(1)).Complete,
            "05-27 两页档案与两份合集可合并核验");
        check(Reject(Group(none,none),true)&&Reject(Group(none+"101"),true)&&Reject(Group(member+"1,100"),true),
            "05-27 空合集冒充明细、重复声明及缺少成员拒绝");
        check(Reject(Group(member+"1,100",member+"1,102"),true)&&Reject(Group(member+"1,100",member+"2,100"),true)&&
            Reject(Group(member+"3,100",member+"2,102"),true),"05-27 拒绝位置重复、AID 重复和越界");
        check(Reject(Group(member+"1,100",member.Replace("a1","a2")+"2,102"),true)&&
            Reject(Page(first,last))&&Reject(Page(first,second.Replace("301,","302,"))),"05-27 不拼接跨账号、跨页或混合集合");
        check(Reject(Page(first,first))&&Reject(Page(first,second.Replace("BV0000000101","BV0000000100")))&&
            Reject(Page(first,second.Replace(",1,3,55,",",1,2,55,"))),"05-27 不接受重复 ID 及同集多版本");
        check(Reject(Page(first.Replace(at,"2026-12-15T12:00:00")))&&Reject(Page(first.Replace("1,2,3,100","3,2,3,100")))&&
            Reject(Page(first.Replace("1,2,3,100","1,1,3,100")))&&Reject(Page(first.Replace("1,2,3,100","1,2,200001,100"))),
            "05-27 无时区、页码越界和计数冲突拒绝");
        check(Reject(Page(first.Replace("100,BV","0100,BV")))&&Reject(Page(first.Replace("BV0000000100","AV01")))&&
            Reject(Page(first.Replace("公开","未知")))&&Reject(Page(first.Replace("a1","番名"))),"05-27 站点 ID、双 ID 和状态逐字段校验");
        check(Reject(Page(first).Replace("状态","状态,其他").Replace("公开","公开,"+secret))&&
            Reject(Page(first).Replace("状态","AID"))&&Reject(Page(first).Replace("AID,BVID","BVID,AID")),
            "05-27 额外、重复、调序列拒绝，错误不回显原始数据");
        check(new[]{"=1+2","+3","@SUM(A1)","-3","\"=1+2\"","'001","\"abc"}.All(value=>Reject(Page(first.Replace("a1",value))))&&
            Reject(Page(first.Replace("公开","-30+1"))),"05-27 公式、非法引号和伪装负数状态拒绝");
        check(Reject(CaptureImport.PageHeader)&&Reject(csv+"\r\n")&&Reject(csv.Replace(',','\t')),"05-27 空明细、额外空行和错误分隔符拒绝");
        bool Invalid(string path){
            try{CaptureImport.ReadPage(path);return false;}catch(InvalidDataException ex){return !ex.Message.Contains(secret);}
        }
        File.WriteAllText(file,csv,Encoding.Unicode);
        var wrong=Invalid(file);
        File.WriteAllBytes(file,[0xff,0xd8,0x80]);
        check(wrong&&Invalid(file),"05-27 UTF-16 BOM 和损坏 UTF-8 拒绝");
        check(Invalid(Path.Combine(folder,secret+".txt"))&&Invalid(Path.Combine(folder,secret+".csv"))&&Invalid("relative.csv"),
            "05-27 路径和扩展名受限，读取失败不暴露路径");
    }
}
