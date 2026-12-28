using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

if(args.Length!=0)throw new ArgumentException();
const string Title="第2话【离线测试番】【简中字幕】";
var target=new ArchiveRemoval(99,new(88,"BV0000000088","",Title,-4,"锁定","已锁定","未见入集",false,false));
var rejected=target with{Row=target.Row with{State=-2,Status="退回",Reason="审核退回"}};
var limited=target with{Row=target.Row with{State=0,Status="公开限流",Reason="稿件流量受影响"}};
static void Check(bool condition,string why){
    if(!condition)throw new InvalidDataException(why);
    Console.WriteLine("PASS "+why);
}
Check(new[]{target,rejected,limited}.All(ArchiveRemovalWindow.CanMatch),"允许精确锁定、退回及精确限流身份");
Check(ArchiveRemovalWindow.CanMatch(limited with{Row=limited.Row with{Reason="稿件流量受到影响",PossibleGap=true}}),
    "精确限流稿已不在原合集，仅有疑似漏集标记时可进入身份复核");
foreach(var invalid in new[]{
    target with{Uid=0},target with{Row=target.Row with{Aid=null}},target with{Row=target.Row with{Bvid="BV1"}},
    target with{Row=target.Row with{Uncertain=true}},target with{Row=target.Row with{Title=""}},
    target with{Row=target.Row with{Reason="已锁定 · 权利限制"}},target with{Row=target.Row with{State=-30}},
    limited with{Row=limited.Row with{Reason="公开"}},limited with{Row=limited.Row with{Reason="稿件流量受影响 · 已恢复"}},
    limited with{Row=limited.Row with{Reason="稿件流量受影响 · 版权争议"}}
})Check(!ArchiveRemovalWindow.CanMatch(invalid),"不接受身份不完整、公开或需人工确认的状态");

foreach(var outcome in new[]{"确认","人工","授权变化","取消","验证"}){
    using var stop=new CancellationTokenSource();
    int opened=0,confirmed=0;
    bool cancelled=false,failed=false;
    Task<string> Invoke(string phase){
        if(phase=="open")opened++;
        if(phase=="confirm")confirmed++;
        if(phase=="dialog"&&outcome=="人工")return Task.FromResult("blocked");
        if(phase=="checkConfirm"&&outcome=="取消")stop.Cancel();
        if(phase=="checkConfirm"&&outcome=="授权变化")cancelled=true;
        if(phase=="result"&&outcome=="验证")return Task.FromResult("blocked");
        return Task.FromResult("ok");
    }
    void Guard(){if(cancelled)throw new UnauthorizedAccessException();}
    try{await ArchiveRemovalWindow.RunMatchedPageAsync(Invoke,Guard,stop.Token);}
    catch(Exception e)when(e is OperationCanceledException or InvalidDataException or UnauthorizedAccessException){failed=true;}
    Check(failed==(outcome!="确认")&&opened==1&&confirmed==(outcome is "确认" or "验证"?1:0),"确认动作只在授权持续有效时执行一次 "+outcome);
}
var phases=new[]{"start","checkPage","find","checkOpen","open","dialog","checkConfirm","confirm","result"};
foreach(var (link,allowed) in new[]{
    ("https://member.bilibili.com/platform/upload/video/frame?aid=88",true),
    ("https://member.bilibili.com/platform/upload/video/frame?bvid=BV0000000088",true),
    ("https://member.bilibili.com/platform/upload/video/frame?aid=88&bvid=BV0000000099",false),
    ("https://member.bilibili.com/platform/upload/video/frame?aid=88&aid=99",false),
    ("https://member.bilibili.com/platform/upload/video/frame?aid=88#?aid=99",false),
    ("https://member.bilibili.com/platform/upload/video/frame?aid=88&archive_id=99",false),
    ("https://member.bilibili.com/platform/upload/video/frame",false),
    ("https://example.invalid/platform/upload/video/frame?aid=88",false),
    ("https://member.bilibili.com/platform/upload-manager/article?aid=88",false)
})Check(ArchiveRemovalWindow.EditorAddress(new Uri(link),limited)==allowed,"编辑页身份 "+allowed);
foreach(var scenario in new[]{"通过","未提供","拒绝","上传后拒绝","上传后无响应","响应丢失","未登录","编辑后验证","切换账号","取消","上传后未提供"}){
    int files=0,submitted=0;
    bool changed=false;
    using var cts=new CancellationTokenSource();
    Task<string> Invoke(string step){
        if(step=="checkPage"&&scenario=="未登录")return Task.FromResult("blocked");
        if(step=="editor"&&scenario=="未提供")return Task.FromResult("unavailable");
        if(step=="editor"&&scenario=="拒绝")return Task.FromResult("blocked");
        if(step=="transfer"){files++;if(scenario=="取消")cts.Cancel();}
        if(step=="upload"&&scenario=="上传后未提供")return Task.FromResult("unavailable");
        if(step=="upload"&&scenario=="上传后无响应")throw new TimeoutException();
        if(step=="upload"&&scenario=="上传后拒绝")return Task.FromResult("blocked");
        if(step=="checkSubmit"&&scenario=="切换账号")changed=true;
        if(step=="submit")submitted++;
        if(step=="receipt"&&scenario=="响应丢失")throw new TimeoutException();
        if(step=="receipt"&&scenario=="编辑后验证")return Task.FromResult("blocked");
        return Task.FromResult("ok");
    }
    NativeEditOutcome? outcome=null;
    try{
        outcome=await ArchiveRemovalWindow.RunWebRevisionAsync(Invoke,()=>{if(changed)throw new UnauthorizedAccessException();},cts.Token);
    }catch(OperationCanceledException)when(scenario=="取消"){}
    catch(UnauthorizedAccessException)when(scenario=="切换账号"){}
    var expected=scenario switch{
        "通过"=>NativeEditOutcome.Submitted,"未提供"=>NativeEditOutcome.Unavailable,
        "响应丢失" or "上传后无响应" or "上传后未提供" or "上传后拒绝" or "编辑后验证"=>NativeEditOutcome.Unconfirmed,
        "切换账号" or "取消"=>(NativeEditOutcome?)null,_=>NativeEditOutcome.NeedsAttention
    };
    Check(outcome==expected&&files==(scenario is "未提供" or "拒绝" or "未登录"?0:1)&&
        submitted==(scenario is "通过" or "编辑后验证" or "响应丢失"?1:0),"原稿编辑结果 "+scenario);
}
var plans=new[]{target,rejected,limited}.Select(item=>phases.ToDictionary(p=>p,p=>ArchiveRemovalWindow.MatchedPageScript(item,"local_id",p))).ToList();
plans.Add(phases.Take(5).ToDictionary(p=>p,p=>ArchiveRemovalWindow.MatchedPageScript(limited,"local_id",p,true)));
var editPhases=new[]{"editor","checkFile","replace","select","file","checkTransfer","transfer","upload","checkSubmit","submit","receipt"};
plans.Add(editPhases.ToDictionary(p=>p,p=>ArchiveRemovalWindow.EditorScript(limited,"local_id",p,"修订.mp4",4567)));
var at=DateTimeOffset.UtcNow;
var removed=new CreatorDirectory(at,[],[new(4,"离线测试番",0,0,[],true)],1);
var stillThere=new DirectoryVideo(88,"BV0000000088",Title,-4,"已锁定");
var lockedData=removed with{Videos=[stillThere with{Reason="已锁定 · 稿件中发现问题。"},
    stillThere with{Aid=89,Title="第3话【离线测试番】【简中字幕】",Bvid="BV0000000089"}]};
var lockedPair=NativeArchive.Directory(lockedData).Videos.Select(r=>new ArchiveRemoval(99,r)).ToArray();
Check(CreatorWorkspace.ExactLockedBatch(lockedPair,99,lockedData),"两条同账号锁定稿允许批量处理");
Check(!CreatorWorkspace.ExactLockedBatch([lockedPair[0],lockedPair[0]],99,lockedData),"同一条不可重复提交");
Check(!CreatorWorkspace.ExactLockedBatch(lockedPair,100,lockedData),"换号阻止批量提交");
Check(!CreatorWorkspace.ExactLockedBatch(lockedPair,99,lockedData with{Seasons=[new(4,"离线测试番",0,1,[],false)]}),"合集未完整时停止");
foreach(int newState in new[]{0,-2})
    Check(!CreatorWorkspace.ExactLockedBatch(lockedPair,99,lockedData with{Videos=[stillThere with{State=newState},lockedData.Videos[1]]}),"状态变化停止 "+newState);
var seenLocked=new List<int>();
var batchNotes=await CreatorWorkspace.ProcessLockedAsync(lockedPair,99,lockedData,()=>{},(v,i)=>{
    seenLocked.Add(i);return Task.CompletedTask;},CancellationToken.None);
Check(seenLocked.SequenceEqual(new[]{0,1})&&batchNotes.All(t=>t.StartsWith("已发出")),"每条只尝试一次且等待回查");
seenLocked.Clear();
batchNotes=await CreatorWorkspace.ProcessLockedAsync(lockedPair,99,lockedData,()=>{},(v,i)=>{
    seenLocked.Add(i);throw new IOException();},CancellationToken.None);
Check(seenLocked.SequenceEqual(new[]{0})&&batchNotes[1].StartsWith("未轮到"),"首条结果未知不能重试或继续");
await NativeBatchChecks.Run(lockedPair,lockedData,Check);
foreach(var (snapshot,uid,visited,expected) in new (CreatorDirectory?,long,bool,string)[]{
    (removed,99,true,"回读成功"),(removed,99,false,"未核实"),(removed,98,true,"未核实"),(null,99,true,"未核实"),
    (removed with{Captured=at.AddSeconds(-1)},99,true,"未核实"),(removed with{Pages=2},99,true,"未核实"),
    (removed with{Videos=[stillThere]},99,true,"未删"),(removed with{Videos=[stillThere with{Aid=89}]},99,true,"未核实"),
    (removed with{Seasons=[new(4,"离线测试番",0,1,[88],true)]},99,true,"未核实"),
    (removed with{Seasons=[new(4,"离线测试番",0,1,[],true)]},99,true,"未核实")
})Check(CreatorWorkspace.RemovalReadback(target,uid,snapshot,at,visited).State==expected,"删除后回读判据 "+expected);
plans.Add(new(){
    ["locate"]=ArchiveRemovalWindow.ManualRemovalScript(target,false,"locate"),
    ["open"]=ArchiveRemovalWindow.ManualRemovalScript(target,true,"open")
});
const string management="https://member.bilibili.com/platform/upload-manager/article";
foreach(var (uri,ok) in new (string,bool)[]{
    (management,true),(management+"?status=all",true),("http"+management[5..],false),
    (management.Replace("member.","www."),false),(management.Replace(".com/",".com:8800/"),false),
    (management.Replace("member.","other@member."),false),(management+"/not-manager",false)})
    Check(ArchiveRemovalWindow.IsManager(new Uri(uri))==ok,"管理页地址核对 "+ok);
foreach(var (answer,allowed) in new[]{("same",true),("different",false),("signedOut",false),("unknown",false),("wait",false)})
    Check((ArchiveRemovalWindow.ManagerResult(answer)==ManagerAccess.Confirmed)==allowed,"管理登录判别 "+answer);
plans.Add(new(){["manager"]=ArchiveRemovalWindow.ManagerProbeScript(99,Guid.NewGuid().ToString("N"))});
using var node=new Process{StartInfo=new ProcessStartInfo("node.exe"){
    UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,
    CreateNoWindow=true,ArgumentList={Path.Combine(AppContext.BaseDirectory,"PageFixture.cjs")}
}};
if(!node.Start())throw new InvalidOperationException();
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(12));
var output=node.StandardOutput.ReadToEndAsync(timeout.Token);
var errors=node.StandardError.ReadToEndAsync(timeout.Token);
await node.StandardInput.WriteLineAsync(JsonSerializer.Serialize(plans));
node.StandardInput.Close();
await node.WaitForExitAsync(timeout.Token);
Console.WriteLine(await output);
if(node.ExitCode!=0)throw new InvalidDataException(await errors);
Layout.Run();

