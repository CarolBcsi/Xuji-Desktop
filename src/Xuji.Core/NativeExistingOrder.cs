using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    static void RequireFree(JsonElement item){
        foreach(string key in new[]{"is_pay","isPay","charging_pay","chargingPay","season_price","seasonPrice"})
            if(Field(item,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)&&N(item,key)!=0)
                throw new InvalidDataException("付费或充电状态待核，禁止移出。");
    }
    internal sealed record OrderMember(long Aid,long Id,int Episode,string Title);
    internal static (string Section,OrderMember[] Rows) ExistingSection(JsonElement detail,long section,long uid,
        DirectorySeason group,IReadOnlyDictionary<long,DirectoryVideo> videos,long[] expected,bool allowDuplicateNumbers=false,
        IReadOnlySet<long>? retained=null,bool allowCaptionLabels=false,Func<DirectoryVideo,long,string,bool>? untouchedLabel=null){
        var name=ValidateSection(detail,section,group.Id);
        static void Check(JsonElement row,string key,long expected){
            if(Field(row,key).ValueKind is not JsonValueKind.Undefined&&N(row,key)!=expected)
                throw new InvalidDataException("章节或稿件归属发生变化。");
        }
        var info=Field(detail,"section");
        Check(detail,"mid",uid);Check(info,"mid",uid);Check(info,"seasonId",group.Id);Check(info,"season_id",group.Id);
        Check(info,"state",0);
        if(name is not ("正片" or "默认" or "默认章节" or "默认分节" or "默认小节")&&name!=group.Title)
            throw new InvalidDataException("小节标题不是正片、默认章节或本合集名称，保留原顺序。");
        if(!allowDuplicateNumbers)NativeOrder.Plan(detail,section,expected);
        foreach(var key in new[]{"epCount","ep_count","episode_count"})Check(info,key,expected.Length);
        var episodes=Field(detail,"episodes");
        if(episodes.ValueKind==JsonValueKind.Object)episodes=Field(episodes,"episodes");
        if(episodes.ValueKind!=JsonValueKind.Array||episodes.GetArrayLength()!=expected.Length||expected.Length==0||
           expected.Distinct().Count()!=expected.Length)throw new InvalidDataException("小节成员不全或重复。");
        var seen=new HashSet<long>();
        var rows=new List<OrderMember>();
        foreach(var e in episodes.EnumerateArray()){
            var archive=Field(e,"archive");
            var aid=expected[rows.Count];
            if(N(e,"id") is not long member||member is <1 or >9007199254740991||!seen.Add(member))
                throw new InvalidDataException("小节成员编号不明或重复。");
            if((N(e,"aid")??N(archive,"aid"))!=aid||!videos.TryGetValue(aid,out var video))
                throw new InvalidDataException("分节顺序与合集顺序不一致。");
            bool keep=retained?.Contains(aid)==true&&video.State is -4 or -2;
            Check(e,"state",keep&&N(e,"state")==video.State?video.State:0);
            Check(archive,"state",keep?video.State:0);
            foreach(var row in new[]{e,archive}){
                Check(row,"aid",aid);
                if(allowDuplicateNumbers)RequireFree(row);
                Check(row,"mid",uid);Check(row,"seasonId",group.Id);Check(row,"season_id",group.Id);
                Check(row,"sectionId",section);Check(row,"section_id",section);
                if(Field(row,"bvid").ValueKind!=JsonValueKind.Undefined&&S(row,"bvid")!=video.Bvid)
                    throw new InvalidDataException("稿件 BVID 已变化。");
            }
            var title=S(e,"title");
            var number=ExistingOrder.Episode(video.Title);
            if(number==0||!keep&&video.State!=0||Field(archive,"title").ValueKind!=JsonValueKind.Undefined&&S(archive,"title")!=video.Title||
               title!=video.Title&&!(ExistingOrder.Episode(title)==number&&ExistingOrder.Stem(title)=="")&&
               !(title==""&&S(archive,"title")==video.Title)&&
               !(allowCaptionLabels&&(NativeMemberTitleWork.CaptionOnly(title,video.Title)||
                  ExistingOrder.Episode(title)==number&&untouchedLabel?.Invoke(video,member,title)==true)))
                throw new InvalidDataException("小节集号或题名与账号目录不一致。");
            rows.Add(new(aid,member,number,title));
        }
        return (name,rows.ToArray());
    }

    // A manual, single-season edit. No membership, caption or upload changes.
    internal async Task<string> RepairExistingOrder(string database,CreatorDirectory snapshot,long collection,
        Func<string,bool> confirm,CancellationToken ct){
        if(!File.Exists(database)||Account is not {} account||!ReferenceEquals(snapshot,Directory)||
           !members.TryGetValue(collection,out var group)||group.OnlySection is not long section||group.Members==null)
            throw new InvalidDataException("需要本次账号同步确认的唯一有效小节。");
        var uid=account.Uid;
        var season=snapshot.Seasons.Single(x=>x.Id==collection);
        var original=season.Members.ToArray();
        var videos=snapshot.Videos.ToDictionary(x=>x.Aid);
        var key=collection.ToString();
        using var db=new Store(database);
        var owner=Permission(db,key);
        var subject=db.BangumiFor(owner.Id);
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(Account?.Uid!=uid||!ReferenceEquals(Directory,snapshot)||snapshot.Captured>DateTimeOffset.UtcNow||
               DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40)||Permission(db,key)!=owner||
               db.BangumiFor(owner.Id)!=subject||db.ReviewBlocks().Any(b=>b.Show==owner.Id)||
               db.NativePosts(uid).Any(p=>p.Collection==collection&&(p.Stage=="排序待核"||
                   DateTimeOffset.UtcNow-p.Updated<TimeSpan.FromMinutes(5))))
                throw new InvalidDataException("同步过期、名单变动、复核未完成或新稿未稳定，请稍后重新同步。");
        }
        void Verify(NativeMembers live,long[] expected){
            if(live.Id!=collection||live.Title!=season.Title||live.OnlySection!=section||live.Count!=expected.Length||
               live.Members==null||!live.Members.SequenceEqual(expected))
                throw new InvalidDataException("合集标题、小节、顺序或成员与预期不符，请重新同步核对。");
        }
        Guard();
        Verify(group,original);
        ExistingOrderRow Preflight(){
            var row=ExistingOrder.Audit(snapshot,db).Single(x=>x.Id==collection);
            if(!row.CanRepair||!season.Members.SequenceEqual(original))
                throw new InvalidDataException($"已停止核序。{row.Status} {row.Protection}");
            foreach(var aid in original){
                var v=videos[aid];
                if(!details.TryGetValue(aid,out var d)||d.Bvid!=v.Bvid||d.Title!=v.Title||d.State!=0||
                   d.Published is not >0||d.Published>DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds()||
                   d.Scheduled>DateTimeOffset.UtcNow.ToUnixTimeSeconds()||d.Parts is >1)
                    throw new InvalidDataException("稿件发布时间不足五分钟、日期不明、身份变化或分 P 待核。");
            }
            return row;
        }
        var plan=Preflight();
        var pending=Path.GetFullPath(database)+$".order-{uid}-{collection}.pending";
        if(File.Exists(pending))throw new InvalidDataException("上次保存结果未确认，禁止重发，请先核对平台和本地核序记录。");
        await Identity(ct);
        Verify(await ReadMembers(collection,ct),original);
        var before=ExistingSection(await Section(section,ct),section,uid,season,videos,original);
        var desired=before.Rows.OrderBy(x=>x.Episode).ToArray();
        if(!confirm(before.Section))return "已取消，未保存合集顺序。";
        Guard();
        await Identity(ct);
        await RecheckArchives(snapshot,n=>Page("videos",n,0,ct),Guard);
        Verify(await ReadMembers(collection,ct),original);
        var latest=ExistingSection(await Section(section,ct),section,uid,season,videos,original);
        if(before.Section!=latest.Section||!before.Rows.SequenceEqual(latest.Rows)||Preflight().Desired!=plan.Desired)
            throw new InvalidDataException("预览后的章节或成员发生变化，请重新同步。");
        Guard();
        using(var file=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            JsonSerializer.Serialize(file,new{uid,collection,section,at=DateTimeOffset.UtcNow,
                before=original,desired=desired.Select(r=>r.Aid)});
            file.Flush(true);
        }
        await Post("/x2/creative/web/season/section/edit",_=>new{
            section=new{id=section,type=1,seasonId=collection,title=before.Section},
            sorts=desired.Select((r,i)=>new{id=r.Id,sort=i+1}).ToArray(),captcha_token=""
        },ct);
        await Identity(ct);
        var expected=desired.Select(r=>r.Aid).ToArray();
        var after=ExistingSection(await Section(section,ct),section,uid,season,videos,expected);
        if(after.Section!=before.Section||!after.Rows.SequenceEqual(desired))
            throw new InvalidDataException("保存后小节回读不一致，停止并保留待核记录。");
        Verify(await ReadMembers(collection,ct),expected);
        File.Move(pending,pending[..^8]+"."+Guid.NewGuid().ToString("N")+".verified");
        return $"《{season.Title}》已回读核实 {desired.Length} 条稿件的顺序，成员未增减。";
    }
}
