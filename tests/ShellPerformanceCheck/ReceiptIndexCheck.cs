using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

partial class Program {
    static void ReceiptIndexCheck(){
        var now=DateTimeOffset.UtcNow;
        const int size=3000;
        var videos=Enumerable.Range(1,size).Select(i=>new DirectoryVideo(i,"BV"+i.ToString("D10"),"样片 "+i,0,"")).ToArray();
        var groups=videos.Chunk(20).Select((chunk,i)=>new DirectorySeason(200+i,"常规 "+i,0,20,chunk.Select(x=>x.Aid).ToArray(),true)).ToArray();
        var directory=new CreatorDirectory(now,videos,groups,60);
        var posts=videos.Select((v,i)=>new NativePost(1,groups[i/20].Id,i%20+1,v.Title,"",v.Aid,v.Bvid,"已受理",now)).ToArray();
        NativeReceiptView[] views=[];
        Measure("receipts-3000",()=>{
            var index=new NativeReceiptIndex(directory);
            views=posts.Select(index.View).ToArray();
        });
        Check(views.Length==size&&views.All(x=>x.Online=="已公开 · 已入集"),"整批回执对应所选合集");
        var post=posts[0];var video=videos[0];var group=groups[0] with{Count=1,Members=[video.Aid]};
        var single=new CreatorDirectory(now,[video],[group],1);
        string State(CreatorDirectory view)=>NativeReceiptView.From(post,view).Online;
        Check(State(single with{Videos=[video,video with{State=-2}]})=="身份待核","同一 AID 重复出现不采信首条成功记录");
        Check(State(single with{Videos=[video,video with{Aid=2}]})=="身份待核","BV 重复必须重新核实");
        Check(State(single with{Videos=[video with{Aid=2}]})=="身份待核","原 BV 已关联其他 AID 时不得推断原稿消失");
        Check(State(single with{Videos=[]})=="等待回查","单次未返回不会直接判定已删除");
        Check(State(single with{Seasons=[group with{Count=2}]})=="已公开 · 待核入集","合集声明数量与成员不同时保留待核");
        Check(State(single with{Seasons=[group,group with{Id=300}]})=="已公开 · 待核入集","同一稿件多重归属不确认入集");
        Check(State(single with{Seasons=[group,group]})=="已公开 · 待核入集","重复合集标识不确认入集");
        Check(State(single with{Seasons=[group with{Count=2,Members=[1,1]}]})=="已公开 · 待核入集","同一合集重复成员不确认入集");
        Check(State(single with{Videos=[video with{State=-1}]})=="审核中","状态 -1 归审核中");
        Check(NativeReceiptView.From(post with{Aid=0,Bvid="",Stage="提交待核"},single).Online=="未确认受理","未受理占位保持待核");
        Check(State(single)=="已公开 · 已入集","上次异常数据不污染本次核对");
        JsonElement Summary(CreatorDirectory view)=>JsonSerializer.SerializeToElement(
            CreatorWorkspace.CollectionRow(view.Seasons[0],new NativeReceiptIndex(view),
                posts.ToLookup(p=>p.Collection),Array.Empty<NativeReview>().ToLookup(r=>r.Collection)));
        var checking=Summary(single with{Videos=[video with{State=-1}]}).GetProperty("statusCounts");
        Check(checking.GetProperty("underReview").GetInt32()==1&&checking.GetProperty("unknown").GetInt32()==0,
            "合集统计与回执一致，-1 计入审核中");
        var duplicate=Summary(single with{Videos=[video,video with{State=-2}]});
        Check(!duplicate.GetProperty("directoryComplete").GetBoolean()&&
            duplicate.GetProperty("statusCounts").GetProperty("published").GetInt32()==0,
            "合集统计排除身份冲突的稿件，不能多算已公开");
        Check(!Summary(single with{Videos=[]}).GetProperty("directoryComplete").GetBoolean()&&
            Summary(single).GetProperty("directoryComplete").GetBoolean(),"成员缺失时显示未核全，再出现时恢复");
        var members=JsonSerializer.SerializeToElement(CreatorWorkspace.CollectionMembersSnapshot(1,
            single with{Videos=[video,video with{Aid=2}]},group,[post],0,10));
        Check(members.GetProperty("items")[0].GetProperty("identityState").GetString()=="ambiguous"&&
            members.GetProperty("orderState").GetString()=="unverified","成员详情遇到 BV 冲突不能确认顺序");
        Check(members.GetProperty("directory").GetProperty("version").GetString()==members.GetProperty("expected_version").GetString(),
            "目录摘要和本次读取的版本一致");
    }
}
