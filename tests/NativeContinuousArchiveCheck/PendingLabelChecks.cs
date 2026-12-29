using System.Text.Json;
using Xuji.Core;

// No live account, archive, or media. Drive the same two guards that run
// between completing the binary transfer and registering a submission.
internal static class PendingLabelChecks {
    internal static async Task Run(Store db,NativePost target,CreatorQueueItem item,DirectoryVideo peer,
        Action<bool,string> check){
        CreatorDirectory DirectoryFor(DirectoryVideo video)=>new(DateTimeOffset.UtcNow,[video],
            [new(72,"星港",0,0,[],true)],1);
        async Task Compare(DirectoryVideo before,DirectoryVideo after,bool allowed,string label){
            var prior=DirectoryFor(before);
            var current=DirectoryFor(after);
            int calls=0;
            bool permitted=true;
            try{
                await NativeCreator.RecheckContinuousArchives(prior,page=>{
                    if(++calls!=1||page!=1)throw new Exception("不应增加额外请求");
                    return Task.FromResult(JsonSerializer.Serialize(new{code=0,total=1,rows=new[]{
                        new{aid=after.Aid,bvid=after.Bvid,title=after.Title,state=after.State,reason=after.Reason}}}));
                },_=>throw new Exception("不应读取无关单稿"),()=>{},db,target,item);
            }catch(ArchiveRefreshRequiredException){permitted=false;}
            var aged=prior with{Captured=prior.Captured.AddMinutes(-48)};
            var renewed=NativeCreator.SameUploadScope(aged,current,target.Collection,db,target,item);
            check(permitted==allowed&&renewed==allowed&&calls==1&&prior.Videos.Single()==before&&
                current.Videos.Single()==after&&db.NativePosts(target.Uid).Contains(target),
                "异集在审 · 首屏与长传 · "+label);
        }
        var decorated=peer with{Reason="审核中…"};
        await Compare(decorated,peer,true,"同为 -1 的审核中省略号");
        await Compare(peer with{Reason="正在审核... · 稿件中发现问题。"},peer,true,"仅额外带标准空说明");
        await Compare(peer,peer with{Reason="稿件审核中 · 审核中。"},true,"状态和附注均为纯待审标签");
        foreach(var unsafeLabel in new[]{"其他状态","其他状态文案","审核中… · 投稿受限","审核中 · 需验证",
            "审核中... · 版权投诉","审核中… · 账号异常","审核中 · 已锁定","审核中… · 已删除",
            "审核中… · 退回","审核中… · 频率限制","审核中… · 未知内容","审核中… · 稿件中发现问题 · 禁止投稿"}){
            await Compare(peer with{Reason=unsafeLabel},peer,false,"不能遗忘旧说明 "+unsafeLabel);
            await Compare(peer,peer with{Reason=unsafeLabel},false,"不能忽略新说明 "+unsafeLabel);
        }
        await Compare(decorated,peer with{Bvid="BV0000000743"},false,"BV 变更");
        await Compare(decorated,peer with{Title="第9话【星港】"},false,"改名或集号变化");
        await Compare(decorated,peer with{State=-30},false,"状态码变化");
        await Compare(decorated,peer with{State=0,Reason="开放浏览"},false,"真实审核结果不借用文字豁免");
        var snapshot=DirectoryFor(decorated);
        try{
            await NativeCreator.RecheckArchiveHead(snapshot,_=>Task.FromResult(JsonSerializer.Serialize(new{
                code=0,total=1,rows=new[]{new{aid=peer.Aid,bvid=peer.Bvid,title=peer.Title,state=-1,reason=peer.Reason}}})),
                ()=>{},[],new HashSet<long>{peer.Aid},pendingLabel:_=>throw new Exception("本集原稿不可走异集分支"));
            throw new Exception("本集原稿不得放宽");
        }catch(ArchiveRefreshRequiredException){check(true,"本集受保护 AID 仍逐字核对");}
        var stale=snapshot with{Captured=snapshot.Captured.AddMinutes(-48)};
        var fresh=DirectoryFor(peer);
        var run=item.ContinuousReview!.Value;
        check(!NativeCreator.SameUploadScope(stale,fresh,target.Collection)&&
            !NativeCreator.SameUploadScope(stale,fresh,target.Collection,db,target,item with{ContinuousReview=null})&&
            !NativeCreator.SameUploadScope(stale,fresh,target.Collection,db,target with{Uid=100},item)&&
            !NativeCreator.SameUploadScope(stale,fresh,target.Collection,db,target,item with{ContinuousReview=(run.Grant,[])}),
            "长传无当前授权、错账号、回执快照不符均拒绝");
        check(!NativeCreator.SameUploadScope(stale with{Videos=[decorated,new(555,"BV0000000555","其他作品",0,"开放浏览")]},
            fresh,target.Collection,db,target,item),"长传复核不能合并消失稿件与审核文字变动");
        var foreign=peer with{Aid=8240,Bvid="BV0000008240",Title="第240话【星港】"};
        await Compare(foreign with{Reason=decorated.Reason},foreign,false,"没有对应本机回执");
        var hidden=NativeCreator.StatusKey(peer with{Reason="未知文案及敏感字样 · 需验证 abc@example.invalid"});
        check(!hidden.Contains("敏感字样")&&!hidden.Contains("example")&&
            NativeCreator.StatusKey(decorated)!=NativeCreator.StatusKey(peer with{Reason="其他状态文案"}),
            "仅写入已知状态类别，不泄漏投稿说明");
    }
}
