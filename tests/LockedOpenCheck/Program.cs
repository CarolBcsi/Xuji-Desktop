using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Core;

var videos=new[]{new DirectoryVideo(11,"BV0000000011","第一话",-4,"已锁定"),new DirectoryVideo(12,"BV0000000012","第二话",-4,"已锁定")};
var directory=new CreatorDirectory(DateTimeOffset.UtcNow,videos,[],1);
var targets=NativeArchive.Directory(directory).Videos.Select(v=>new ArchiveRemoval(99,v)).ToArray();
foreach(var (mode,writes,first) in new (string,int,string)[]{
    ("成功",2,"已受理"),("重复选择",0,"未提交"),("跨账号",0,"未提交"),("授权跨号",0,"未提交"),("缺失",0,"未提交"),
    ("非锁定",0,"未提交"),("开放",0,"未提交"),("退回",0,"未提交"),("冲突",0,"未提交"),("标题",0,"未提交"),
    ("编号",0,"未提交"),("播放器编号",0,"未提交"),("重复",0,"未提交"),("取消",0,"未提交"),("失效",0,"未提交"),("权限",0,"未提交"),
    ("转址",1,"结果未明"),("超时",1,"结果未明"),("拒绝",1,"平台拒绝"),("状态变化",1,"已受理"),("未确认",1,"结果未明")
}){
    using var handler=new Offline(mode,videos);
    using var cts=new CancellationTokenSource();
    var batch=mode switch{"重复选择"=>new[]{targets[0],targets[0]},"非锁定"=>[targets[0],targets[1] with{Row=targets[1].Row with{State=0}}],_=>targets};
    if(mode=="取消")cts.Cancel();
    var reply=await CreatorOpenClient.CheckLockedOffline(handler,batch,mode=="跨账号"?100:99,directory,()=>{
        if(mode=="失效"&&handler.Reads>0)throw new InvalidOperationException("secret-never-shown");
    },cts.Token);
    if(handler.Error!=null||reply.Length!=2||handler.Writes!=writes||!reply[0].StartsWith(first)||
        mode=="成功"&&!reply[1].StartsWith("已受理")||mode=="状态变化"&&!reply[1].StartsWith("未提交")||
        mode is not ("成功" or "状态变化")&&!reply[1].StartsWith("未轮到")||
        reply.Any(r=>r.Contains("secret")||r.Contains("offline")))throw new Exception($"{mode} {string.Join(";",reply)} {handler.Error}");
    Console.WriteLine($"PASS {mode} · {handler.Writes} 次模拟提交");
}
foreach(var (state,label,remote,approved) in new (int,string,string,bool)[]{
    (0,"开放浏览","添加",true),(-2,"已退回","添加",true),(-50,"仅自己可见","添加",true),
    (-30,"审核中","添加",true),(-60,"转码中","添加",true),(-6,"处理中","添加",true),
    (0,"稿件流量受到影响","添加",true),(0,"开放浏览","限流",false),
    (0,"开放浏览","状态缺失",false),(-30,"审核中","编号",false),(-999,"待核","添加",false),
    (-2,"已退回","授权跨号",false),(-2,"已退回","缺稿件编号",false),(-2,"已退回","标题",false)
}){
    var sample=directory with{Videos=[videos[0],videos[1] with{State=state,Reason=label}]};
    var batch=NativeArchive.Directory(sample).Videos.Select(v=>new ArchiveRemoval(99,v)).ToArray();
    using var transport=new Offline(remote,sample.Videos);
    var reply=await CreatorOpenClient.CheckLockedOffline(transport,batch,99,sample,()=>{},lockedOnly:false);
    if(transport.Error!=null||transport.Writes!=(approved?2:0)||approved!=reply.All(x=>x.StartsWith("已受理")))
        throw new InvalidDataException($"{state} {label} {remote} {string.Join(" ",reply)}");
    using var strict=new Offline(remote,sample.Videos);
    await CreatorOpenClient.CheckLockedOffline(strict,batch,99,sample,()=>{});
    if(strict.Writes!=0)throw new Exception("锁定专用误提交");
    Console.WriteLine($"PASS 混选 {label} {remote} · 模拟提交 {transport.Writes}，锁定专用零提交");
}
using(var guarded=CreatorOpenClient.Create("offline","offline","offline")){
    try{await guarded.PostAsync("https://example.invalid/no-post",new StringContent(""));throw new Exception("未拒绝写操作");}
    catch(InvalidOperationException){Console.WriteLine("PASS 只读客户端拒绝写操作");}
}

sealed class Offline(string mode,DirectoryVideo[] videos):HttpMessageHandler {
    public int Reads,Writes;
    public string? Error;
    readonly HashSet<string> nonces=[];
    static HttpResponseMessage Reply(object json,HttpStatusCode status=HttpStatusCode.OK)=>new(status){
        Content=new StringContent(JsonSerializer.Serialize(json),Encoding.UTF8,"application/json")
    };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
        var body=r.Content==null?[]:await r.Content.ReadAsByteArrayAsync(ct);
        var fields=r.Headers.Where(x=>x.Key.StartsWith("x-bili-",StringComparison.OrdinalIgnoreCase))
            .Select(x=>x.Key.ToLowerInvariant()+":"+x.Value.Single()).Order(StringComparer.Ordinal);
        var auth=Convert.ToHexStringLower(HMACSHA256.HashData("offline-secret"u8,Encoding.UTF8.GetBytes(string.Join("\n",fields))));
        if(r.Headers.GetValues("Authorization").Single()!=auth||r.Headers.GetValues("Access-Token").Single()!="offline-access"||
            !nonces.Add(r.Headers.GetValues("x-bili-signature-nonce").Single())||
            r.Headers.GetValues("x-bili-content-md5").Single()!=Convert.ToHexStringLower(MD5.HashData(body)))Error="签名";
        if(r.Method==HttpMethod.Get){
            Reads++;
            if(mode=="权限")return Reply(new{code=401,message="secret-never-shown"},HttpStatusCode.Forbidden);
            var list=videos.Skip(Writes).Select(v=>{
                bool second=v.Aid==12;
                return new{resource_id=mode=="重复"?"repeat":"opaque-"+v.Aid,aid=second&&mode=="缺稿件编号"?(long?)null:second&&mode=="编号"?98:v.Aid,
                    title=second&&mode=="标题"?"同集异名":v.Title,
                    video_info=new{share_url="https://www.bilibili.com/video/"+v.Bvid,
                        iframe_url=second&&mode=="播放器编号"?"https://player.bilibili.com/player.html?aid=99":""},
                    addit_info=new{state=second&&(mode=="开放"||mode=="状态变化"&&Writes==1)?0:second&&mode=="退回"?-2:v.State,
                        state_desc=mode=="冲突"?"开放浏览":second&&mode=="状态缺失"?"":second&&mode=="限流"?"稿件流量受到影响":v.Reason}};
            }).Take(mode=="缺失"?1:2).ToArray();
            return Reply(new{code=0,data=new{uid=mode=="授权跨号"?101:99,page=new{pn=1,ps=50,total=list.Length},list}});
        }
        Writes++;
        if(r.RequestUri?.AbsoluteUri!="https://member.bilibili.com/arcopen/fn/archive/delete"||
            Encoding.UTF8.GetString(body)!="{\"resource_id\":\"opaque-"+(Writes+10)+"\"}")Error="提交目标";
        if(mode=="超时")throw new TimeoutException("secret-never-shown");
        if(mode=="转址")return Reply(new{},HttpStatusCode.Redirect);
        if(mode=="未确认")return Reply(new{message="unknown"});
        return Reply(new{code=mode=="拒绝"?1:0,message="secret-never-shown"});
    }
}

