using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Xuji.Core;
using static Fake;

internal static partial class Program {
    sealed class EvidenceRemote:HttpMessageHandler {
        internal long CurrentUid=Uid;
        internal int ArchiveReads,OwnerReads;
        internal Action? OnOwner;
        internal object Response=new{};
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(request.Method!=HttpMethod.Get)throw new Exception("回读测试不允许写入");
            object data;
            switch(request.RequestUri?.AbsoluteUri){
                case "https://member.bilibili.com/x/vupre/web/archive/view?bvid="+Bv:
                    ArchiveReads++;
                    data=Response;
                    break;
                case "https://api.bilibili.com/x/web-interface/nav":
                    OwnerReads++;
                    OnOwner?.Invoke();
                    data=new{isLogin=true,mid=CurrentUid,uname="模拟账户"};
                    break;
                default:throw new Exception("不允许读取目录、重新登录或查询无关数据");
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,
                Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}),Encoding.UTF8,"application/json")});
        }
    }

    static async Task OwnerChecks(Store db){
        var post=db.NativePosts(Uid).Single();
        var pending=db.NativeReviews(Uid).Single();
        var receipt=pending.PendingEdit!;
        var remote=new EvidenceRemote();
        using var creator=new NativeCreator(remote,remote);
        var view=Data() with{Seasons=[new(72,"星港",0,1,[Aid],true)]};
        Assign(creator,"Account",new NativeIdentity(Uid,"模拟账户"));
        Assign(creator,"Directory",view);
        object Evidence(object? mid=null,long current=801,long part=Aid,long owner=Uid,long group=72){
            var archive=new Dictionary<string,object>{
                ["aid"]=Aid,["bvid"]=Bv,["title"]=Title,["state"]=-30,["season_id"]=group
            };
            if(mid!=null)archive["mid"]=mid;
            return new{archive,videos=new[]{new{aid=part,mid=owner,cid=current}}};
        }
        Task<NativeArchiveReadback> Read(object response){
            remote.Response=response;
            return creator.ReadPendingArchiveAsync(post,receipt,default);
        }
        var direct=await Read(Evidence(Uid));
        Check(direct.OwnerConfirmed&&!direct.OwnerOmitted&&direct.CorroboratedEdit==null&&remote.OwnerReads==0,
            "直接回读有归属与目标 CID 时不额外请求身份");
        await Invalid(()=>Read(Evidence(Uid+1)),"平台明示其他账号时立即拒绝");
        await Invalid(()=>Read(Evidence(0L)),"平台明示账号为零时不当成缺省");
        foreach(var response in new[]{Evidence("811"),Evidence(part:Aid+1),
            Evidence(owner:Uid+1),Evidence(group:88),Evidence(current:800)}){
            var untrusted=await Read(response);
            Check(!untrusted.OwnerConfirmed&&untrusted.CorroboratedEdit==null&&remote.OwnerReads==0&&
                !db.MatchOriginalEdit(post,pending,untrusted),"字段冲突、分 P 错误、合集不符或仍为旧 CID 不申请补证");
        }
        foreach(var other in new[]{view with{Captured=DateTimeOffset.UtcNow.AddHours(-2)},view with{Seasons=[]},
            view with{Videos=[Target,Target]},view with{Videos=[Target with{Title="其他标题"}]},
            view with{Seasons=[new(72,"星港",0,0,[],true),new(77,"别的合集",0,1,[Aid],true)]}}){
            Assign(creator,"Directory",other);
            var untrusted=await Read(Evidence());
            Check(untrusted.CorroboratedEdit==null&&remote.OwnerReads==0&&!db.MatchOriginalEdit(post,pending,untrusted),
                "目录过期、重复或绑定冲突时不消费新 CID");
        }
        Assign(creator,"Directory",view);
        remote.CurrentUid=999;
        await Invalid(()=>Read(Evidence()),"独立登录状态显示其他 UID 时拒绝补证");
        remote.CurrentUid=Uid;
        remote.OnOwner=()=>Assign(creator,"Directory",Data());
        var changed=await Read(Evidence());
        Check(changed.CorroboratedEdit==null&&!db.MatchOriginalEdit(post,pending,changed),
            "独立核实身份期间切换目录即丢弃结果");
        remote.OnOwner=null;
        Assign(creator,"Directory",view);
        var confirmed=await Read(Evidence());
        Check(!confirmed.OwnerConfirmed&&confirmed.OwnerOmitted&&confirmed.CorroboratedEdit==receipt&&remote.OwnerReads==3&&
            !db.MatchOriginalEdit(post,pending,confirmed with{CorroboratedEdit=receipt with{Sent=receipt.Sent.AddTicks(1)}}),
            "身份核实仅绑定到这一次编辑请求，无法转移到其他发送时间");
        Check(db.MatchOriginalEdit(post,pending,confirmed)&&!db.MatchOriginalEdit(post,pending,confirmed)&&
            db.NativeReviews(Uid).Single().PendingEdit==null&&db.NativePosts(Uid).Single().Aid==Aid,
            "私有原稿仅缺账号字段时可由当前登录和唯一目录补证，只核实目标 CID 一次");
    }
}
