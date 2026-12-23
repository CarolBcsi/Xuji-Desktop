#if STUDIO
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class Trial {
    const long NewCollection=9853832;
    static async Task InspectCreated(string folder,long uid,CancellationToken ct,bool verifyPosts){
        Require(RuntimePaths.TestDirectory==null&&Path.GetFileName(RuntimePaths.Data)=="Studio"&&
            CreatorProfile.Exists&&!CreatorProfile.Paused,"无可用的工作台登录。");
        using var profile=new CreatorProfile();
        using var client=new NativeCreator();
        try{
            var user=await client.RestoreRemembered(profile,ct);
            Require(user.Uid==uid,"登录账号已变化。");
            var live=await client.ReadSeasonInfoAsync(NewCollection,ct);
            var expected=await BangumiSynopsis.SeasonAsync(638081,ct);
            Log($"合集 {live.Id} · {live.Title} · 状态 {live.State} · 数量 {live.Count} · 小节 {live.Section} · 成员 {live.MemberCount}");
            Log($"线上简介 {live.Description.Length} 字 · 原文 {expected.Length} 字 · 清理后相同 {BangumiSynopsis.Clean(live.Description,500)==expected} · 创建 {live.Created} · 修改 {live.Modified}");
            if(!verifyPosts)await File.WriteAllTextAsync(Path.Combine(folder,"collection-info.json"),JsonSerializer.Serialize(new{live,expected}),ct);
            bool sameCover=false;
            if(Uri.TryCreate(live.Cover,UriKind.Absolute,out var url)&&url.Scheme is "http" or "https"&&url.UserInfo==""&&
                url.IsDefaultPort&&(url.IdnHost.EndsWith(".hdslb.com")||url.IdnHost.EndsWith(".biliimg.com"))){
                using var media=new HttpClient(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false}){MaxResponseContentBufferSize=5000000};
                Log($"封面 {url.Host} · {Path.GetExtension(url.AbsolutePath)}");
                using var image=await media.GetAsync(new UriBuilder(url){Scheme="https",Port=-1}.Uri,ct);
                if(image.IsSuccessStatusCode&&image.Content.Headers.ContentType?.MediaType?.StartsWith("image/")==true){
                    var content=await image.Content.ReadAsByteArrayAsync(ct);
                    if(!verifyPosts)await File.WriteAllBytesAsync(Path.Combine(folder,"online.jpg"),content,ct);
                    var original=await File.ReadAllBytesAsync(Path.Combine(folder,"season.jpg"),ct);
                    sameCover=content.SequenceEqual(original);
                    Log($"封面回读 {content.Length} 字节 · 与投稿封面逐字节相等 {sameCover}");
                }
            }
            if(verifyPosts){
                var data=await client.Sync(null,ct);
                var season=data.Seasons.Single(s=>s.Id==NewCollection);
                var views=SeasonTrialReceipts.Read(uid,data).Where(r=>r.Message.StartsWith("BGM638081 · 只读"))
                    .OrderBy(r=>r.Episode).ToArray();
                Log($"账号回读 {data.Pages} 页 · {data.Videos.Length} 稿件 · {data.Seasons.Length} 合集 · 单番实测 {views.Length} 条");
                Require(views.Select(r=>r.Episode).SequenceEqual([1,2])&&season.Complete&&season.Count==2&&
                    season.Title==live.Title&&season.Members.SequenceEqual(views.Select(v=>v.Aid)),
                    "线上成员顺序与本地只读回执不一致");
                foreach(var view in views){
                    var detail=client.Details.Single(d=>d.Aid==view.Aid);
                    Log($"第 {view.Episode} 话 {detail.Bvid} · {view.Online} · {view.Stage} · 分区 {detail.Category} {detail.Tid} · 版权类型 {detail.Copyright} · {detail.Duration} 秒 · 简介 {detail.Description.Length} 字");
                    Require(view.Bvid==detail.Bvid&&view.Title=="『单番实测』"+detail.Title&&detail.State==0&&
                        view.Stage=="已公开入集并核序"&&view.Collection==season.Title&&
                        data.Videos.Count(v=>v.Title==detail.Title)==1,"账号详情与本地回执不符");
                }
                Require(live.MemberCount==2&&sameCover&&BangumiSynopsis.Clean(live.Description,500)==expected&&expected.Length>0,
                    "封面、简介或小节成员数待复核");
                Log("PASS 只读复核两集均公开，合集成员按第 1、2 话排列，无同名重复稿，Bangumi 介绍、封面与本机单番实测回执一致。");
            }
        }catch(Exception e){if(NativeCreator.RequiresPause(e))profile.Pause();throw;}
    }
}
#endif
