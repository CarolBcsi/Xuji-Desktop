using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal sealed class NativeBatchChecks(ArchiveRemoval[] targets,int code):HttpMessageHandler {
    int nav,detail,submitted;
    static HttpResponseMessage Reply(object payload)=>new(HttpStatusCode.OK){
        Content=new StringContent(JsonSerializer.Serialize(payload))};
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var path=request.RequestUri!.AbsolutePath;
        if(request.Method==HttpMethod.Get&&path=="/x/web-interface/nav"){
            nav++;return Task.FromResult(Reply(new{code=0,data=new{isLogin=true,mid=99,uname="离线回归"}}));
        }
        if(request.Method==HttpMethod.Get&&path=="/x/vupre/web/archive/view"){
            var row=targets[detail++].Row;
            return Task.FromResult(Reply(new{code=0,data=new{archive=new{mid=99,aid=row.Aid,bvid=row.Bvid,
                title=row.Title,state=row.State}}}));
        }
        if(request.Method!=HttpMethod.Post||path!="/x/vu/web/archive/del")throw new Exception("unexpected request");
        submitted++;
        return Task.FromResult(code>0?new HttpResponseMessage((HttpStatusCode)code):Reply(new{code}));
    }
    internal static async Task Run(ArchiveRemoval[] pair,CreatorDirectory directory,Action<bool,string> check){
        foreach(int code in new[]{403,412,429,-352,-101,-403}){
            using var endpoint=new NativeBatchChecks(pair,code);
            using var client=new NativeCreator(endpoint,endpoint);
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(99,"离线回归"));
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,directory);
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(client)!;
            jar.Add(new Uri("https://api.bilibili.com"),new Cookie("bili_jct","test-only"));
            bool normalReturn=false,blocked=false;
            try{
                var notes=await CreatorWorkspace.ProcessSelectedAsync(pair,99,directory,()=>{},
                    (target,_)=>client.DeleteOwnAsync(target,directory,()=>{},CancellationToken.None),CancellationToken.None);
                normalReturn=notes[0].Contains("-403")&&notes[1].StartsWith("未轮到");
            }catch(InvalidDataException ex){
                blocked=code==-101?NativeCreator.NeedsLogin(ex):NativeCreator.RequiresPause(ex);
            }
            check(endpoint.nav==1&&endpoint.detail==1&&endpoint.submitted==1&&
                (code==-403?normalReturn&&!blocked:blocked&&!normalReturn),
                $"原生批量删除 {code} · 仅一条删除，登录或验证中止冒泡，单稿拒绝可回读");
        }
    }
}
