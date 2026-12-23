using System.Text;
using Xuji.Core;

public static class AniChLoginTests {
    static List<byte> Var(int n){var o=new List<byte>();uint v=(uint)n;while(v>=0x80){o.Add((byte)(v|0x80));v>>=7;}o.Add((byte)v);return o;}
    static List<byte> Len(List<byte> b){var o=Var(b.Count);o.AddRange(b);return o;}
    static List<byte> Str(int field,string value){var bytes=Encoding.UTF8.GetBytes(value);var o=Var(bytes.Length);o.Insert(0,(byte)(field<<3|2));o.AddRange(bytes);return o;}
    public static void Run(Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"AniCh 登录 · "+label);
        var user=new List<byte>();
        user.AddRange(Str(1,"https://example.com/avatar/very/long/path/that/must/not/be_used_as_the_account_name.png"));
        user.AddRange(Str(2,"me@example.com"));
        user.AddRange(Str(3,"小明"));
        var inner=new List<byte>{0x0a};
        inner.AddRange(Len(user));
        inner.AddRange(Str(2,"tok-123"));
        var body=new List<byte>{0x08,0x00};
        body.AddRange(Str(2,"ok"));
        body.Add(0x1a);
        body.AddRange(Len(inner));
        var parsed=AniChClient.ParseLogin(body.ToArray(),"typed@example.com");
        Test(parsed.Ok&&parsed.Token=="tok-123"&&parsed.User=="小明","protobuf 登录响应读取令牌与昵称");
        var failed=new List<byte>{0x08,0x01};
        failed.AddRange(Str(2,"密码错误"));
        var bad=AniChClient.ParseLogin(failed.ToArray(),"typed@example.com");
        Test(!bad.Ok&&bad.Token==""&&bad.Message=="密码错误","失败响应不返回令牌");
        var json=AniChClient.ParseLogin(Encoding.UTF8.GetBytes("""{"error":false,"message":"","body":{"token":"tok-json","user":{"name":"小红"}}}"""),"typed@example.com");
        Test(json.Ok&&json.Token=="tok-json"&&json.User=="小红","JSON 登录响应");
        var longName=AniChClient.ParseLogin(Encoding.UTF8.GetBytes("{\"error\":false,\"body\":{\"token\":\"t\",\"user\":{\"name\":\""+new string('x',200)+"\"}}}"),"typed@example.com");
        Test(longName.Ok&&longName.User=="typed@example.com","昵称过长时回退到输入账号");
        var empty=AniChClient.ParseLogin(Encoding.UTF8.GetBytes("""{"error":true,"message":"unauthorized","body":{}}"""),"typed@example.com");
        Test(!empty.Ok&&empty.Message=="unauthorized","未授权响应");
    }
}


