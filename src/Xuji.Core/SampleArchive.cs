namespace Xuji.Core;

public sealed partial class Store {
    // Local simulated platform only. An accepted receipt starts under review.
    // The first accepted AID identifies this synthetic season, not an online collection.
    void InitSampleArchive(){
        InitFixtureReceipts();
        Exec("""
        CREATE TABLE IF NOT EXISTS sample_public(
          attempt TEXT PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,
          episode INTEGER NOT NULL, position INTEGER,
          UNIQUE(show_id,season,episode), UNIQUE(show_id,season,position))
        """);
    }
    Delivery VerifiedSample(long id,bool writing){
        var d=Deliveries().Single(x=>x.RenderId==id);
        if(d.State!="回读一致"||d.Aid<=0)throw new InvalidOperationException("请选择已回读一致的样片");
        if(writing){
            if(IsReviewBlocked(d.Show,d.Season,d.Episode))throw new InvalidOperationException("审核剔除，禁止修改模拟档案");
            if(!Dispatch().Upload)throw new InvalidOperationException("当前模式不允许修改模拟档案");
            var p=Shows().Single(x=>x.Id==d.Show);
            if(!new Permissions(p.Tracking,p.Download,p.Upload).CanUpload||!CanRunScope("upload",d.Show))
                throw new InvalidOperationException("请核对三项权限、暂停范围及队列运行状态");
        }
        return d;
    }
    CollectionSnapshot ReadSampleArchive(Store platform,Delivery selected){
        var deliveries=Deliveries().Where(x=>x.Show==selected.Show&&x.Season==selected.Season&&x.State=="回读一致")
            .OrderBy(x=>x.Aid).ToArray();
        var published=new Dictionary<string,(int episode,int? position)>();
        using(var c=platform.Cmd("SELECT attempt,episode,position FROM sample_public WHERE show_id=$0 AND season=$1",selected.Show,selected.Season))
        using(var r=c.ExecuteReader())while(r.Read())published.Add(r.GetString(0),(r.GetInt32(1),r.IsDBNull(2)?null:r.GetInt32(2)));
        var members=new SortedDictionary<int,long>();
        var items=new List<ArchiveItem>();
        var journal=Submissions().ToDictionary(x=>x.Attempt);
        foreach(var d in deliveries){
            var receipt=platform.ReadFixtureReceipt(SampleAccount,d.Attempt);
            if(receipt==null||receipt.Aid!=d.Aid||!journal.TryGetValue(d.Attempt,out var row)||
                row.State!="accepted"||receipt.Bvid!=row.Bvid)throw new InvalidOperationException("模拟平台回执缺失或冲突");
            bool visible=published.Remove(d.Attempt,out var entry);
            if(visible&&entry.episode!=d.Episode)throw new InvalidOperationException("模拟季集身份冲突");
            if(entry.position is int pos)members.Add(pos,d.Aid);
            items.Add(new(d.Aid,receipt.Bvid,d.Episode,visible?"public":"review"));
        }
        if(published.Count!=0||!members.Keys.SequenceEqual(Enumerable.Range(1,members.Count)))
            throw new InvalidOperationException("模拟成员或顺序不完整");
        return new(SampleAccount,selected.Show,selected.Season,deliveries.First().Aid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset.UtcNow,1,[1],items.Count,true,members.Count,items.ToArray(),members.Values.ToArray());
    }
    T SampleTransaction<T>(long id,bool writing,Func<Store,Delivery,CollectionSnapshot,T> action)=>WithCollectionPage(SampleAccount,()=>Atomic(()=>{
        var selected=VerifiedSample(id,writing);
        using var platform=new Store(db.DataSource+".simulated-platform.db");
        platform.InitSampleArchive();
        return platform.Atomic(()=>action(platform,selected,ReadSampleArchive(platform,selected)));
    }));
    public CollectionSnapshot SampleSnapshot(long id)=>SampleTransaction(id,false,(_,_,snapshot)=>snapshot);
    public void PublishSample(long id)=>SampleTransaction(id,true,(platform,d,snapshot)=>{
        if(snapshot.Archives.Single(x=>x.Aid==d.Aid).State=="public")return false;
        platform.Exec("INSERT INTO sample_public(attempt,show_id,season,episode) VALUES($0,$1,$2,$3)",d.Attempt,d.Show,d.Season,d.Episode);
        ScheduleSeason(d);Event("SAMPLE_PUBLIC",d.Attempt);return true;
    });
    public CollectionSnapshot ApplySampleOrder(long id,CollectionSnapshot preview)=>WithCollectionPage(SampleAccount,()=>ApplyOrderUnderLease(id,preview));
    CollectionSnapshot ApplyOrderUnderLease(long id,CollectionSnapshot preview){
        SampleTransaction(id,true,(platform,d,current)=>{
            var plan=CollectionReview.Analyze(preview,DateTimeOffset.UtcNow);
            if(!plan.Verified||plan.Order.Length==0||preview.Account!=current.Account||preview.Show!=current.Show||
                preview.Season!=current.Season||preview.Collection!=current.Collection||
                !preview.Archives.SequenceEqual(current.Archives)||!preview.Members.SequenceEqual(current.Members))
                throw new InvalidOperationException("无公开稿、快照失效或成员变化，请重新预览");
            SaveOrder(platform,d,current,plan.Order);
            ScheduleSeason(d);Event("SAMPLE_ORDER_SAVED",d.Show+" S"+d.Season+" "+string.Join(",",plan.Order));
            return true;
        });
        var after=SampleSnapshot(id);
        if(!CollectionReview.Confirm(preview,after,DateTimeOffset.UtcNow))throw new InvalidOperationException("模拟保存后回读不一致，请重新预览");
        Event("SAMPLE_ORDER_VERIFIED",after.Collection);
        return after;
    }
    static void SaveOrder(Store platform,Delivery d,CollectionSnapshot current,long[] order){
            platform.Exec("UPDATE sample_public SET position=NULL WHERE show_id=$0 AND season=$1",d.Show,d.Season);
            var episodes=current.Archives.ToDictionary(x=>x.Aid,x=>x.Episode);
            for(int i=0;i<order.Length;i++){
                using var c=platform.Cmd("UPDATE sample_public SET position=$0 WHERE show_id=$1 AND season=$2 AND episode=$3",i+1,d.Show,d.Season,episodes[order[i]]);
                if(c.ExecuteNonQuery()!=1)throw new InvalidOperationException("成员已变化，回滚排序");
            }
    }
}
