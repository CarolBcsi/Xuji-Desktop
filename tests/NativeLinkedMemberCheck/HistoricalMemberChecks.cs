using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xuji.Core;
using static Fixture;

// A historic edit has already been confirmed in the same collection. The site
// uses an earlier translation of the title. Every request must be read-only.
sealed class HistoricalMemberChecks:HttpMessageHandler {
    const string Short="晴空★列车",Long="开往夏天的晴空列车";
    internal long[] Members=[1,2,3];
    internal bool Conflict,NoShort,Extra;
    internal long Page=502,SectionPage=502;
    internal int Writes;
    static string Title(long n)=>$"第{n}话『{Long}』【简中字幕】";
    string Label(long aid)=>aid==1&&!NoShort?Short+" 第一集":aid==4?Title(2):Title(aid);
    object Archive(long aid)=>new{aid,mid=Uid,bvid=Bv(aid),title=Label(aid),state=0,state_desc=Open,videos=1};
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        if(request.Method!=HttpMethod.Get){Writes++;throw new Exception("异名旧稿禁止任何远端写入");}
        var section=SectionData(Members);
        var episodes=Members.Select(aid=>new{id=Id(aid),aid,sectionId=Section,state=0,
            title=aid==1?$"【{Long}】 第1话 【中文字幕】":Label(aid),
            cid=aid==2?SectionPage:500+aid,archive=Archive(aid)}).ToArray();
        var season=new{id=Collection,title=Conflict?"另一部完全不同的作品":$"全12集【{Long}】【简中字幕】周六更新",
            state=0,mid=Uid,epCount=Members.Length};
        long[] all=Extra?[1,2,3,4]:[1,2,3];
        object data=request.RequestUri!.AbsolutePath switch{
            "/x/web-interface/nav"=>new{isLogin=true,mid=Uid,uname="offline"},
            "/x/web/archives"=>new{page=new{count=all.Length},arc_audits=all.Select(a=>new{Archive=Archive(a)})},
            "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season}}},
            "/x2/creative/web/season"=>new{season,sections=new{sections=new[]{new{section,episodes}}}},
            "/x2/creative/web/season/section"=>new{section,episodes=new{episodes}},
            "/x/web-interface/view"=>new{aid=2,bvid=Bv(2),title=Title(2),state=0,owner=new{mid=Uid},
                cid=Page,videos=1,season_id=Collection,pages=new[]{new{cid=Page,page=1}}},
            _=>throw new Exception("意外请求 "+request.RequestUri.AbsolutePath)
        };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))});
    }
    internal static async Task Run(string root,Action<bool,string> check){
        RuntimePaths.TestDirectory=Directory.CreateDirectory(Path.Combine(root,"异名回读")).FullName;
        using var db=new Store(RuntimePaths.Database);
        var remote=new HistoricalMemberChecks();
        using var client=new NativeCreator(remote,remote);
        await client.RestoreRemembered(new OfflineProfile(),default);
        db.UpsertLibraryShow("rail",Short,Short,[],Collection.ToString());
        db.SaveBangumiCalendar([new(101,Short,Short,3,2026)]);
        db.BindBangumi("rail",101);
        foreach(var key in new[]{"tracking","download","upload"})db.SetPermission("rail",key,true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var grant=NativeAutoSlot.Arm(db,Uid,null,true,DateTimeOffset.UtcNow,true);
        var now=DateTimeOffset.UtcNow;
        var digest=new string('C',64);
        var initial=new NativePost(Uid,Collection,2,Title(2),digest,0,"","传输中",now);
        db.ClaimPost(initial);
        db.AdvancePost(initial,"已受理",2,Bv(2));
        var directory=await client.Sync(null,default);
        db.ObserveReviews(Uid,directory);
        var old=new DirectoryVideo(2,Bv(2),Title(2),0,Limited);
        var item=new NativeRepairItem(Uid,"rail",101,1,Collection,2,old,Collection,"历史公开","限流","");
        var identity=HistoricalRepairEvidence.Key(item);
        var proof=new HistoricalTrafficProof(Uid,2,302,27,1200,identity);
        item=item with{Traffic=proof};
        var edit=new NativeHistoricalEdit(item,"历史成片.mp4",digest,new("原片.mp4",1280,720,new string('A',64)),27,
            new(502,now.AddMinutes(-10),true,302),now.AddMinutes(-9)){
            TrafficEdit=proof.Reservation(item,digest,1500,now.AddMinutes(-11))};
        NativePost Post()=>db.NativePosts(Uid).Single();
        async Task<string> Read(){
            await client.Sync(null,default);
            return await client.Reconcile(RuntimePaths.Database,Post(),default,grant);
        }
        async Task Hold(string label){
            var before=Post();
            await Read();
            check(Post()==before&&remote.Writes==0,label);
        }
        await Hold("没有确认过旧稿编辑，仅凭长短名称共存不推进");
        if(!RuntimePaths.TestDirectory.StartsWith(root+Path.DirectorySeparatorChar))throw new Exception();
        using(var c=new SqliteConnection("Data Source="+RuntimePaths.Database)){
            c.Open();
            using var cmd=c.CreateCommand();
            cmd.CommandText="""
                CREATE TABLE IF NOT EXISTS native_historical_edit(uid INTEGER, aid INTEGER,season INTEGER,ep INTEGER,
                   identity TEXT,record TEXT,confirmed INTEGER);
                INSERT INTO native_historical_edit VALUES($uid,2,$season,2,$identity,$record,1)
                """;
            cmd.Parameters.AddWithValue("$uid",Uid);
            cmd.Parameters.AddWithValue("$season",Collection);
            cmd.Parameters.AddWithValue("$identity",identity);
            cmd.Parameters.AddWithValue("$record",JsonSerializer.Serialize(edit));
            cmd.ExecuteNonQuery();
        }
        remote.Members=[1,3];
        await Hold("已从原合集移出的异名旧稿不得靠历史证明补入");
        remote.Members=[1,2,3];
        remote.NoShort=true;
        await Hold("短名称成员消失后不沿用旧证据");
        remote.NoShort=false;
        remote.Conflict=true;
        await Hold("相同合集编号但题材已改不推进");
        remote.Conflict=false;
        remote.Extra=true;
        await Hold("另有同集稿时不推断唯一归属");
        remote.Extra=false;
        remote.Page=999;
        await Hold("同一稿被换片后不可复用历史视频编号");
        remote.Page=502;
        string result=await Read();
        check(Post().Stage=="等待排序"&&remote.Writes==0,"恢复唯一原稿关系后独立读回成员 · "+result);
        remote.Members=[1,3,2];
        await Hold("异名历史证明不授权重排");
        remote.Members=[1,2,3];
        remote.SectionPage++;
        await Hold("同一成员指向其他视频时不能确认顺序");
        remote.SectionPage--;
        result=await Read();
        check(Post().Stage=="已公开入集并核序"&&remote.Writes==0,"已有公开单 P 原位完成核序，全程零写入 · "+result);
        grant.Cancel();
    }
}
