using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // Creative center v3 9e1e3edb: epList.onVideoDelete -> deleteVideo(id).
    // The id belongs to a section episode. This operation must never take an archive id.
    async Task RemoveSeasonMember(OrderMember member,CancellationToken ct){
        var token=jar.GetCookies(new Uri(Member))["bili_jct"]?.Value;
        if(string.IsNullOrEmpty(token))throw new InvalidDataException("没有本次登录的写入授权。");
        using var form=new FormUrlEncodedContent(new Dictionary<string,string>{{"id",member.Id.ToString()},{"csrf",token}});
        Data(await Send(site,new(HttpMethod.Post,Member+"/x2/creative/web/season/section/episode/del"){Content=form},ct));
    }

    internal async Task<string> SubmitSeasonChoice(string database,CreatorDirectory snapshot,ExistingChoice selected,
        Func<string,bool> confirm,CancellationToken ct){
        var id=selected.Keep.Collection;
        if(!File.Exists(database)||Account is not {} user||!ReferenceEquals(snapshot,Directory)||
            !members.TryGetValue(id,out var original)||original.OnlySection is not long section||
            original.Members==null||!selected.Same(ExistingDuplicates.Choose(snapshot,selected.Keep)))
            throw new InvalidDataException("账号、分节或重复组变化，请重新同步并选择。");
        var plan=ExistingDuplicates.Choose(snapshot,selected.Keep);
        var uid=user.Uid;
        var season=snapshot.Seasons.Single(s=>s.Id==id);
        var videos=snapshot.Videos.ToDictionary(v=>v.Aid);
        var initial=season.Members.ToArray();
        var expected=initial;
        using var db=new Store(database);
        var pending=Path.GetFullPath(database)+$".order-{uid}-{id}.pending";
        if(File.Exists(pending)||plan.Remove.Any(x=>db.ManualSeasonExclusions(uid).Contains((id,x.Aid))))
            throw new InvalidDataException("已有移出或核序待核记录，禁止重发。请重新同步核对。");
        void Guard(){
            ct.ThrowIfCancellationRequested();
            if(!ReferenceEquals(Directory,snapshot)||Account?.Uid!=uid||snapshot.Captured>DateTimeOffset.UtcNow||
               DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40)||!season.Members.SequenceEqual(initial)||
               !plan.Same(ExistingDuplicates.Choose(snapshot,plan.Keep)))
                throw new InvalidDataException("账号目录过期或选择已改变，请重新同步。");
        }
        void Verify(NativeMembers group){
            if(group.Id!=id||group.Title!=season.Title||group.OnlySection!=section||group.Count!=expected.Length||
               group.Members==null||!group.Members.SequenceEqual(expected))
                throw new InvalidDataException("合集成员或章节发生变化，停止操作并保留待核记录。");
        }
        async Task<(string Section,OrderMember[] Rows)> Read(){
            Guard();
            await Identity(ct);
            var raw=await Get(Member+"/x2/creative/web/season?id="+id,ct);
            var info=Field(raw,"season");
            RequireFree(raw);RequireFree(info);
            if(N(info,"state")!=0||N(info,"mid")!=uid)
                throw new InvalidDataException("合集账号归属或状态待核，禁止移出。");
            foreach(var item in new[]{raw,info}){
                var checkin=Field(item,"checkin");
                if(checkin.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
                   N(checkin,"status") is not (0 or 4 or 5))
                    throw new InvalidDataException("合集含打卡任务，移出可能使任务失效，已停止。");
            }
            Verify(await NativeMembers.ReadAsync(id,uid,raw,Section,ct));
            var detail=await Section(section,ct);
            RequireFree(Field(detail,"section"));
            return ExistingSection(detail,section,uid,season,videos,expected,true);
        }
        async Task CheckVideos(){
            await RecheckArchives(snapshot,n=>Page("videos",n,0,ct),Guard);
            foreach(var aid in initial){
                if(!details.TryGetValue(aid,out var d)||d.Bvid!=videos[aid].Bvid||d.Title!=videos[aid].Title||
                   d.State!=0||d.Published is not >0||d.Published>DateTimeOffset.UtcNow.AddMinutes(-5).ToUnixTimeSeconds()||
                   d.Scheduled>DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    throw new InvalidDataException("稿件日期不明、尚未稳定或身份变化，停止移出。");
            }
        }
        Guard();
        Verify(original);
        var before=await Read();
        var remaining=before.Rows;
        if(!confirm($"账号 {uid}  ·  小节 {before.Section}\n{plan.Preview}"))return "已取消，未移出任何稿件。";
        Guard();
        await CheckVideos();
        int count=0;
        foreach(var removal in plan.Remove){
            var fresh=await Read();
            if(fresh.Section!=before.Section||!fresh.Rows.SequenceEqual(remaining))
                throw new InvalidDataException("成员编号或标题变化，请重新核实。");
            var member=remaining.Single(m=>m.Aid==removal.Aid);
            if(member.Episode!=plan.Keep.Episode||member.Aid==plan.Keep.Aid||
               !remaining.Any(m=>m.Aid==plan.Keep.Aid&&m.Episode==member.Episode))
                throw new InvalidDataException("保留项或移出项身份错误。");
            Guard();
            if(count==0){
                using var file=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(file,new{uid,collection=id,section,at=DateTimeOffset.UtcNow,
                    keeper=plan.Keep.Aid,remove=plan.Remove.Select(r=>r.Aid),before=initial});
                file.Flush(true);
            }
            db.RecordSeasonRemoval(uid,removal,plan.Keep.Aid,section,member.Id,false);
            await RemoveSeasonMember(member,ct);
            remaining=remaining.Where(x=>x.Aid!=member.Aid).ToArray();
            expected=remaining.Select(x=>x.Aid).ToArray();
            var after=await Read();
            if(after.Section!=before.Section||!after.Rows.SequenceEqual(remaining))
                throw new InvalidDataException("移出后的回读与预期不一致，停止并保留待核记录。");
            await CheckVideos();
            Guard();
            db.RecordSeasonRemoval(uid,removal,plan.Keep.Aid,section,member.Id,true);
            count++;
        }
        File.Move(pending,pending[..^8]+"."+Guid.NewGuid().ToString("N")+".verified");
        return $"已保留 {plan.Keep.Bvid}，从合集移出 {count} 条，回读确认视频稿件均仍在账号中。";
    }
}
