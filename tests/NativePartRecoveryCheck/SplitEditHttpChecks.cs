using System.Net;
using System.Reflection;
using System.Text.Json;
using Xuji.Core;

// Inject only HTTP. The test exercises the actual two-pass editor, local
// media probes, upload bodies and pre-send registration; it has no route to Bili.
internal sealed class SplitEditHttpChecks(string mode,NativePost post,CreatorQueueItem item)
    :HttpMessageHandler,IProgress<NativeProgress> {
    int reads,tickets,starts,merges,writes,nav;
    readonly List<int> put=[];
    long[]? registered;
    long replaced;
    static HttpResponseMessage Json(object obj)=>new(HttpStatusCode.OK){
        Content=new StringContent(JsonSerializer.Serialize(obj))};
    public void Report(NativeProgress progress){}
    object Archive(bool again)=>new{
        archive=new{mid=post.Uid,aid=post.Aid,bvid=post.Bvid,title=post.Title,state=-2,
            state_desc=mode switch{"complaint"=>"权利人投诉","forbidden"=>"禁止重投",_=>item.Revision!.Reason},
            is_auditing=0,tid=27,tag="星港,第二季",
            source="https://example.test/original",cover="https://example.test/cover.jpg",
            desc="原稿简介",copyright=mode.StartsWith("web")?3:2,
            creation_statement=new{id=again&&mode=="statement-change"?5:4},had_passed=1,
            can_edit=mode!="disabled"&&!(again&&mode=="changed"),no_reprint=1,is_only_self=0,
            season_id=post.Collection},
        replace_check=mode=="allowed"?(object)new{can_replace=true}:
            new{can_replace=mode=="unverified"?"uncertain":(object)true,can_add_video=mode switch{
                "add-disabled" or "web-no-add" or "complaint" or "forbidden"=>(object)false,
                "add-changed" when again=>0,"add-invalid"=>"unknown",_=>1}},
        videos=new[]{new{aid=post.Aid,mid=post.Uid,bvid=post.Bvid,cid=9999,filename="previous",title="原片"}}
    };
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct){
        var uri=req.RequestUri!;
        if(req.Method==HttpMethod.Get&&uri.AbsolutePath=="/x/web-interface/nav"){
            nav++;return Json(new{code=0,data=new{isLogin=true,mid=post.Uid,uname="隔离测试"}});
        }
        if(req.Method==HttpMethod.Get&&uri.AbsolutePath=="/x/vupre/web/archive/view"&&uri.Query=="?bvid="+post.Bvid){
            return Json(new{code=0,data=Archive(++reads==2)});
        }
        if(req.Method==HttpMethod.Get&&uri.AbsolutePath=="/preupload"){
            tickets++;
            return Json(new{endpoint="//fixture.bilivideo.com",upos_uri=$"upos://lab/part{tickets}.mp4",
                chunk_size=67108864,biz_id=10000+tickets,auth="offline"});
        }
        if(uri.Host=="fixture.bilivideo.com"&&uri.AbsolutePath==$"/lab/part{tickets}.mp4"){
            if(req.Method==HttpMethod.Post&&uri.Query.StartsWith("?uploads=&output=json&")){
                starts++;return Json(new{upload_id=$"test{tickets}"});
            }
            if(!uri.Query.Contains("uploadId=test"+tickets))throw new Exception("存储会话混用");
            if(req.Method==HttpMethod.Put){
                var media=await req.Content!.ReadAsByteArrayAsync(ct);
                if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(media))!=item.Parts![tickets-1].Sha256)
                    throw new Exception("上传顺序或媒体指纹不一致");
                put.Add(tickets);
                if(mode=="gateway"&&tickets==2&&put.Count==2)
                    return new(HttpStatusCode.GatewayTimeout){Content=new StringContent("504 Gateway Timeout")};
                return Json(new{});
            }
            if(req.Method==HttpMethod.Post){merges++;return Json(new{OK=1});}
        }
        if(req.Method!=HttpMethod.Post||uri.AbsolutePath!="/x/vu/web/edit"||uri.Host!="member.bilibili.com")
            throw new Exception("发送了不应出现的请求（新稿、删除、未知端点）");
        if(++writes!=1||reads!=2||nav!=2||registered==null||!registered.SequenceEqual([10001L,10002L])||replaced!=9999)
            throw new Exception("缺少两次核对、全 P 登记或重复编辑");
        using var body=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
        var root=body.RootElement;
        var videos=root.GetProperty("videos").EnumerateArray().ToArray();
        if(root.GetProperty("aid").GetInt64()!=post.Aid||root.GetProperty("title").GetString()!=item.Title||
            item.Title!=item.Revision!.SubmittedTitle||item.Title==post.Title||
            root.GetProperty("season_id").GetInt64()!=post.Collection||root.GetProperty("desc").GetString()!="原稿简介"||
            root.GetProperty("creation_statement").GetProperty("id").GetInt32()!=4||
            root.GetProperty("copyright").GetInt32()!=(mode.StartsWith("web")?3:2)||
            root.GetProperty("source").GetString()!="https://example.test/original"||root.GetProperty("tid").GetInt32()!=27||
            root.GetProperty("csrf").GetString()!="test-only"||videos.Length!=2||
            videos.Where((v,i)=>v.GetProperty("title").GetString()!=item.Parts![i].Title||
                v.GetProperty("cid").GetInt64()!=10001+i||v.GetProperty("filename").GetString()!="part"+(i+1)).Any())
            throw new Exception("原稿身份、投稿声明或 P 序列变化");
        return mode switch{
            "lost"=>throw new HttpRequestException("模拟回执丢失"),
            "mismatch"=>Json(new{code=0,data=new{aid=post.Aid+1,bvid=post.Bvid}}),
            "explicit"=>Json(new{code=10000,message="该稿件不可编辑"}),
            _=>Json(new{code=0,data=new{aid=post.Aid,bvid=post.Bvid,cid=10001}})
        };
    }
    internal static async Task Run(Store db,CreatorDirectory directory,NativePost post,CreatorQueueItem item,
        Func<bool> current,Action<bool,string> check,CancellationToken ct){
        var same=JsonSerializer.SerializeToElement(new{videos=new[]{new{cid=17},new{cid=18}},replace_check=new{can_add_video=false}});
        check(NativeCreator.ExtraPartPermission(same,2)=="not_required"&&NativeCreator.ExtraPartPermission(same,3)=="disabled",
            "原本已有相同 P 数时无需新增许可，仅增加 P 数受限");
        foreach(var mode in new[]{"allowed","disabled","unverified","changed","statement-change","lost","mismatch","explicit","gateway","web",
            "add-disabled","add-invalid","add-changed","web-no-add","complaint","forbidden"}){
            using var fixture=new SplitEditHttpChecks(mode,post,item);
            using var client=new NativeCreator(fixture,fixture){FixtureSchedule=VirtualPreuploadSchedule.Clock};
            typeof(NativeCreator).GetProperty("Account")!.SetValue(client,new NativeIdentity(post.Uid,"隔离测试"));
            typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,directory);
            var jar=(CookieContainer)typeof(NativeCreator).GetField("jar",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(client)!;
            jar.Add(new Uri("https://member.bilibili.com"),new Cookie("bili_jct","test-only"));
            var review=item.Revision!;
            if(mode.StartsWith("web")){
                var detail=NativeCreator.ParseOwnArchive(JsonSerializer.SerializeToElement(fixture.Archive(false)),post.Uid,post);
                review=review with{WebOrigin=detail.WebOrigin??throw new Exception("缺少声明证明")};
            }
            void Guard(){if(!current())throw new InvalidOperationException("失去授权");}
            void Register(long[] ids,long prior){
                if(fixture.writes!=0||fixture.registered!=null)throw new Exception("预登记不在唯一写入之前");
                fixture.registered=ids.ToArray();fixture.replaced=prior;
            }
            var observed=new List<string>();
            var result=await client.EditOriginalAsync(post,review,Guard,fixture,ct,observe:observed.Add,
                splitEdit:new NativeCreator.SplitEdit(db,item with{Revision=review},Register));
            var expected=mode switch{
                "disabled" or "explicit" or "add-disabled"=>NativeEditOutcome.Unavailable,
                "unverified" or "changed" or "statement-change" or "add-invalid" or "add-changed" or
                "web-no-add" or "complaint" or "forbidden"=>NativeEditOutcome.NeedsAttention,
                "lost" or "mismatch"=>NativeEditOutcome.Unconfirmed,_=>NativeEditOutcome.Submitted
            };
            bool transfer=mode is not ("disabled" or "unverified" or "add-disabled" or "add-invalid" or "web-no-add" or "complaint" or "forbidden");
            bool submit=transfer&&mode is not ("changed" or "statement-change" or "add-changed");
            check(result.Outcome==expected&&fixture.writes==(submit?1:0)&&fixture.reads==(transfer?2:1)&&
                fixture.nav==fixture.reads&&(fixture.registered!=null)==submit&&
                (mode!="complaint"||observed.SequenceEqual(["rights_complaint"]))&&
                (mode!="forbidden"||observed.SequenceEqual(["publication_restricted"]))&&
                result.NewCid==(expected is NativeEditOutcome.Submitted or NativeEditOutcome.Unconfirmed?10001:0),
                $"{mode} · 同 AID 分 P 仅在二次核验一致时编辑一次，无新增或删除；结果 {result.Outcome} {string.Join(",",observed)}");
            check(fixture.tickets==(transfer?2:0)&&fixture.starts==fixture.tickets&&fixture.merges==fixture.tickets&&
                fixture.put.SequenceEqual(!transfer?[]:mode=="gateway"?new[]{1,2,2}:new[]{1,2})&&
                current()&&db.NativePosts(post.Uid).Contains(post)&&db.NativeReviews(post.Uid).Contains(item.Revision!),
                mode+" · 分 P 各传一次，网关失败只重发当前块，不污染旧回执");
        }
    }
}
