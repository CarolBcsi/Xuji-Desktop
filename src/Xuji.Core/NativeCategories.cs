using System.Text.Json;

namespace Xuji.Core;

public sealed record NativeCategory(int Tid,string Group,string Name,int? ModernId=null){
    public bool Animation=>Group is "动画" or "动漫" or "动画区"||Name is "动画" or "动漫" or "动画区" or "综合动画" or "动画综合";
    public string Label=>string.IsNullOrWhiteSpace(Group)||Group==Name?Name:Group+" · "+Name;
}

public sealed partial class NativeCreator {
    public NativeCategory[] Categories {get;private set;}=[];
    public string CategoryStatus {get;private set;}="";
    static string CategoryLabel(JsonElement item){
        var name=S(item,"name").Trim();
        return name.Length is >0 and <=60&&!name.Any(char.IsControl)&&!name.All(char.IsDigit)?name:"";
    }
    internal static NativeCategory[] ParseCategories(JsonElement legacy,JsonElement modern,IEnumerable<NativeDetail> known){
        var rows=new List<NativeCategory>();
        void Add(JsonElement row,string parent){
            var name=CategoryLabel(row);
            if(name==""||N(row,"id") is not (>0 and <=99999)||
                N(row,"disabled")==1||Field(row,"disabled").ValueKind==JsonValueKind.True)return;
            rows.Add(new(row.GetProperty("id").GetInt32(),parent,name));
        }
        var groups=Field(legacy,"typelist");
        if(groups.ValueKind==JsonValueKind.Array)foreach(var top in groups.EnumerateArray()){
            string group=CategoryLabel(top);
            if(group==""||N(top,"disabled")==1||Field(top,"disabled").ValueKind==JsonValueKind.True)continue;
            var children=Field(top,"children");
            if(children.ValueKind==JsonValueKind.Array){
                foreach(var leaf in children.EnumerateArray())Add(leaf,group);
            }else if(children.ValueKind==JsonValueKind.Undefined)Add(top,"");
        }
        if(groups.ValueKind!=JsonValueKind.Array)rows.AddRange(known.Where(v=>v.Tid is >0 and <=99999&&v.State==0&&!string.IsNullOrWhiteSpace(v.Category)&&v.Category.Length<=60&&
            !v.Category.Any(char.IsControl)&&!v.Category.All(char.IsDigit)).Select(v=>new NativeCategory(v.Tid!.Value,"",v.Category.Trim())));
        var types=Field(modern,"type_list");
        var labels=types.ValueKind!=JsonValueKind.Array?[]:types.EnumerateArray().Where(x=>N(x,"id") is >0 and <=99999&&CategoryLabel(x)!=""&&
            N(x,"disabled")!=1&&Field(x,"disabled").ValueKind!=JsonValueKind.True)
            .Select(x=>(Id:x.GetProperty("id").GetInt32(),Name:CategoryLabel(x))).Distinct().ToArray();
        return rows.Distinct().GroupBy(x=>x.Tid).Where(g=>g.Count()==1).Select(g=>g.Single())
            .GroupBy(x=>x.Label).Where(g=>g.Count()==1).Select(g=>g.Single()).Select(x=>{
                var ids=labels.Where(t=>t.Name==x.Group||t.Name==x.Name||x.Animation&&t.Name is "动画" or "动漫").Select(t=>t.Id).Distinct().ToArray();
                return ids.Length==1?x with{ModernId=ids[0]}:x;
            }).OrderByDescending(x=>x.Animation).ThenByDescending(x=>x.Name is "动画" or "动漫" or "综合" or "综合动画")
            .ThenBy(x=>x.Label,StringComparer.Ordinal).ToArray();
    }
    public Task LoadCategories(CancellationToken ct)=>LoadCategories(ct,false);
    internal async Task LoadCategories(CancellationToken ct,bool requireLive){
        if(Account is not {} owner||Directory==null)throw new InvalidOperationException("请先完成稿件同步。");
        rightsForm=null;
        JsonElement legacy=default,modern=default;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try{
            legacy=await Get(Member+"/x/vupre/web/archive/pre",timeout.Token);
            modern=await Get(Member+"/x/vupre/web/archive/human/type2/list?t="+DateTimeOffset.UtcNow.ToUnixTimeSeconds(),timeout.Token);
        }catch(Exception ex)when(!ct.IsCancellationRequested&&!NeedsLogin(ex)&&!RequiresPause(ex)&&ex is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException){
            // A transient fallback cannot confirm that the category attached to the
            // running grant is still available. Invalidate the partial read as a unit.
            if(requireLive&&(timeout.IsCancellationRequested&&ex is OperationCanceledException||
               CreatorReadRecovery.Temporary(ex)||LocalProxyRefused(ex))){
                Directory=null;MemberChecks=null;Categories=[];
                if(timeout.IsCancellationRequested&&ex is OperationCanceledException)
                    throw new TimeoutException("读取投稿分区超时。");
                throw;
            }
            // Keep verified names from the current account, never guess an integer.
        }
        ct.ThrowIfCancellationRequested();
        if(ReferenceEquals(owner,Account)&&legacy.ValueKind==JsonValueKind.Object)
            rightsForm=new(owner,DateTimeOffset.UtcNow,[..RightsShape(legacy,"form"),
                ..RightsShape(Field(legacy,"archive"),"form.archive"),..RightsShape(Field(legacy,"settings"),"form.settings"),
                ..RightsShape(Field(legacy,"white"),"form.white")]);
        Categories=ParseCategories(legacy,modern,Details);
        CategoryStatus=Categories.Length==0?"未获得可用分区，请重新同步。":
            Field(legacy,"typelist").ValueKind==JsonValueKind.Array?"可切换分区，优先动画。":"按本账号已公开稿件提供分区。";
    }
    public static NativeCategory? Preferred(IEnumerable<NativeCategory> available,IEnumerable<NativeDetail> previous){
        var animation=available.Where(x=>x.Animation).ToArray();
        var choices=previous.Where(x=>x.State==0&&x.Tid!=null).GroupBy(x=>x.Tid!.Value).ToDictionary(g=>g.Key,g=>g.Count());
        var best=animation.Where(x=>choices.ContainsKey(x.Tid)).OrderByDescending(x=>choices[x.Tid]).Take(2).ToArray();
        if(best.Length==1||best.Length==2&&choices[best[0].Tid]>choices[best[1].Tid])return best[0];
        var generic=animation.FirstOrDefault(x=>x.Name is "动画" or "动漫" or "综合" or "综合动画" or "动画综合");
        if(generic!=null)return generic;
        return animation.Length==1?animation[0]:null;
    }
}
