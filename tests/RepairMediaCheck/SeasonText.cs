using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

internal static partial class RepairCheck {
    static async Task<int> SeasonLanguages(string source,CancellationToken ct,bool correct=false){
        using var doc=JsonDocument.Parse(File.ReadAllBytes(source));
        var uid=doc.RootElement.GetProperty("Uid").GetInt64();
        using var db=new Store(RuntimePaths.Database);
        var state=db.Control();
        Require(state.Intent=="stopped"&&uid>0&&db.NativePosts(uid).Any(p=>p.Bvid=="BV1TmUpzJEGq")&&
            CreatorProfile.Exists&&!CreatorProfile.Paused,"本机账号或运行状态未核对");
        using var profile=new CreatorProfile();
        using var client=new NativeCreator();
        void Keys(string path,JsonElement node){
            if(node.ValueKind!=JsonValueKind.Object)return;
            foreach(var group in node.EnumerateObject().Chunk(8))
                Log(path+" "+string.Join(" ",group.Select(p=>p.Name+"="+p.Value.ValueKind)));
        }
        try{
            await client.RestoreRemembered(profile,ct);
            foreach(var (id,subject) in new[]{(9855959L,636023),(9855976L,617273)}){
                var prior=db.RepairBindings(uid).Single(p=>p.Done&&p.Target==id&&p.Plan.Subject==subject);
                Require(client.Account?.Uid==uid&&db.Control()==state&&db.BangumiFor(prior.Plan.Show)==subject&&
                    db.Shows().Any(s=>s.Id==prior.Plan.Show&&s.Season==id.ToString()),"账号或当前合集与创建回执不符");
                var raw=await client.ReadSeasonDocumentAsync(id,ct);
                var s=raw.GetProperty("season");
                var info=await client.ReadSeasonInfoAsync(id,ct);
                var zh=BangumiSynopsis.ChineseSeasonText(info.Description);
                Log($"合集 {id} · {info.Title} · 状态 {info.State} · 计数 {info.Count}/{info.MemberCount} · 原简介 {info.Description.Length} 字 · 与创建时相同 {info.Description==prior.Summary} · 中文 {zh.Length>0}");
                if(correct){
                    var replacement=BangumiSynopsis.ReviewedSeason(subject);
                    Require(info.State==0&&info.Title==prior.Plan.Title&&prior.Summary?.Length>0&&replacement.Length>0&&
                        (info.Description==prior.Summary||info.Description==replacement)&&client.Account?.Uid==uid&&db.Control()==state&&
                        !CreatorProfile.Paused,"原始简介或合集有变化，未写入");
                    var updated=await client.UpdateSeasonDescriptionAsync(id,prior.Plan.Title,prior.Summary!,replacement,ct);
                    Require(updated.Description==replacement&&info.MemberCount==updated.MemberCount&&info.Cover==updated.Cover&&
                        info.Title==updated.Title&&updated.Id==id,"修改后详情与原合集不符");
                    Log($"PASS 已核实 {id} · 简中简介 {updated.Description.Length} 字 · 原标题和封面，成员顺序不变（{updated.MemberCount} 个）");
                    continue;
                }
                Keys("data",raw);Keys("season",s);
                Log("封面为绝对路径 "+Uri.TryCreate(s.GetProperty("cover").GetString(),UriKind.Absolute,out _));
                foreach(var name in new[]{"isEnd","is_end","season_price","seasonPrice","tid","type_id","pay_type","is_pay","is_act","state","forbid","has_charging_pay","has_pugv_pay","ep_num","isAct","signState","partState"})
                    if(s.TryGetProperty(name,out var field)&&field.ValueKind==JsonValueKind.Number)Log(name+" "+field.GetRawText());
                var sections=raw.GetProperty("sections");
                Keys("sections",sections);
                if(sections.ValueKind==JsonValueKind.Object&&sections.TryGetProperty("sections",out var list)&&list.ValueKind==JsonValueKind.Array){
                    foreach(var section in list.EnumerateArray()){
                        Keys("section",section);
                        foreach(var prop in section.EnumerateObject()){
                            if(prop.Value.ValueKind==JsonValueKind.Object)Keys(prop.Name,prop.Value);
                            if(prop.Name is "order" or "sort" or "state" or "forbid" or "has_charging_pay" or "has_pugv_pay" or "partState" or "epCount"&&prop.Value.ValueKind==JsonValueKind.Number)Log("小节 "+prop.Name+" "+prop.Value.GetRawText());
                        }
                    }
                }
            }
            return 0;
        }catch(Exception ex){
            if(NativeCreator.RequiresPause(ex))profile.Pause();
            throw;
        }
    }
}
