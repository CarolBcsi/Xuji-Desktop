using System.Globalization;
using System.Text;

namespace Xuji.Core;

public sealed record NativeRepairRow(string Show,string Episode,string Title,string OldAid,string OldBvid,
    string Status,string Replacement,string Action,string Reason);

// An episode gap is not evidence of rights or authorization to re-submit/delete.
// Never mix a guessed public title with a receipt. Only use a complete, single-account directory.
public static class NativeRepairAudit {
    sealed record Owner(ShowRow Show,NativeAlias.Names Names){
        public bool Allowed=>Show.Tracking&&Show.Download&&Show.Upload;
    }
    sealed record Video(DirectoryVideo Entry,string Name,int Number,DirectorySeason[] Groups,Owner[] Exact);

    public static NativeRepairRow[] Build(CreatorDirectory data,ShowRow[] shows,Dictionary<string,string[]> aliases,
        long uid=0,NativePost[]? receipts=null){
        static string Id(long n)=>n.ToString(CultureInfo.InvariantCulture);
        static bool Valid(DirectoryVideo v)=>v.Aid>0&&v.Bvid is {Length:12}&&v.Bvid.StartsWith("BV",StringComparison.Ordinal)
            &&v.Bvid.All(char.IsAsciiLetterOrDigit)&&!string.IsNullOrWhiteSpace(v.Title);
        var owners=shows.Where(s=>s.Season!="").GroupBy(s=>s.Season).Where(g=>g.Count()==1)
            .Select(g=>g.First()).Select(s=>new Owner(s,new NativeAlias.Names(s.Site,aliases.GetValueOrDefault(s.Season)??[])))
            .ToDictionary(o=>o.Show.Season);
        if(!owners.Values.Any(o=>o.Allowed))return [];
        var seasonIndex=data.Seasons.ToLookup(g=>Id(g.Id));
        var members=data.Seasons.SelectMany(g=>g.Members.Select(a=>(a,g))).ToLookup(x=>x.a,x=>x.g);
        var aids=data.Videos.Select(v=>v.Aid).ToHashSet();
        var age=DateTimeOffset.UtcNow-data.Captured;
        bool verified=age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(40)&&
            data.Pages==Math.Max(1,(data.Videos.Length+49)/50)&&aids.Count==data.Videos.Length&&
            data.Videos.All(Valid)&&data.Videos.Select(v=>v.Bvid).Distinct().Count()==data.Videos.Length&&
            data.Seasons.Length==seasonIndex.Count&&data.Seasons.All(g=>g.Complete&&g.Count==g.Members.Length)&&
            members.All(g=>aids.Contains(g.Key)&&g.Count()==1);
        var known=new Dictionary<string,Owner[]>(StringComparer.Ordinal);
        Owner[] Find(string name){
            if(!known.TryGetValue(name,out var mapped))
                known.Add(name,mapped=owners.Values.Where(o=>o.Names.Usable&&o.Names.Exact(name)).ToArray());
            return mapped;
        }
        Video Parse(DirectoryVideo v){
            var title=v.Title.Normalize(NormalizationForm.FormKC);
            var hits=NativeOrder.Labels.Matches(title);
            int ep=hits.Count==1&&NativeOrder.TryNumber(hits[0],out var n)?n:0;
            var name=NativeOrder.Labels.Replace(title,"").Trim();
            return new(v,name,ep,members[v.Aid].ToArray(),Find(name));
        }
        var videos=data.Videos.Select(Parse).ToArray();
        var byNumber=videos.ToLookup(v=>v.Number);
        var result=new List<NativeRepairRow>();
        if(verified&&uid>0&&receipts!=null){
            foreach(var post in receipts.Where(p=>p.Uid==uid&&p.Aid>0&&p.Episode>0&&p.Updated<data.Captured&&
                !aids.Contains(p.Aid)&&!data.Videos.Any(v=>v.Bvid==p.Bvid))){
                var owner=owners.GetValueOrDefault(Id(post.Collection));
                if(owner is not {Allowed:true}||!seasonIndex.Contains(Id(post.Collection)))continue;
                var same=byNumber[post.Episode].Where(v=>v.Groups.Any(g=>g.Id==post.Collection)||v.Exact.Contains(owner)).ToArray();
                var note=same.Length>0?"发现同集线索，请先核实，勿重复投稿。":
                    "本机有回执，当前目录未返回原稿。请核对创作中心通知和退回原因，再决定如何修改成片。";
                result.Add(new(owner.Show.Site,Id(post.Episode),post.Title,Id(post.Aid),post.Bvid,
                    "目录未见",string.Join("、",same.Select(v=>v.Entry.Bvid)),"待核",note));
            }
        }
        foreach(var old in videos.Where(x=>x.Entry.State is -4 or -2 or -50||NativeReview.TrafficAffected(x.Entry.State,x.Entry.Reason))){
            var v=old.Entry;
            // A bound non-upload owner must never be reclassified by a similar title.
            var owner=old.Groups.Length switch{
                0 when old.Exact.Length==1=>old.Exact[0],
                1=>owners.GetValueOrDefault(Id(old.Groups[0].Id)),
                _=>null
            };
            if(owner is not {Allowed:true})continue;
            var show=owner.Show;
            string status=v.State switch{0=>"公开限流",-4=>"锁定",-2=>"退回",_=>"仅自见"};
            void Add(string reason,string action="待核",string replacement="—"){
                string platform=string.IsNullOrWhiteSpace(v.Reason)?"平台未返回具体原因":v.Reason;
                result.Add(new(show.Site,old.Number>0?Id(old.Number):"—",v.Title,Id(v.Aid),v.Bvid,
                    status,replacement,action,$"{reason} · {platform}"));
            }
            if(!verified){Add("快照过期、编号冲突或成员未完整核实");continue;}
            if(old.Number==0||old.Exact.Length!=1||old.Exact[0]!=owner){
                Add("旧稿的番名、季号或集号不唯一");continue;
            }
            var target=seasonIndex[show.Season].SingleOrDefault();
            if(target==null||target.State is <0||Find(target.Title).Length!=1||Find(target.Title)[0]!=owner||
                data.Seasons.Count(g=>owner.Names.Exact(g.Title))!=1){
                Add("原合集缺失、状态异常或名称未唯一对应");continue;
            }
            bool InGroup(Video x)=>x.Groups.Any(g=>g.Id==target.Id);
            bool Exact(Video x)=>x.Exact.Length==1&&x.Exact[0]==owner;
            var others=byNumber[old.Number].Where(x=>x.Entry.Aid!=v.Aid).ToArray();
            var same=others.Where(x=>Exact(x)||InGroup(x)).ToArray();
            var published=same.Where(x=>x.Entry.State==0).ToArray();
            if(v.State==0){
                var matched=uid>0&&receipts?.Count(p=>p.Uid==uid&&p.Collection==target.Id&&p.Episode==old.Number&&
                    p.Aid==v.Aid&&p.Bvid==v.Bvid&&p.Title==v.Title)==1;
                if(!matched||same.Length!=0){
                    Add("原稿仍公开。缺少唯一对应的本机回执，或另有同集线索。请核对原稿和素材，不新投");
                }else Add("已关联本机回执。请在审核页核实无片尾正片，仅制作两档本地草稿，不删除或重投原稿","本地修订");
                continue;
            }
            if(published.Length>0){
                string links=string.Join("、",published.Take(3).Select(x=>x.Entry.Bvid));
                if(published.Length!=1||!Exact(published[0])||!InGroup(published[0]))
                    Add("公开同集线索存在，但归属、数量或名称待核；不重投","待核",links);
                else Add("同集已公开且在目标合集，仅作对照，不删除旧稿","已有公开",links);
                continue;
            }
            if(same.Length>0){Add("同集另有非公开或审核中稿件；先核实状态");continue;}
            if(others.Any(x=>owner.Names.Hint(x.Name)>=.82)||byNumber[0].Any(x=>InGroup(x)||Exact(x)||owner.Names.Hint(x.Name)>=.82)){
                Add("存在相近标题或缺集号稿件，不能推断缺档");continue;
            }
            if(string.IsNullOrWhiteSpace(v.Reason)){Add("需先核实平台处理原因");continue;}
            Add((InGroup(old)?"旧稿在集内":"旧稿未入集")+"，未见同集公开版本；仅标记缺口，须核原因和授权","需要补档");
        }
        return result.OrderBy(r=>r.Status=="公开限流").ThenBy(r=>r.Show,StringComparer.Ordinal)
            .ThenBy(r=>int.TryParse(r.Episode,out var n)?n:int.MaxValue).ThenBy(r=>r.OldAid).ToArray();
    }
}
