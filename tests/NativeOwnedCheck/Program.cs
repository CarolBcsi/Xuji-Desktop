using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;
foreach(string scenario in new[]{"ok","other","changed","different","blocked","timeout","redirect","missing","cancel","denied","wrongtitle","wrongbv"}){
    var row=new DirectoryVideo(11,"BV0000000011","回归测试",-4,"已锁定");
    var data=new CreatorDirectory(DateTimeOffset.UtcNow,[row],[],1);
    var selection=new ArchiveRemoval(99,NativeArchive.Directory(data).Videos.Single());
    var service=new MockService(scenario);
    using var client=new NativeCreator(service,service);
    typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(99,"测试"));
    typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,data);
    var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;
    if(scenario!="missing")jar.Add(new Uri("https://api.bilibili.com"),new Cookie("bili_jct","local_test_only"));
    bool ok=false;
    try{await client.DeleteOwnAsync(selection,data,()=>{},new CancellationToken(scenario=="cancel"));ok=true;}
    catch(Exception x)when(x is InvalidDataException or OperationCanceledException){}
    int expected=scenario is "ok" or "denied" or "timeout" or "redirect" or "blocked"?1:0;
    if(ok!=(scenario=="ok")||service.Writes!=expected)throw new Exception(scenario);
    Console.WriteLine($"PASS {scenario} writes={service.Writes}");
}
sealed class MockService(string mode):HttpMessageHandler {
    public int Writes;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
        object data;
        if(r.Method==HttpMethod.Get&&r.RequestUri!.AbsolutePath.EndsWith("/nav"))data=new{isLogin=true,mid=mode=="other"?12:99,uname="测试"};
        else if(r.Method==HttpMethod.Get&&r.RequestUri!.AbsolutePath.EndsWith("/archive/view"))data=new{archive=new{mid=mode=="different"?11:99,aid=11,bvid=mode=="wrongbv"?"BV0000000012":"BV0000000011",title=mode=="wrongtitle"?"异稿":"回归测试",state=mode=="changed"?0:-4}};
        else{
            if(r.Method!=HttpMethod.Post||r.RequestUri!.AbsoluteUri!="https://api.bilibili.com/x/vu/web/archive/del"||
                await r.Content!.ReadAsStringAsync(ct)!="aid=11&csrf=local_test_only")throw new Exception("unexpected request");
            Writes++;
            if(mode=="timeout")throw new TaskCanceledException();
            if(mode=="redirect")return new(HttpStatusCode.Found);
            if(mode=="blocked")return new(HttpStatusCode.Forbidden);
            data=new{};
        }
        return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=mode=="denied"&&Writes>0?-403:0,data}))};
    }
}
