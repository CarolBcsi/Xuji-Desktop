using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    sealed record RebuildItem(MissingSeasonPlan Plan,ManualSection Section,string Summary,byte[]? Cover);

    // Membership from the creator directory and the section must agree. The public
    // video endpoint can omit season metadata, but may never claim another season.
    async Task CheckRebuildVideo(long uid,long season,ReturnMember member,CancellationToken ct){
        var view=await Get(Api+"view?aid="+member.Aid,ct);
        var embedded=Field(view,"ugc_season");
        if(N(view,"aid")!=member.Aid||S(view,"bvid")!=member.Bvid||S(view,"title")!=member.Title||
           N(Field(view,"owner"),"mid")!=uid||N(view,"cid") is not long cid||cid<=0||
           Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
           N(pages[0],"cid")!=cid||Field(view,"state").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&N(view,"state")!=0||
           new[]{"season_id","seasonId"}.Any(key=>Field(view,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
              N(view,key)!=0&&N(view,key)!=season)||
           embedded.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&
              (embedded.ValueKind!=JsonValueKind.Object||N(embedded,"id")!=season))
            throw new InvalidDataException($"{member.Bvid} 未核实为本账号的单 P 公开原稿，或合集归属不符。");
    }

    internal async Task<string> RebuildSeasonsAsync(string database,CreatorDirectory snapshot,long uid,
        IReadOnlyList<long> ids,Func<string,Task<bool>> confirm,Action guard,Func<int,CancellationToken,Task<byte[]>> cover,
        IProgress<string>? progress,CancellationToken ct){
        if(Interlocked.Exchange(ref managingSeason,1)!=0)throw new InvalidDataException("正在处理合集，未重复执行。");
        var completed=new List<string>();
        long current=0;
        string step="核对批次";
        void Guard(){
            ct.ThrowIfCancellationRequested();
            guard();
            if(uid<=0||Account?.Uid!=uid||!File.Exists(database))
                throw new InvalidDataException("账号或工作区已变化。");
        }
        void Report(string stage){
            step=stage;
            progress?.Report($"合集 {current} · {stage} · 已完成 {completed.Count} 个");
        }
        async Task<byte[]> LoadCover(int subject){
            var bytes=await cover(subject,ct);
            Guard();
            if(bytes.Length>5*1024*1024||bytes is not [0xff,0xd8,0xff,..,0xff,0xd9])
                throw new InvalidDataException("未取得有效的 Bangumi JPEG 封面。");
            return bytes;
        }
        try{
            Guard();
            long[] selected=ids.ToArray();
            if(!ReferenceEquals(Directory,snapshot)||selected.Length==0||selected.Length>snapshot.Seasons.Length||
               selected.Distinct().Count()!=selected.Length||selected.Any(x=>x<=0))
                throw new InvalidDataException("请选择当前账号目录里的不同合集。");
            using var db=new Store(database);
            var items=new List<RebuildItem>();
            var preview=new StringBuilder($"账号 {Account!.Name} · UID {uid} · 共 {selected.Length} 个合集\n");
            preview.AppendLine("按以下顺序逐个解散、用 Bangumi 封面和中文简介新建，再将原稿按集号升序加入。原合集编号不可恢复，不删除或重投视频。未确认完成时立即停止，后续合集不处理。");
            await Identity(ct);
            long retained=0;
            foreach(long id in selected){
                current=id;
                Report("预演原成员与集号");
                Guard();
                if(!ReferenceEquals(Directory,snapshot)||File.Exists(Path.GetFullPath(database)+$".order-{uid}-{id}.pending"))
                    throw new InvalidDataException("本次目录或待核排序记录有变化。");
                var plan=MissingSeasons.PreviewRebuild(db,uid,snapshot,id);
                Report("核对普通单小节");
                var original=await ReadManualSeason(id,uid,plan.Title,ct);
                if(original.Sections is not [var section]||!original.Members.SequenceEqual(snapshot.Seasons.Single(x=>x.Id==id).Members))
                    throw new InvalidDataException("仅支持成员一致的普通单小节合集。");
                foreach(var member in plan.Members){
                    Report($"核对公开原稿 {member.Bvid}");
                    Guard();
                    await CheckRebuildVideo(uid,id,member,ct);
                }
                Report("核对中文简介");
                var summary=BangumiSynopsis.RequiredSeason(await SeasonSummaryAsync(plan.Subject,ct));
                Report("核对 Bangumi 封面");
                var jpeg=await LoadCover(plan.Subject);
                retained+=jpeg.Length;
                items.Add(new(plan,section,summary,retained<=10*1024*1024?jpeg:null));
                preview.AppendLine($"\n{items.Count}. 《{plan.Title}》 · 旧合集 {id} · Bangumi {plan.Subject} · {plan.Count} 条原稿")
                    .AppendLine(summary);
                foreach(var member in plan.Members)
                    preview.AppendLine($"第 {member.Episode} 话 · {member.Bvid} · av{member.Aid} · {member.Title}");
            }
            Guard();
            if(!ReferenceEquals(Directory,snapshot))throw new InvalidDataException("账号目录已变化，请重新预演。");
            if(!await confirm(preview.ToString()))return "已取消，未解散合集。";
            var live=snapshot;
            foreach(var item in items){
                var plan=item.Plan;
                current=plan.OldId;
                Report("复核确认范围");
                Guard();
                void CheckPlan(){
                    Guard();
                    if(!ReferenceEquals(Directory,live)||!plan.Matches(MissingSeasons.PreviewRebuild(db,uid,live,current)))
                        throw new InvalidDataException("复核时原稿、集号或绑定已变化。");
                }
                CheckPlan();
                foreach(var member in plan.Members){
                    Guard();
                    await CheckRebuildVideo(uid,current,member,ct);
                }
                Report("确认封面可用");
                var bytes=item.Cover??await LoadCover(plan.Subject);
                var uploaded=await UploadCoverAsync(bytes,ct);
                Guard();
                var prepared=new ReturnState(plan,0,uploaded,item.Summary,0,false,false){Prepared=true};
                Report("核对成员并解散原合集");
                await ManageSeasonCore(database,live,uid,current,ManualSeasonAction.Dissolve,0,
                    _=>{CheckPlan();return Task.FromResult<long?>(0);},ct,Guard,item.Section,store=>store.SaveReturn(uid,null,prepared));

                Report("同步解散结果与原稿");
                Guard();
                live=await Sync(progress,ct);
                Guard();
                if(live.Seasons.Any(s=>s.Id==current)||db.ReadReturn(uid,plan.Show) is not {Prepared:true} saved||
                    !saved.Plan.Matches(plan)||!db.ManualSeasonEdits(uid).Any(x=>x.Collection==current&&x.Verified&&x.Aid==0))
                    throw new InvalidDataException("旧合集或恢复凭据仍待核，请同步后核对暂停记录。");
                await ManageSeasonCore(database,live,uid,current,ManualSeasonAction.Release,0,_=>Task.FromResult<long?>(0),ct,Guard);

                Report("重建并回填核序");
                long target=0;
                var result=await RestoreMissingCore(database,uid,
                    new HashSet<(string,int,string)>{(plan.Show,plan.Subject,current.ToString())},Guard,
                    (_,_,id)=>target=id,cover,ct,plan,live);
                Guard();
                if(target<=0||db.ReadReturn(uid,plan.Show)!=null||result==null||
                    db.Shows().Single(x=>x.Id==plan.Show).Season!=target.ToString())
                    throw new InvalidDataException(result??"原稿归属尚未更新，保留恢复记录，请稍后在「恢复消失合集」核对。");
                completed.Add($"《{plan.Title}》{current} → {target} · 原稿 {plan.Count} 条按集号核实");
                if(completed.Count==items.Count)break;
                Report("复查新合集后再处理下一项");
                var next=items[completed.Count].Plan.OldId;
                live=await SyncForStart(live,uid,next,new HashSet<long>{target},progress,ct);
                Guard();
                var group=live.Seasons.SingleOrDefault(s=>s.Id==target);
                if(group is not {Complete:true,State:0}||group.Title!=plan.Title||
                   !group.Members.SequenceEqual(plan.Members.Select(m=>m.Aid))||live.Seasons.Any(s=>s.Id==current))
                    throw new InvalidDataException("新合集目录或顺序未确认，停止后续操作。");
            }
            return $"已重建 {completed.Count} 个合集，未删除原稿。\n"+string.Join("\n",completed);
        }catch(Exception e)when(e is not (OperationCanceledException or OutOfMemoryException)&&!RequiresPause(e)&&!NeedsLogin(e)){
            string detail=e is InvalidDataException or InvalidOperationException?e.Message:"本次核验或请求未完成，请完整同步后查看恢复记录。";
            throw new InvalidDataException($"合集 {current} · {step} · 已完成 {completed.Count} 个，后续未处理。{detail}",e);
        }finally{Interlocked.Exchange(ref managingSeason,0);}
    }
}
