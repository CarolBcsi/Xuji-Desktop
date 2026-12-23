using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // The caller has already confirmed the concrete account and restore scope. A fresh
    // full sync must still agree with the exact public members seen in that preview.
    internal Task<string?> RestoreMissingAsync(string database,long uid,
        IReadOnlySet<(string Show,int Subject,string Collection)> allowed,Action guard,
        Action<string,long,long> rebound,Func<int,CancellationToken,Task<byte[]>> cover,CancellationToken ct,
        MissingSeasonPlan? confirmed=null)=>RestoreMissingCore(database,uid,allowed,guard,rebound,cover,ct,confirmed,null);

    async Task<string?> RestoreMissingCore(string database,long uid,
        IReadOnlySet<(string Show,int Subject,string Collection)> allowed,Action guard,
        Action<string,long,long> rebound,Func<int,CancellationToken,Task<byte[]>> cover,CancellationToken ct,
        MissingSeasonPlan? confirmed,CreatorDirectory? justSynced){
        if(allowed.Count==0)return null;
        ct.ThrowIfCancellationRequested();guard();
        if(uid<=0||Account?.Uid!=uid||Directory is not {} first||!File.Exists(database))
            throw new InvalidDataException("请先核对账号并同步完整目录。");
        using var db=new Store(database);
        async Task<MissingSeasonPlan[]> Preview(CreatorDirectory directory)=>await Task.Run(()=>{
            using var read=new Store(database);
            return MissingSeasons.Preview(read,uid,directory);
        },ct);
        var plan=(await Preview(first)).FirstOrDefault(p=>p.Ready&&
            allowed.Contains((p.Show,p.Subject,p.CurrentId.ToString()))&&(confirmed==null||confirmed.Matches(p)));
        if(plan==null)return null;
        guard();
        var live=justSynced??await Sync(null,ct);
        if(justSynced!=null){
            if(!ReferenceEquals(justSynced,first)||confirmed==null||db.ReadReturn(uid,plan.Show) is not {Prepared:true})
                throw new InvalidDataException("解散后目录或恢复记录已变化，暂停回填。");
        }else if(!(await Preview(live)).Any(plan.Matches))return null;
        var state=db.ReadReturn(uid,plan.Show);
        var initialOwner=db.Shows().Single(row=>row.Id==plan.Show);
        var initialEntry=db.BangumiEntries().Single(row=>row.Id==plan.Subject);
        int number=db.WatchSeasonForReturn(initialOwner,initialEntry);
        long binding=plan.CurrentId;
        void Guard(){
            ct.ThrowIfCancellationRequested();guard();
            var excluded=db.ManualSeasonExclusions(uid);
            if(Account?.Uid!=uid||Directory!=live||DateTimeOffset.UtcNow-live.Captured>TimeSpan.FromMinutes(40)||
               db.Shows().SingleOrDefault(x=>x.Id==plan.Show)!=(initialOwner with{Season=binding.ToString()})||
               !db.BangumiEntries().Contains(initialEntry)||number<=0||
               plan.Members.Any(m=>excluded.Contains((plan.OldId,m.Aid))||excluded.Contains((binding,m.Aid))||
                   db.IsReviewBlocked(plan.Show,number,m.Episode))||
               !NativeAutoSlot.Preview(db,uid).Contains((plan.Show,plan.Subject,binding.ToString())))
                throw new InvalidDataException("账号、授权、目录或绑定发生变化，停止恢复。");
        }
        void Record(ReturnState next,bool bind=false){
            db.SaveReturn(uid,state,next,bind);
            state=next;
        }
        async Task<long?> Public(ReturnMember member){
            var view=await Get(Api+"view?aid="+member.Aid,ct);
            if(N(view,"aid")!=member.Aid||S(view,"bvid")!=member.Bvid||S(view,"title")!=member.Title||
               N(Field(view,"owner"),"mid")!=uid||N(view,"cid") is not long cid||cid<=0||
               Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
               N(pages[0],"cid")!=cid||new[]{"season_id","seasonId","state"}.Any(field=>
                   Field(view,field).ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)&&N(view,field)!=0)||
               Field(view,"ugc_season").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))return null;
            return cid;
        }
        Guard();
        if(state==null||state.Prepared){
            // Do not create a new shell for a stale or otherwise ineligible original.
            foreach(var member in plan.Members){
                if(await Public(member)==null)return null;
                await Task.Delay(350,ct);
            }
            // A collection may disappear from the list while its detail is still live.
            // Only the original ID's explicit dissolved state permits a new attempt.
            Guard();
            var original=await ReadSeasonInfoAsync(plan.OldId,ct);
            Guard();
            if(original.State!=-100||original.Title!=""&&original.Title!=plan.Title||
               live.Seasons.Any(s=>s.Id==plan.OldId))return null;
            db.CheckSeasonAttempt(uid,new(plan.Show,plan.Subject,plan.Title,[]));
            string summary,uploaded;
            if(state is {Prepared:true} prior){
                if(!prior.Plan.Matches(plan)||string.IsNullOrWhiteSpace(prior.Cover))
                    throw new InvalidDataException("解散前确认的成员或封面不符，停止恢复。");
                summary=BangumiSynopsis.RequiredSeason(prior.Summary);
                uploaded=prior.Cover;
            }else{
                var jpeg=await cover(plan.Subject,ct);
                summary=await SeasonSummaryAsync(plan.Subject,ct);
                if(summary==""&&original.Title==plan.Title)summary=BangumiSynopsis.ChineseSeasonText(original.Description);
                summary=BangumiSynopsis.RequiredSeason(summary);
                Guard();
                uploaded=await UploadCoverAsync(jpeg,ct);
            }
            await Identity(ct);Guard();
            Record(new(plan,0,uploaded,summary,0,false,false));
            var result=await Post("/x2/creative/web/season/add",_=>SeasonBody(plan.Title,summary,uploaded),ct);
            if(!long.TryParse(result.ToString(),out var created)||created<=0||created==plan.OldId||
                live.Seasons.Any(x=>x.Id==created)||db.Shows().Any(x=>x.Season==created.ToString()))
                throw new InvalidDataException("创建回执缺少全新合集编号，等待人工核实，不重发。");
            Record(state! with{Target=created});
        }
        long target=state!.Target;
        if(target<=0||state.Summary==null)throw new InvalidDataException("合集创建回执待核。");
        await ConfirmCreatedAsync(new(target,plan.Title,state.Summary,CoverLeaf(state.Cover)),Guard,ct,requireOpen:true);
        var group=await ReadMembers(target,ct);
        long[] expected=plan.Members.Select(m=>m.Aid).ToArray();
        if(group.Title!=plan.Title||group.OnlySection is not long section||group.Members==null||
           group.Members.Except(expected).Any()||state.Confirmed?.Except(group.Members).Any()==true||binding!=target&&group.Members.Length!=0)
            throw new InvalidDataException("新合集小节或成员与回执不一致。");
        if(binding!=target){
            Guard();
            Record(state,true);
            binding=target;
            rebound(plan.Show,plan.OldId,target);
        }
        Guard();
        if(state.Pending!=0){
            if(!group.Members.Contains(state.Pending))return "上次写入结果待核，不重复添加。";
            Record(state with{Pending=0,Confirmed=group.Members});
        }
        var known=group.Members.ToHashSet();
        foreach(var member in plan.Members){
            if(known.Contains(member.Aid))continue;
            await Identity(ct);
            if(await Public(member) is not long cid)throw new InvalidDataException("原稿公开身份、分 P 或归属变化，停止补回。");
            var detail=await Section(section,ct);
            ValidateSection(detail,section,target);
            if(known.Count==0)NativeOrder.RequireEmpty(detail);
            else NativeOrder.Plan(detail,section,known.ToArray());
            Guard();
            Record(state with{Pending=member.Aid});
            await Post("/x2/creative/web/season/section/episodes/add",_=>new{
                sectionId=section,episodes=new[]{new{aid=member.Aid,cid,title=member.Title,charging_pay=0,member_first=0,limited_free=false}}
            },ct);
            known.Add(member.Aid);
            var check=await ReadMembers(target,ct);
            if(check.OnlySection!=section||check.Title!=plan.Title||check.Members==null||!known.SetEquals(check.Members))
                return "入集回读不一致，已暂停该合集，不重复写入。";
            Record(state with{Pending=0,Confirmed=check.Members});
        }
        var final=await Section(section,ct);
        var title=ValidateSection(final,section,target);
        var order=NativeOrder.Plan(final,section,expected);
        var entries=Field(final,"episodes");
        if(entries.ValueKind==JsonValueKind.Object)entries=Field(entries,"episodes");
        var rows=entries.EnumerateArray().ToArray();
        var byAid=rows.ToDictionary(row=>N(row,"aid")??N(Field(row,"archive"),"aid")??0);
        var plannedIds=expected.Select(aid=>N(byAid[aid],"id")??0).ToArray();
        if(!plannedIds.SequenceEqual(order.Length==0?rows.Select(row=>N(row,"id")??0):order))
            throw new InvalidDataException("线上集号与核实原稿顺序不符，不提交排序。");
        if(order.Length>0){
            if(state.Sorted)return "已发送排序请求，等待回读，不重复提交。";
            await Identity(ct);Guard();
            Record(state with{Sorted=true});
            await Post("/x2/creative/web/season/section/edit",_=>new{
                section=new{id=section,type=1,seasonId=target,title},sorts=order.Select((id,i)=>new{id,sort=i+1}).ToArray(),captcha_token=""
            },ct);
        }
        var verify=await ReadMembers(target,ct);
        if(verify.Title!=plan.Title||verify.OnlySection!=section||verify.Members==null||!verify.Members.SequenceEqual(expected))
            return "成员或顺序尚未确认，等待下一次回读。";
        Guard();Record(state with{Done=true});
        return $"《{plan.Title}》已核实新合集 {target}，原稿 {plan.Count} 条按集号升序，另有 {plan.Held.Length} 条待核。";
    }
}
