using System.Text;
using Xuji.Core;

public static class AniChTests {
    public static void Run(Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"AniCh · "+label);
        var request=Proto.Strings((1,"user@example.com"),(2,"p@ss"));
        var fields=Proto.Read(request).ToArray();
        Test(fields.Length==2&&fields[0].Field==1&&fields[0].Wire==2&&Proto.Text(fields[0].Bytes)=="user@example.com"&&
            fields[1].Field==2&&Proto.Text(fields[1].Bytes)=="p@ss","登录请求按字段顺序编码");
        var nested=new List<byte>{0x0a,0x02,0x08,0x2a,0x12,0x03,(byte)'a',(byte)'b',(byte)'c',0x1a,0x02,0x08,0x01};
        var read=Proto.Read(nested.ToArray()).ToArray();
        Test(read.Length==3&&read[0].Field==1&&read[0].Wire==2&&Proto.Read(read[0].Bytes).Single().Number==42&&
            Proto.Text(read[1].Bytes)=="abc"&&read[2].Field==3&&read[2].Wire==2,"读取变长、嵌套与数值字段");
        Test(!Proto.Read([0x0a,0x05,0x01]).Any(),"截断的字段不产生结果");
        var url="https://cdn.example.com/a/1.m3u8?token=x";
        var plain=Convert.ToBase64String(Encoding.UTF8.GetBytes(url));
        Test(AniChClient.DecodeUrl(plain[..3]+"Z"+plain[3..])==url,"播放地址还原");
        Test(AniChClient.DecodeUrl("abc")==""&&AniChClient.DecodeUrl("!!!!")=="","无效地址返回空");
        var lines=AniChClient.Lines(Encoding.UTF8.GetBytes("""{"data":[{"url":"YWJj","sort":2,"type":"hls","caption":"线路A"},{"caption":"无地址"}]}"""));
        Test(lines.Length==1&&lines[0].Caption=="线路A"&&lines[0].Type=="hls"&&lines[0].Sort==2&&lines[0].Url=="YWJj","线路列表只保留有地址的条目");
        try{AniChClient.Lines(Encoding.UTF8.GetBytes("""{"error":true}"""));Test(false,"错误响应不产生线路");}
        catch(InvalidDataException){Test(true,"错误响应不产生线路");}
    }
}

