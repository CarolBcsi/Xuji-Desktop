using System.Net;
using System.Text.Json;
using Xuji.Core;

internal static class OwnerRightsTests {
    sealed class Handler:HttpMessageHandler {
        internal object? Copyright=3;
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            Calls++;
            if(request.Method!=HttpMethod.Get||request.RequestUri?.Host!="member.bilibili.com")
                throw new InvalidOperationException("只允许读取同一站点的测试详情");
            object data=request.RequestUri.AbsolutePath switch{
                "/x/vupre/web/archive/pre"=>new{typelist=Array.Empty<int>(),copyright_list=new[]{1,2},
                    settings=new{allow_edit=true,source="never_expose"},csrf="never_expose"},
                "/x/vupre/web/archive/human/type2/list"=>new{type_list=Array.Empty<int>()},
                "/x/vupre/web/archive/view"=>new{archive=new{aid=17,mid=99,bvid="BV0000000017",title="原稿",
                    state=0,state_desc="开放浏览",tid=27,copyright=Copyright,duration=1200,cover="never_expose",
                    source="never_expose",desc="never_expose",tag="never_expose",edit_permission="never_expose"},
                    videos=new[]{new{cid=11,aid=17,filename="never_expose"}}},
                _=>throw new InvalidOperationException("未授权的测试路由")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
        }
    }
    internal static async Task Run(){
        static void Check(bool ok,string label){
            if(!ok)throw new InvalidOperationException(label);
            Console.WriteLine("PASS "+label);
        }
        using var fixture=new Handler();
        using var client=new NativeCreator(fixture,fixture);
        var original=new DirectoryVideo(17,"BV0000000017","原稿",0,"稿件流量受影响");
        var post=new NativePost(99,73,1,"原稿","",17,original.Bvid,"历史目录核对",default);
        var review=new NativeReview(99,73,1,17,original.Bvid,"原稿",0,true,NativeReview.First,original.Reason);
        var owner=typeof(NativeCreator).GetProperty("Account")!;
        owner.SetValue(client,new NativeIdentity(99,"测试"));
        typeof(NativeCreator).GetProperty("Directory")!.SetValue(client,
            new CreatorDirectory(DateTimeOffset.UtcNow,[original],[new(73,"测试",0,1,[17],true)],1));
        client.ProjectVideos(JsonSerializer.SerializeToElement(new{page=new{count=1},arc_audits=new[]{new{
            Archive=new{aid=17,mid=99,bvid=original.Bvid,title=original.Title,state=0,tid=27,copyright="3"}}}}));
        await client.LoadCategories(CancellationToken.None);
        Task<NativeCreator.EditInspection> Inspect()=>client.InspectOriginalAsync(post,review,CancellationToken.None);
        var read=await Inspect();
        Check(fixture.Calls==3&&read is {ReasonCode:"copyright_type_3",HasEditFlag:false,ConfirmedTrafficSeconds:null,
            Rights:{Copyright:3,CopyrightKind:"number",SourceKind:"provided",DirectoryCopyright:3,DirectoryMatches:true,FormObserved:not null}},
            "私有单稿、相同目录和已有投稿表单分别投影，无额外请求");
        Check(read.Rights!.FormFields.Contains("form.settings.allow_edit=true")&&read.RepostCategory==null&&
            !JsonSerializer.Serialize(read).Contains("never_expose"),"通用投稿权限不能授权本稿，隐藏账号、来源与表单内容");
        fixture.Copyright="1";
        Check(await Inspect() is {ReasonCode:"copyright_changed",Rights.DirectoryMatches:false,ConfirmedEditCategory:null},
            "同稿账号目录与单稿版权不一致时不提交");
        owner.SetValue(client,new NativeIdentity(99,"测试"));
        fixture.Copyright=null;
        Check(await Inspect() is {ReasonCode:"copyright_missing",Rights:{FormObserved:null,DirectoryCopyright:3,
            DirectoryMatches:null,Copyright:null}},"不能沿用旧登录的投稿能力或用目录值补齐缺失字段");
        using var duplicate=JsonDocument.Parse("""
            {"archive":{"mid":99,"aid":17,"bvid":"BV0000000017","title":"原稿","state":0,
                "copyright":3,"copyright":1},"videos":[{"cid":11}]}
            """);
        Check(NativeCreator.ParseOwnArchive(duplicate.RootElement,99,post).Copyright==null,
            "重复版权字段不能以末值冒充自制");
    }
}
