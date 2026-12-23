using Xuji.Core;
using System.Diagnostics;
static class RevisionTests {
    public static async Task Run(string temp,string ffmpeg,string source,Action<bool,string> check,string? worker=null){
        bool external=worker!=null;
        void Verify(bool ok,string name)=>check(ok,(external?"07-39 后台 ":"07-39 修订 ")+name);
        void Supply(bool ok,string name){if(!external)check(ok,"04-23 补源 "+name);}
        static async Task<bool> Refused(Func<Task> fn){
            try{await fn();return false;}
            catch(Exception e) when(e is InvalidOperationException or InvalidDataException or IOException or OperationCanceledException){return true;}
        }
        const string id="RevisionShow",account="xuji-offline-media";
        var root=Directory.CreateDirectory(Path.Combine(temp,"修订-"+Guid.NewGuid().ToString("N"))).FullName;
        var path=Path.Combine(root,"revision.db");
        using var s=new Store(path);
        if(Store.InstalledVersion is {} installed)s.ActivateRelease(installed);
        s.ConfigureEncoder(ffmpeg);
        s.UpsertLibraryShow(id,"修订样片","",[],"");
        foreach(var key in new[]{"tracking","download","upload"})s.SetPermission(id,key,true);
        var platform=new DurableOfflinePlatform(path+".simulated-platform.db");
        s.StartDrill();
        async Task<ReviewEvidence> Old(int episode,string reason,bool sourceReady=true,int? state=-2){
            var flow=new OfflineSubmissionFlow(s,platform);
            var r=await flow.Execute(account,id,1,episode,"old"+episode,s.Control().Generation);
            var data=new ReviewEvidence(r,state,reason,"旧版",true,sourceReady);
            s.RecordReview(data);return data;
        }
        var one=await Old(1,"标题不符",false);var two=await Old(2,"简介需修改",true,-50);
        await Old(3,"标题不符，版权争议");await Old(4,"标题不符",true,null);
        await Old(5,"标题不符，音轨无声");await Old(6,"公开",true,0);
        var clip1=Path.Combine(root,"修订样片 S1 第01集.mp4");
        var clip2=Path.Combine(root,"修订样片 S1 第02集.mp4");
        File.Copy(source,clip1);File.Copy(source,clip2);
        s.Stop();
        s.SetPermission(id,"upload",false);
        Supply(s.CorrectionCandidates("").Count==0,"上传名单外不申请");
        s.SetPermission(id,"upload",true);
        var list=s.CorrectionCandidates("");
        Verify(list.Select(x=>x.Old.Episode).SequenceEqual([1,2]),"仅单一明确原因且已终局的最新稿进入");
        var first=list[0];var second=list[1];
        Supply(s.CorrectionCandidates("标题").Single()==first&&!s.RevisionRows().Any(),"筛选预览不创建补源请求");
        Supply(await Refused(()=>Task.FromResult(s.RequestRevisionSources([first],false))),"未授权不申请");
        Supply(await Refused(()=>Task.FromResult(s.RequestRevisionSources([first,second],true)))&&!s.RevisionRows().Any(),"混入已有源项目整批回滚");
        Supply(s.RequestRevisionSources([first],true)==1&&s.RequestRevisionSources([first],true)==0,"反复申请只登记一次");
        var prior=s.RevisionRows().Single();s.CancelRevision(prior);
        Supply(await Refused(()=>Task.Run(()=>s.CancelRevision(prior))),"过期取消不作用于新任务");
        s.RequestRevisionSources([first],true);
        using(var copy=new Store(path))Supply(copy.RevisionRows().Count(x=>x.State=="待补源")==1&&copy.RenderJobs().Count==0,"重开保留补源，无空渲染");
        Verify(await Refused(()=>s.InspectRevision(new(first,clip2,"正确标题"))),"季集错配阻断");
        Verify(await Refused(()=>s.InspectRevision(new(first,clip1,"  "))),"空修正值阻断");
        var p=await s.InspectRevision(new(first,clip1,"修正后的标题"));
        var q=await s.InspectRevision(new(second,clip2,"修正后的简介"));
        Verify(p.Version!=q.Version&&p.Digest==q.Digest&&p.Recipe!=q.Recipe,"同片不同回执字段生成独立版本");
        Verify(await Refused(()=>s.ConfirmRevisions([p,q],false)),"不确认不入队");
        Verify(await Refused(()=>s.ConfirmRevisions([p,p],true)),"禁止重复尝试");
        File.AppendAllText(clip2,"changed");
        Verify(await Refused(()=>s.ConfirmRevisions([p,q],true))&&!s.RevisionRows().Any(x=>x.State=="已确认"),"确认前第二项变化整批阻断");
        File.Copy(source,clip2,true);
        s.SetPermission(id,"upload",false);
        Verify(await Refused(()=>s.ConfirmRevisions([p,q],true)),"权限收回不放行");
        s.SetPermission(id,"upload",true);
        Verify(await s.ConfirmRevisions([q,p],true)==2&&s.Control().Intent=="stopped"&&s.RenderJobs().Count==0,"批量确认后保持停机，缺源单原位交接");
        Verify(!s.CorrectionCandidates("").Any()&&await Refused(()=>s.ConfirmRevisions([p],true)),"已确认不重复入队");
        var before=s.Submissions().Count;
        s.StartDrill();
        if(external){
            var info=new ProcessStartInfo(worker!){UseShellExecute=false,CreateNoWindow=true};
            info.ArgumentList.Add("--db");info.ArgumentList.Add(path);
            using var child=Process.Start(info)!;
            try{
                var limit=DateTime.UtcNow.AddSeconds(32);
                while(!child.HasExited&&DateTime.UtcNow<limit&&s.RevisionRows().Count(x=>x.State=="回读一致")!=2)await Task.Delay(150);
                Verify(s.RevisionRows().Count(x=>x.State=="回读一致")==2,"独立 Worker 消费两份确认并逐条回查");
            }finally{
                if(!child.HasExited){await RuntimePaths.Send(path,"shutdown");if(!child.WaitForExit(7000))throw new Exception("修订 Worker 未退出");}
            }
            Verify(s.Control().Intent=="stopped","后台退出后停止");
        }else{
            s.SetScopePaused("upload","",true);await s.ProcessDelivery(platform,default);
            Verify(s.Submissions().Count==before,"全局上传暂停不提交");
            s.SetScopePaused("upload","",false);
            for(int i=0;i<8;i++)await s.ProcessDelivery(platform,default);
        }
        var done=s.RevisionRows().Where(x=>x.State=="回读一致").ToList();
        if(done.Count!=2)throw new Exception(string.Join(" ; ",s.RevisionRows().Select(x=>x.Label))+" / "+string.Join(";",s.PreviewDispatch(s.Dispatch())));
        Verify(done.Count==2&&s.Submissions().Count==before+2,"每一项仅新增一条模拟受理");
        using var other=new Store(path+".simulated-platform.db");
        Verify(done.All(x=>other.ReadRevisionPayload(x.Attempt) is {} payload&&payload.Parent==x.Target.Old.Attempt&&
            payload.Value==x.Proof!.Value&&payload.Digest==x.Proof.Digest&&payload.Version==x.Proof.Version),"独立模拟平台逐项回读字段、媒体指纹与修订来源");
        Verify(done.All(x=>s.ReviewHistory().Any(y=>y.Evidence.Receipt.Attempt==x.Attempt&&y.Evidence.RevisionOf==x.Target.Old.Attempt&&y.Evidence.State==null))&&!s.ReviewBlocks().Any(),"模拟受理不等于公开，不计失败");
        Verify(done.All(x=>x.Bvid!=x.Target.OldId)&&MediaEngine.Hash(clip1)==MediaEngine.Hash(source),"新旧身份独立，原件不变");
        if(external)return;
        s.Stop();s.StartDrill();await s.ProcessDelivery(platform,default);
        Verify(s.Submissions().Count==before+2,"停止重启不重复交付");
        await Old(8,"音轨无声");await Old(9,"封面不符");s.Stop();
        var clip9=Path.Combine(root,"修订样片 S1 第09集.mp4");File.Copy(source,clip9);
        var cover=Path.Combine(root,"修正.jpg");
        var target=s.CorrectionCandidates("封面").Single();
        Verify(await Refused(()=>s.InspectRevision(new(target,clip9,clip9))),"视频不能作为修正封面");
        await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-i",clip9,"-frames:v","1","-y",cover]);
        var image=await s.InspectRevision(new(target,clip9,cover));
        Verify(image.CoverDigest==MediaEngine.Hash(cover),"封面解码后冻结图片指纹");
        File.WriteAllText(cover,"invalid");
        Verify(await Refused(()=>s.ConfirmRevisions([image],true)),"确认前替换封面阻断");
        var clip8=Path.Combine(root,"修订样片 S1 第08集.mp4");
        File.Copy(source,clip8);
        var candidate=s.CorrectionCandidates("音轨").Single();
        var draft=await s.InspectRevision(new(candidate,clip8,"已恢复音轨"));
        s.Stop();
        Verify(await Refused(()=>s.ConfirmRevisions([draft],true)),"代次变化使确认失效");
        draft=await s.InspectRevision(new(s.CorrectionCandidates("音轨").Single(),clip8,"已恢复音轨"));
        await s.ConfirmRevisions([draft],true);
        File.AppendAllText(clip8,"tampered");s.StartDrill();
        for(int i=0;i<4;i++)await s.ProcessDelivery(platform,default);
        Verify(s.RevisionRows().Last().State=="需重新预览"&&s.Submissions().Count==before+4,"执行前文件变化不触发模拟投稿");
        s.Stop();
    }
}