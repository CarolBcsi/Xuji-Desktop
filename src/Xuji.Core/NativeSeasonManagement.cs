using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    sealed record ManualSeasonState(long[] Members,ManualSection[] Sections){
        internal long? SectionOf(long aid){
            int position=Array.IndexOf(Members,aid);
            if(position<0)return null;
            foreach(var section in Sections){
                if(position<section.Count)return section.Id;
                position-=section.Count;
            }
            return null;
        }
    }
    int managingSeason;

    async Task<ManualSeasonState> ReadManualSeason(long id,long uid,string title,CancellationToken ct){
        var data=await ReadSeasonDocumentAsync(id,ct);
        var season=Field(data,"season");
        if(N(season,"mid")!=uid||N(season,"state")!=0||S(season,"title")!=title)
            throw new InvalidDataException("当前合集的账号、状态或名称发生变化，停止操作。");
        static void Ordinary(JsonElement item){
            foreach(string key in new[]{"is_pay","isPay","charging_pay","chargingPay","season_price",
                "seasonPrice","has_charging_pay","has_pugv_pay","forbid","isAct","state"})
                if(Field(item,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)&&N(item,key)!=0)
                    throw new InvalidDataException($"合集或小节存在付费、活动或受限状态（{key}），停止操作。");
            var check=Field(item,"checkin");
            if(Field(item,"course").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)||
                check.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&N(check,"status") is not (0 or 4 or 5))
                throw new InvalidDataException("合集有关联课程或打卡任务，停止操作。");
        }
        Ordinary(data);Ordinary(season);
        var members=await NativeMembers.ReadAsync(id,uid,data,Section,ct);
        var list=Field(data,"sections");
        var groups=list.ValueKind==JsonValueKind.Array?list:Field(list,"sections");
        if(members.Members is not {} aids||members.Count!=aids.Length||groups.ValueKind!=JsonValueKind.Array||
           N(list,"total") is long total&&total!=groups.GetArrayLength())
            throw new InvalidDataException("合集成员或小节不完整，停止操作。");
        var sections=new List<ManualSection>();
        foreach(var entry in groups.EnumerateArray()){
            var part=Field(entry,"section").ValueKind==JsonValueKind.Object?Field(entry,"section"):entry;
            Ordinary(part);
            if(N(part,"id") is not long sectionId||sectionId<=0||N(part,"type")!=1||
               (N(part,"seasonId")??N(part,"season_id"))!=id||string.IsNullOrWhiteSpace(S(part,"title"))||
               (Count(part)??(groups.GetArrayLength()==1?aids.Length:null)) is not int count)
                throw new InvalidDataException("小节类型、标题、归属或成员数待核，停止操作。");
            sections.Add(new(sectionId,S(part,"title"),count));
        }
        if(sections.Sum(s=>s.Count)!=aids.Length)throw new InvalidDataException("小节与合集成员计数不一致。");
        return new(aids,sections.ToArray());
    }

    async Task<long> CheckManualVideo(DirectoryVideo video,long uid,CancellationToken ct){
        var view=await Get(Api+"view?aid="+video.Aid,ct);
        if(N(view,"aid")!=video.Aid||S(view,"bvid")!=video.Bvid||S(view,"title")!=video.Title||
           N(Field(view,"owner"),"mid")!=uid||N(view,"cid") is not long cid||cid<=0||
           Field(view,"pages") is not {ValueKind:JsonValueKind.Array} pages||pages.GetArrayLength()!=1||
           N(pages[0],"cid")!=cid||new[]{"season_id","seasonId","state"}.Any(key=>
               Field(view,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)&&N(view,key)!=0)||
           Field(view,"ugc_season").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            throw new InvalidDataException("只能加入本人已公开、单分 P、尚未加入其他合集且身份未变化的稿件。");
        return cid;
    }

    // null cancels. Adding requires the chosen section ID. Other actions require explicit 0.
    internal Task<string> ManageSeasonAsync(string database,CreatorDirectory snapshot,long uid,long id,
        ManualSeasonAction action,long aid,Func<ManualSeasonPrompt,long?> confirm,CancellationToken ct)=>
        ManageSeasonInteractiveAsync(database,snapshot,uid,id,action,aid,p=>Task.FromResult(confirm(p)),ct);
    internal async Task<string> ManageSeasonInteractiveAsync(string database,CreatorDirectory snapshot,long uid,long id,
        ManualSeasonAction action,long aid,Func<ManualSeasonPrompt,Task<long?>> confirm,CancellationToken ct){
        if(Interlocked.Exchange(ref managingSeason,1)!=0)throw new InvalidDataException("正在处理合集，未重复执行。");
        try{return await ManageSeasonCore(database,snapshot,uid,id,action,aid,confirm,ct);}
        finally{Interlocked.Exchange(ref managingSeason,0);}
    }
    async Task<string> ManageSeasonCore(string database,CreatorDirectory snapshot,long uid,long id,
        ManualSeasonAction action,long aid,Func<ManualSeasonPrompt,Task<long?>> confirm,CancellationToken ct,
        Action? check=null,ManualSection? expectedSection=null,Action<Store>? prepare=null){
        bool reserved=false;
        void Guard(){
            ct.ThrowIfCancellationRequested();
            check?.Invoke();
            if(uid<=0||id<=0||Account?.Uid!=uid||!ReferenceEquals(Directory,snapshot)||
               snapshot.Captured>DateTimeOffset.UtcNow||DateTimeOffset.UtcNow-snapshot.Captured>TimeSpan.FromMinutes(40)||
               snapshot.Pages!=Math.Max(1,(snapshot.Videos.Length+49)/50)||!File.Exists(database))
                throw new InvalidDataException("账号或完整目录已变化，请重新同步。");
        }
        try{
            Guard();
            using var db=new Store(database);
            var hold=db.ManualSeasonEdits(uid).SingleOrDefault(x=>x.Collection==id);
            var target=snapshot.Seasons.SingleOrDefault(s=>s.Id==id);
            string identity=$"账号 {Account!.Name} · UID {uid}\n合集 {id} · ";
            await Identity(ct);Guard();
            if(action==ManualSeasonAction.Release){
                if(hold==null||hold.Aid!=aid)throw new InvalidDataException("待核记录已变化，请重新同步。");
                bool added=false;
                string result;
                if(target==null&&aid==0){
                    var old=await ReadSeasonDocumentAsync(id,ct);
                    var info=Field(old,"season");
                    if(N(info,"state")!=-100||S(info,"title") is {Length:>0} name&&name!=hold.Title)
                        throw new InvalidDataException("原合集仍存在或解散结果不明，暂不解除暂停。");
                    result="平台已确认解散。重新启用后，符合原授权的合集可在后续自动流程中重建。";
                }else{
                    if(target is not {Complete:true,State:0}||target.Title!=hold.Title)
                        throw new InvalidDataException("原合集身份或状态不明，暂不解除暂停。");
                    var live=await ReadManualSeason(id,uid,hold.Title,ct);
                    if(!live.Members.SequenceEqual(target.Members)||
                       aid>0&&!snapshot.Videos.Any(v=>v.Aid==aid&&v.Bvid==hold.Bvid))
                        throw new InvalidDataException("成员或稿件身份不明，请重新同步。");
                    var actual=live.SectionOf(aid);
                    added=aid>0&&actual==hold.Section;
                    result=aid==0?"原合集仍在。确认后解除本机暂停。":
                        $"{hold.Bvid} · 原定小节 {hold.Section} · "+(actual==null?"尚未加入该合集。":$"目前位于小节 {actual}。");
                }
                Guard();
                if(await confirm(new(action,identity+hold.Title+"\n"+result+"\n仅解除本机暂停，不发送任何平台修改请求。",[]))!=0)
                    return "已取消，保留原暂停记录。";
                Guard();await Identity(ct);Guard();
                if(target!=null&&aid==0)db.CancelPreparedReturn(uid,id);
                db.CompleteManualEdit(hold,true,added);
                return result+" 已解除本机暂停。";
            }
            if(hold!=null||File.Exists(Path.GetFullPath(database)+$".order-{uid}-{id}.pending"))
                throw new InvalidDataException("该合集有待核操作，请先核对，禁止重复提交。");
            if(target is not {Complete:true,State:0}||target.Count!=target.Members.Length||
               action is not (ManualSeasonAction.Add or ManualSeasonAction.Dissolve)||
               (action==ManualSeasonAction.Add?aid<=0:aid!=0))
                throw new InvalidDataException("请先选定状态正常、成员完整的合集及所需操作。");
            var videos=snapshot.Videos.ToDictionary(v=>v.Aid);
            var video=videos.GetValueOrDefault(aid);
            if(aid>0&&(video is not {State:0}||snapshot.Seasons.Any(s=>!s.Complete||s.Members.Contains(aid))))
                throw new InvalidDataException("稿件未公开、已有合集或当前目录归属不完整。");
            var before=await ReadManualSeason(id,uid,target.Title,ct);
            if(expectedSection!=null&&(before.Sections is not [var single]||single!=expectedSection))
                throw new InvalidDataException("小节与预览不一致，未解散。");
            if(!before.Members.SequenceEqual(target.Members)||before.Members.Any(a=>!videos.ContainsKey(a)))
                throw new InvalidDataException("合集成员已变化，请刷新。");
            string preview=identity+target.Title+$"\n当前 {before.Members.Length} 条稿件。\n";
            if(video!=null){
                if(before.Sections.Length==0)throw new InvalidDataException("没有可用的小节。");
                preview+=$"加入本人已有稿件\n{video.Title}\n{video.Bvid} · av{aid}\n只加入所选小节，保留原稿及现有成员顺序。";
            }else{
                preview+="解散整个合集，以下稿件继续保留在账号中。此操作不可撤销。\n"+
                    "本机将暂停自动重建。若要重新启用，请到管理合集核对暂停记录。\n\n"+
                    string.Join("\n",before.Members.Select(a=>$"{videos[a].Bvid} · av{a} · {videos[a].Title}"));
            }
            Guard();
            var choice=await confirm(new(action,preview,video==null?[]:before.Sections.ToArray()));
            if(choice==null)return "已取消，未修改合集。";
            if(video==null?choice!=0:!before.Sections.Any(s=>s.Id==choice))
                throw new InvalidDataException("未确认正确的操作或小节。");
            Guard();await Identity(ct);
            await RecheckArchives(snapshot,n=>Page("videos",n,0,ct),Guard);
            var cid=video==null?0:await CheckManualVideo(video,uid,ct);
            var fresh=await ReadManualSeason(id,uid,target.Title,ct);
            if(!fresh.Members.SequenceEqual(before.Members)||!fresh.Sections.SequenceEqual(before.Sections))
                throw new InvalidDataException("确认后的小节或成员已变化，未提交。");
            Guard();await Identity(ct);Guard();
            var edit=new ManualSeasonEdit(uid,id,target.Title,aid,video?.Bvid??"",choice.Value,false,DateTimeOffset.UtcNow.ToString("O"));
            db.ReserveManualEdit(edit);
            reserved=true;
            Guard();
            if(video==null){
                prepare?.Invoke(db);
                Guard();
                await Post("/x2/creative/web/season/del",_=>new{id},ct);
                var info=Field(await ReadSeasonDocumentAsync(id,ct),"season");
                if(N(info,"state")!=-100||S(info,"title") is {Length:>0} name&&name!=target.Title)
                    throw new InvalidDataException("解散已提交，回读仍待核。保留暂停记录，不重发。");
                await RecheckArchives(snapshot,n=>Page("videos",n,0,ct),Guard);
            }else{
                await Post("/x2/creative/web/season/section/episodes/add",_=>new{
                    sectionId=choice.Value,episodes=new[]{new{aid,cid,title=video.Title,charging_pay=0,member_first=0,limited_free=false}}
                },ct);
                var after=await ReadManualSeason(id,uid,target.Title,ct);
                var expected=before.Sections.Select(s=>s.Id==choice?s with{Count=s.Count+1}:s);
                if(!after.Sections.SequenceEqual(expected)||after.SectionOf(aid)!=choice||
                   !after.Members.Where(a=>a!=aid).SequenceEqual(before.Members))
                    throw new InvalidDataException("入集已提交，小节或成员回读仍待核，未重发。");
            }
            Guard();
            db.CompleteManualEdit(edit,false,video!=null);
            return video==null?$"已解散《{target.Title}》，账号原稿全部保留，已暂停本机自动重建。":
                $"已回读确认 {video.Bvid} 加入《{target.Title}》的小节 {choice.Value}。";
        }finally{
            if(reserved&&ReferenceEquals(Directory,snapshot))Directory=null;
        }
    }
}
