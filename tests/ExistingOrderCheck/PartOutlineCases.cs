using System.Text.Json;
using Xuji.Core;

static partial class Program {
    static void ReplayPartOutlines(string name){
        var report=NativeArchiveHistory.Load(name);
        using var document=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"Xuji","CreatorReports",name)));
        var snapshot=document.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        Assert(snapshot.Captured==report.Captured,"report changed");
        var rows=ExistingOrder.Audit(snapshot);
        var duplicates=ExistingDuplicates.List(snapshot);
        int original=duplicates.Length;
        var projected=ExistingPartOutline.Project(snapshot,report.Uid,[],rows,ref duplicates);
        Console.WriteLine($"read-only {snapshot.Captured:u} projections={projected} duplicateCandidates={original} remaining={duplicates.Length}");
        foreach(var row in rows.Where(r=>r.Status is "分 P 待核" or "分 P 重叠"))
            Console.WriteLine($"{row.Status} {row.Current} {row.Protection} CanRepair={row.CanRepair}");
    }
    static async Task RunPartOutlineTests(){
        const string series="星港 第二季 特别篇",title="【星港 第二季 特别篇】 全三集【简中字幕】";
        int assertions=0;
        void Check(bool good,string name){
            Assert(good,name);
            Console.WriteLine($"PASS {++assertions} {name}");
        }
        async Task<(ExistingOrderRow Row,ExistingDuplicate[] Duplicate)> Simulate(int[] heads,string situation="normal"){
            var fake=new Platform();
            using var client=new NativeCreator(fake,fake);
            await client.RestoreRemembered(new Profile(),default);
            var posts=heads.Select((ep,i)=>new DirectoryVideo(i+1,Code(i+1),$"【{series} 全三集】第{ep}话【简中字幕】",0,"")).ToArray();
            var group=situation=="ordinary"?title.Replace(" 特别篇",""):title;
            if(situation=="ordinary")posts=posts.Select(p=>p with{Title=p.Title.Replace(" 特别篇","")}).ToArray();
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,posts,[new(72,group,0,posts.Length,posts.Select(v=>v.Aid).ToArray(),true)],1);
            var original=JsonSerializer.Serialize(directory);
            var audits=posts.Select((p,i)=>{
                int ep=heads[i];
                int count=situation=="single"?1:4-ep;
                var parts=Enumerable.Range(1,count).Select(index=>new{
                    title=(situation,index,i) switch{
                        ("other-season",1,0)=>"【星港 第三季 特别篇 全三集】第1话",
                        ("two-episodes",1,0)=>"第1话 第2话",
                        ("bare",1,0)=>"01",
                        ("bad-order",1,0)=>"第2话",
                        _=>$"第{ep+index-1}话"
                    },cid=situation=="repeat-cid"&&i==0?100:i*100+index,
                    aid=situation=="other-aid"&&i==0?987:p.Aid,page=index
                }).ToArray();
                return new{Archive=new{aid=p.Aid,bvid=p.Bvid,title=p.Title,state=0,mid=99,season_id=situation=="other-group"?73:72,
                    videos=situation=="count"?10:count},Videos=parts};
            }).ToArray();
            client.ProjectVideos(JsonSerializer.SerializeToElement(new{page=new{count=posts.Length},arc_audits=audits}));
            var details=situation=="stale"?client.Details.Select(d=>d with{}).ToArray():client.Details;
            if(situation is "missing" or "ordinary")details=[];
            var members=await NativeMembers.ReadAsync(72,99,JsonSerializer.SerializeToElement(new{
                season=new{id=72,title=group,state=0,mid=99,epCount=posts.Length},
                sections=new[]{new{section=new{id=7,season_id=72,state=0,mid=99,epCount=posts.Length},
                    episodes=posts.Select((v,i)=>new{aid=v.Aid,cid=i*100+(situation=="different-cid"?2:1),sectionId=7}).ToArray()}}
            }),(_,_)=>throw new Exception("no additional requests"),default);
            ExistingPartOutline.Bind(directory,99,details.ToDictionary(v=>v.Aid),new(){[72]=members});
            if(situation=="normal"&&heads.Length==3){
                var observations=ExistingPartOutline.For(directory,99,directory.Seasons[0]);
                Check(observations.Values.Count(x=>x.Count>1&&x.State=="first_cid_match")==2&&
                    ExistingPartOutline.GroupState(directory,99,directory.Seasons[0])=="part_overlap",
                    "两个多 P 成员首 CID 归属一致，不再判重复");
                Check(ExistingPartOutline.For(directory,100,directory.Seasons[0]).Count==0&&
                    ExistingPartOutline.For(directory with{},99,directory.Seasons[0]).Count==0,"不同账号及旧目录不得套用首 P 证据");
            }
            if(situation=="different-cid")
                Check(ExistingPartOutline.For(directory,99,directory.Seasons[0])[1].State=="different_cid",
                    "小节 CID 与首 P 不符只读报告差异");
            var rows=ExistingOrder.Audit(directory);
            var duplicates=ExistingDuplicates.List(directory);
            ExistingPartOutline.Project(directory,situation=="owner"?100:99,details,rows,ref duplicates);
            Assert(original==JsonSerializer.Serialize(directory)&&fake.Writes==0&&!rows.Single().CanRepair,"read-only, no directory changes");
            return(rows.Single(),duplicates);
        }
        var proved=await Simulate([1,2,3]);
        Check(proved.Row.Status=="分 P 重叠"&&proved.Row.Current=="1–3 · 2–3 · 3"&&proved.Duplicate.Length==0&&
            proved.Row.Entries[0].Contains("P2 第2集"),"相同合集、稿件和 P 标题证明完整重叠，维持原顺序");
        foreach(string mode in new[]{"owner","other-aid","other-group","other-season","two-episodes","count","repeat-cid","stale","missing","bare","bad-order","different-cid"})
            Check((await Simulate([1,2,3],mode)).Row.Status!="分 P 重叠","资料不能证明完整范围 "+mode);
        var unresolved=await Simulate([1,2,2,3],"missing");
        Check(unresolved.Row.Status=="分 P 待核"&&unresolved.Row.Protection.Contains("4 条")&&unresolved.Duplicate.Length==0&&
            unresolved.Row.Current=="1 · 2 · 2 · 3","四份特别篇标题与声明数量不符，保留成员和真实标题序列");
        var extra=await Simulate([1,2,2,3]);
        Check(extra.Row.Status=="分 P 待核"&&extra.Duplicate.Length==0,"额外一份同编号稿不能硬合为三份");
        var single=await Simulate([1,2,2,3],"single");
        Check(single.Row.Status=="重复集号"&&single.Duplicate.Length==2&&single.Duplicate[0].Aid!=single.Duplicate[1].Aid,
            "实证两个不同来源单 P 稿仍列为同集号");
        var ordinary=await Simulate([1,2,2,3],"ordinary");
        Check(ordinary.Row.Status=="重复集号"&&ordinary.Duplicate.Length==2,"没有分 P 证据的常规作品仍识别普通同集号稿件");
        Check(ExistingPartOutline.PartEpisode("第2话 内嵌其他番名","【星港 全三集】第2话",1)==0,"带其他作品信息不可用");
        Check(ExistingPartOutline.PartEpisode("P01 第2话","【星港 全三集】第2话",1)==2&&
              ExistingPartOutline.PartEpisode("P01 第2话","【星港 全三集】第2话",2)==0&&
              ExistingPartOutline.PartEpisode("P02","【星港 全三集】第2话",2)==0,
            "逐 P 标签必须与位置吻合，且 P 编号不能充当集号");
        Console.WriteLine($"TOTAL {assertions} part-outline checks passed");
    }
}
