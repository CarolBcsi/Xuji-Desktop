using System.Text.Json;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // An unanswered edit must be reconciled by reading the season, never by retrying the POST.
    readonly SemaphoreSlim descriptionGate=new(1,1);
    readonly Dictionary<long,(DescriptionSnapshot Original,string Text)> pendingDescriptionEdits=[];
    internal Action<string>? SeasonDescriptionProgress {get;set;}
    sealed class DescriptionState(string name,long state):Exception($"{name}状态 state={state}");
    sealed record DescriptionSection(long Id,long Order,string Title,long? Type,int Count);
    sealed record DescriptionSnapshot(NativeSeasonInfo Info,string Cover,long End,long? Tid,
        DescriptionSection[] Sections,long[] Aids);

    async Task<DescriptionSnapshot> ReadDescription(long id,NativeIdentity owner,string title,CancellationToken ct){
        var data=await ReadSeasonDocumentAsync(id,ct);
        var season=Field(data,"season");
        static void CheckEditable(JsonElement item,string name){
            foreach(string key in new[]{"forbid","is_pay","isPay","season_price","seasonPrice",
                "charging_pay","chargingPay","has_charging_pay","has_pugv_pay"})
                if(Field(item,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False)&&N(item,key)!=0)
                    throw new InvalidDataException($"{name}的限制或付费字段 {key} 非零或无法核实，操作已停止。");
            if(Field(item,"state").ValueKind==JsonValueKind.Undefined)return;
            if(N(item,"state") is not long state||state==-100)
                throw new InvalidDataException($"{name}状态 state 未知或已解散。");
            if(state!=0)throw new DescriptionState(name,state);
        }
        if(Account!=owner||N(season,"mid")!=owner.Uid)throw new InvalidDataException("合集归属账号不符。");
        if(S(season,"title")!=title)throw new InvalidDataException("合集标题已变化。");
        if(N(season,"state")==null)throw new InvalidDataException("合集缺少有效状态 state。");
        CheckEditable(season,"合集");
        var cover=S(season,"cover");
        if(Field(season,"desc").ValueKind!=JsonValueKind.String)throw new InvalidDataException("未返回合集简介 desc。");
        if(string.IsNullOrWhiteSpace(cover))throw new InvalidDataException("未返回原封面 cover。");
        if(N(season,"isEnd") is not long end||end is not (0 or 1))throw new InvalidDataException("完结标记 isEnd 未核实。");
        if(N(season,"season_price")!=0)throw new InvalidDataException("合集价格 season_price 未核实。");

        var container=Field(data,"sections");
        var groups=container.ValueKind==JsonValueKind.Array?container:Field(container,"sections");
        if(groups.ValueKind!=JsonValueKind.Array||groups.GetArrayLength() is 0 or >2000||
           N(container,"total") is long total&&total!=groups.GetArrayLength())
            throw new InvalidDataException("合集小节列表不完整。");
        var sections=new List<DescriptionSection>();
        foreach(var entry in groups.EnumerateArray()){
            var group=Field(entry,"section").ValueKind==JsonValueKind.Object?Field(entry,"section"):entry;
            CheckEditable(group,"小节 "+N(group,"id"));
            if(N(group,"id") is not long sid||sid<=0||N(group,"order") is not long order||order<=0||
               Count(group) is not int count||count<0)
                throw new InvalidDataException("原小节编号、顺序或数量不明。");
            sections.Add(new(sid,order,S(group,"title"),N(group,"type"),count));
        }
        var members=await NativeMembers.ReadAsync(id,owner.Uid,data,Section,ct);
        ct.ThrowIfCancellationRequested();
        if(Account!=owner||members.Members is not {} aids||members.Count!=aids.Length||
           sections.Select(s=>s.Order).Distinct().Count()!=sections.Count)
            throw new InvalidDataException("小节顺序或成员未核实，停止修改简介。");
        var info=new NativeSeasonInfo(id,title,0,S(season,"desc"),cover.StartsWith("//",StringComparison.Ordinal)?"https:"+cover:cover,
            N(season,"ctime"),N(season,"mtime"),Count(season),members.OnlySection,aids.Length);
        return new(info,cover,end,N(season,"tid"),sections.ToArray(),aids);
    }

    internal async Task<NativeSeasonInfo> UpdateSeasonDescriptionAsync(long id,string expectedTitle,
        string expectedDescription,string replacement,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var text=BangumiSynopsis.ChineseSeasonText(replacement);
        if(Account is not {} user||id<=0||string.IsNullOrWhiteSpace(expectedTitle)||text.Length==0)
            throw new InvalidDataException("请核实当前账号、合集编号、标题和中文简介。");
        async Task<DescriptionSnapshot> Read(){
            // A successful metadata edit can put a collection back under review briefly.
            // Only a valid response with a transitional state permits another read.
            int[] delays=[1,4,7,12,16];
            for(int attempt=0;;attempt++){
                ct.ThrowIfCancellationRequested();
                try{return await ReadDescription(id,user,expectedTitle,ct);}
                catch(DescriptionState state){
                    if(!pendingDescriptionEdits.ContainsKey(id))
                        throw new InvalidDataException($"{state.Message}，未提交简介修改。");
                    if(attempt==delays.Length)
                        throw new InvalidDataException($"合集 {id} 简介修改待核，已只读回查，{state.Message}，请稍后核对，未重复提交。");
                    SeasonDescriptionProgress?.Invoke($"合集 {id} 简介修改待核，{state.Message}，正在只读回查，{delays[attempt]} 秒后再查。");
                    await Task.Delay(TimeSpan.FromSeconds(delays[attempt]),ct);
                }
            }
        }
        void Confirm(DescriptionSnapshot after){
            var (original,target)=pendingDescriptionEdits[id];
            var changed=new List<string>();
            if(after.Info.Description!=target)changed.Add("简介");
            if(after.Cover!=original.Cover)changed.Add("封面");
            if(after.End!=original.End)changed.Add("完结标记");
            if(after.Tid!=original.Tid)changed.Add("分区");
            if(!original.Sections.SequenceEqual(after.Sections))changed.Add("小节资料或顺序");
            if(!original.Aids.SequenceEqual(after.Aids))changed.Add("成员或顺序");
            if(changed.Count>0)
                throw new InvalidDataException($"修改后{string.Join("、",changed)}与预期不符，请核实，未重发。");
            pendingDescriptionEdits.Remove(id);
        }
        await descriptionGate.WaitAsync(ct);
        try{
            await Identity(ct);
            var before=await Read();
            if(pendingDescriptionEdits.ContainsKey(id))Confirm(before);
            if(before.Info.Description==text)return before.Info;
            if(before.Info.Description!=expectedDescription)
                throw new InvalidDataException("合集简介已变化，停止覆盖，请重新核对。");
            pendingDescriptionEdits.Add(id,(before,text));
            // The edit endpoint replaces season metadata and section order together.
            await Post("/x2/creative/web/season/edit",_=>new{
                season=new{id,title=expectedTitle,desc=text,cover=before.Cover,isEnd=before.End,season_price=0,captcha_token=""},
                sorts=before.Sections.Select(s=>new{id=s.Id,sort=s.Order}).ToArray()
            },ct);
            var after=await Read();
            Confirm(after);
            return after.Info;
        }finally{descriptionGate.Release();}
    }
}
