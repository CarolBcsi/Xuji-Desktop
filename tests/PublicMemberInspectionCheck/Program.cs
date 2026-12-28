using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xuji.Core;

var root=Directory.CreateTempSubdirectory("Xuji-PublicMember-");
RuntimePaths.TestDirectory=root.FullName;
using var db=new Store(RuntimePaths.Database);
using var service=new Fixture();
using var client=new NativeCreator(service,service);
const string name="星港巡旅",show="seriesfixture";
db.UpsertLibraryShow(show,name,name,[],"73");
db.SaveBangumiCalendar([new(100,name,name,3,2026)]);
db.BindBangumi(show,100);
foreach(var permission in new[]{"tracking","download","upload"})db.SetPermission(show,permission,true);
DirectoryVideo Video(int ep)=>new(ep,$"BV{ep:D10}",$"第{ep}话【{name}】【简中字幕】",0,"开放浏览");
var video=Video(3);
var group=new DirectorySeason(73,name+" 周三更新",0,2,[2,3],true);
var current=new CreatorDirectory(DateTimeOffset.UtcNow,[Video(2),video],[group],1);
void Bind(string property,object value)=>typeof(NativeCreator).GetProperty(property)!.SetValue(client,value);
var owner=new NativeIdentity(99,"SECRET_ACCOUNT");
Bind("Account",owner);
Task<NativePublicMemberInspection?> Inspect(CreatorDirectory? snapshot=null){
    var directory=snapshot??current;
    Bind("Directory",directory);
    return client.InspectPublicMemberAsync(db,99,directory,3,CancellationToken.None);
}
int passes=0;
void Check(bool ok,string label){
    if(!ok)throw new InvalidOperationException(label);
    Console.WriteLine($"PASS {++passes} {label}");
}
Check(await Inspect()==null&&service.Requests==0,"普通番不查询");
db.SetSeriesSplit(99,show,100,73,current,EpisodeSplit.DefaultSeries);
Check(await Inspect(current with{Captured=current.Captured.AddMinutes(-41)})==null&&
    await Inspect(current with{Seasons=[group with{Count=1,Members=[2]}]})==null&&
    await Inspect(current with{Videos=[..current.Videos,video with{Aid=4,Bvid="BV0000000004"}]})==null&&
    await Inspect(current with{Videos=[Video(2),video with{State=-2}]})==null&&service.Requests==0,
    "陈旧目录、未入集、同集冲突及非公开不发请求");
var archive=new JsonObject{
    ["mid"]=99,["aid"]=3,["bvid"]=video.Bvid,["title"]=video.Title,["state"]=0,["state_desc"]="开放浏览",
    ["season_id"]=73,["copyright"]=1,["tid"]=21,["can_edit"]=1,["had_passed"]=1,["desc"]="SECRET_TEXT"
};
var parts=new JsonArray(new JsonObject{["cid"]=12345,["aid"]=3,["page"]=1});
var permissions=new JsonObject{["can_replace"]=true,["can_add_video"]=false};
service.Data=new JsonObject{["archive"]=archive,["videos"]=parts,["replace_check"]=permissions};
var result=await Inspect();
Check(result is {ReadOnly:true,Protected:true,OwnerConfirmed:true,Episode:3,Parts:1,State:0,HasPriorPass:true,
    EditPermission:"allowed",ReplacePermission:"allowed",AddPartPermission:"disabled",Restriction:"public_normal"}&&
    service.Requests==1,"合集第 2 个成员按真实集号第 3 话查询，编辑与增 P 权限独立");
var json=JsonSerializer.Serialize(result);
Check(!new[]{"SECRET","12345","99","Bvid","Uid","Aid","Title","Cid"}.Any(t=>json.Contains(t,StringComparison.OrdinalIgnoreCase)),
    "不返回凭据、原文或账号、稿件和视频编号");
archive["is_edit"]=0;
Check(await Inspect() is {EditPermission:"invalid",Restriction:"edit_flags_inconsistent"},"相互矛盾的编辑权限");
archive.Remove("is_edit");archive.Remove("can_edit");permissions.Clear();
Check(await Inspect() is {EditPermission:"missing",ReplacePermission:"missing",AddPartPermission:"missing"},
    "缺失权限不可解释为拒编或允许另投");
archive["is_auditing"]=1;
Check(await Inspect() is {ReviewPending:true,Restriction:"under_review"},"公开状态仍在审");
archive.Remove("is_auditing");archive["reject_reason"]="版权投诉 SECRET_REASON";
Check(await Inspect() is {Restriction:"publication_restricted"},"仅返回固定限制分类");
archive.Remove("reject_reason");
foreach(string key in new[]{"mid","season_id","aid","title","state"}){
    var saved=archive[key]!.DeepClone();
    archive[key]=1001;
    Check(await Inspect()==null,"拒绝详情错属或状态变化 "+key);
    archive[key]=saved;
}
parts.Add(new JsonObject{["cid"]=12346,["page"]=2});
Check(await Inspect() is {Parts:2,Protected:true},"逐段核对完整有序 CID");
parts[1]!["cid"]=12345;
Check(await Inspect()==null,"重复 CID 不作为核实证据");
parts.RemoveAt(1);
service.During=()=>Bind("Account",new NativeIdentity(100,"其他账号"));
Check(await Inspect()==null,"查询中换账号丢弃结果");
Bind("Account",owner);
service.During=()=>Bind("Directory",current with{Captured=DateTimeOffset.UtcNow});
Check(await Inspect()==null,"查询中目录刷新丢弃结果");
service.During=()=>db.SetSeriesSplit(99,show,100,73,current,null);
Check(await Inspect()==null,"查询中撤销分 P 设置不返回过期结果");
Check(db.NativePosts(99).Length==0&&db.NativeReviews(99).Length==0&&db.PendingHistoricalEdits(99).Length==0&&
    db.PendingHistoricalReposts(99).Length==0&&db.Control().Intent=="stopped","未建立本机回执、编辑、另投或启动工作流");

await PublicSnapshotChecks.Run(db,current,show,Check);
await PublicSeriesCommitChecks.Run(current,show,name,Check);

sealed class Fixture:HttpMessageHandler {
    internal JsonObject Data=new();
    internal int Requests;
    internal Action? During;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get||request.RequestUri?.PathAndQuery!="/x/vupre/web/archive/view?bvid=BV0000000003")
            throw new InvalidOperationException("只允许定点读取第 3 话");
        Requests++;
        During?.Invoke();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StringContent(JsonSerializer.Serialize(new{code=0,data=Data}))
        });
    }
}
