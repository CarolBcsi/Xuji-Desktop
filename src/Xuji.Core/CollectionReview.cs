using System.Text.RegularExpressions;
namespace Xuji.Core;
// One scoped archive snapshot for a single account, show and season.
// The source adapter must supply explicit episode identities, never title guesses.
public sealed record ArchiveItem(long Aid,string Bvid,int Episode,string State);
public sealed record CollectionSnapshot(string Account,string Show,int Season,string Collection,
    DateTimeOffset Captured,int PageCount,int[] Pages,int ArchiveCount,bool MembersComplete,
    int MemberCount,ArchiveItem[] Archives,long[] Members);
public sealed record MembershipPreview(int Episode,long? Aid,string Status,int? Current,int? Proposed);
public sealed record CollectionPlan(bool Verified,string Reason,long[] Order,MembershipPreview[] Rows);
public static class CollectionReview {
    public static CollectionPlan Analyze(CollectionSnapshot source,DateTimeOffset now){
        CollectionPlan Block(string reason)=>new(false,reason,[],[]);
        if(string.IsNullOrWhiteSpace(source.Account)||string.IsNullOrWhiteSpace(source.Show)||
           source.Season<1||!Regex.IsMatch(source.Collection??"",@"\A[1-9][0-9]*\z"))return Block("账号、番、季或合集身份缺失");
        if(source.Captured>now||now-source.Captured>TimeSpan.FromMinutes(40))return Block("快照过期或时间异常");
        if(source.PageCount<1||source.Pages==null||source.Pages.Length!=source.PageCount||
            !source.Pages.Order().SequenceEqual(Enumerable.Range(1,source.PageCount))||
            source.Archives==null||source.Archives.Length!=source.ArchiveCount)return Block("档案缺页或总数不符");
        if(!source.MembersComplete||source.Members==null||source.Members.Length!=source.MemberCount)return Block("未取得完整合集成员");
        var archives=source.Archives;
        if(archives.Any(x=>x==null||x.Aid<1||x.Episode is <1 or >99999||
            !Regex.IsMatch(x.Bvid??"",@"\ABV[0-9A-Za-z]{10}\z")||x.State is not ("public" or "review" or "rejected" or "locked")))
            return Block("稿件身份或状态不明");
        if(archives.DistinctBy(x=>x.Aid).Count()!=archives.Length||archives.DistinctBy(x=>x.Bvid).Count()!=archives.Length||
            source.Members.Distinct().Count()!=source.MemberCount)return Block("稿件或成员ID重复");
        var byAid=archives.ToDictionary(x=>x.Aid);
        if(source.Members.Any(id=>!byAid.TryGetValue(id,out var a)||a.State!="public"))return Block("成员归属或公开状态需核实，禁止自动移出");
        var groups=archives.ToLookup(x=>x.Episode);
        if(groups.Any(g=>g.Count(x=>x.State=="public")>1))return Block("同集多份公开稿，需人工核实版本");
        var order=archives.Where(x=>x.State=="public").OrderBy(x=>x.Episode).Select(x=>x.Aid).ToArray();
        static Dictionary<long,int> Positions(long[] ids)=>ids.Select((id,i)=>(id,i)).ToDictionary(x=>x.id,x=>x.i+1);
        var current=Positions(source.Members);var desired=Positions(order);
        var rows=new List<MembershipPreview>();
        var max=archives.Select(a=>a.Episode).DefaultIfEmpty().Max();
        for(int ep=1;ep<=max;ep++){
            if(!groups.Contains(ep))rows.Add(new(ep,null,"未见稿件",null,null));
            foreach(var a in groups[ep]){
                int? from=current.TryGetValue(a.Aid,out var f)?f:null;
                int? to=desired.TryGetValue(a.Aid,out var t)?t:null;
                var status=a.State switch{
                    "review"=>"审核中","locked"=>"锁定","rejected"=>"退回",
                    _ when from==null=>"公开未入集",_ when from!=to=>"需调整位置",_=>"位置一致"};
                rows.Add(new(ep,a.Aid,status,from,to));
            }
        }
        return new(true,order.SequenceEqual(source.Members)?"当前公开稿顺序一致":"仅预览，尚未应用",order,rows.ToArray());
    }
    public static bool Confirm(CollectionSnapshot before,CollectionSnapshot after,DateTimeOffset now){
        if(before.Account!=after.Account||before.Show!=after.Show||before.Season!=after.Season||
            before.Collection!=after.Collection||after.Captured<=before.Captured)return false;
        var original=Analyze(before,now);var current=Analyze(after,now);
        return original.Verified&&current.Verified&&original.Order.Length>0&&original.Order.SequenceEqual(after.Members)
            &&current.Order.SequenceEqual(after.Members)
            &&before.Archives.Where(x=>x.State=="public").OrderBy(x=>x.Aid)
                .SequenceEqual(after.Archives.Where(x=>x.State=="public").OrderBy(x=>x.Aid));
    }
}
