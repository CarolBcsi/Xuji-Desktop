using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Preserve member order. A missing installment is not an inversion.
public sealed record ExistingOrderRow(long Id,string Title,string Status,string Current,string Desired,string Protection,string[] Entries){
    public bool CanRepair=>Status=="乱序"&&Protection=="";
}

public static class ExistingOrder {
    static readonly Regex DateOrSpecial=new(@"(?:[12][0-9]{3}\s*[-./年]\s*[01]?[0-9]\s*[-./月]|[12][0-9]{3}[01][0-9][0-3][0-9]|[0-9]{1,2}月[0-9]{1,2}日|特别篇|特別篇|预告|花絮|番外|集锦|总集篇|剧场版|(?<![A-Z])(?:PV|OVA|OAD|SP)(?![A-Z]))",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(150));
    internal static int Episode(string title){
        var s=title.Normalize(NormalizationForm.FormKC);
        var tags=NativeOrder.Labels.Matches(s);
        return tags.Count==1&&NativeOrder.TryNumber(tags[0],out int n)?n:0;
    }
    internal static string Stem(string title)=>NativeOrder.Labels.Replace(title.Normalize(NormalizationForm.FormKC),"").Trim();
    internal static bool Special(string title)=>DateOrSpecial.IsMatch(title.Normalize(NormalizationForm.FormKC));

    public static ExistingOrderRow[] Audit(CreatorDirectory data,Store? db=null){
        var videos=data.Videos.ToDictionary(x=>x.Aid);
        var ambiguous=data.Seasons.SelectMany(s=>s.Members).GroupBy(x=>x).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var owned=db?.Shows().ToLookup(x=>x.Season);
        var aliases=db==null?null:NativeAlias.Index(db,data);
        var complete=data.Seasons.All(s=>s.Complete&&s.Count==s.Members.Length)&&
            data.Pages==Math.Max(1,(videos.Count+49)/50);
        ExistingOrderRow Read(DirectorySeason s){
            var rows=s.Members.Select(a=>videos.GetValueOrDefault(a)).ToArray();
            var nums=rows.Select(v=>v==null?0:Episode(v.Title)).ToArray();
            var sorted=nums.Order().ToArray();
            var status=!s.Complete||s.Count!=rows.Length||rows.Any(v=>v==null)||s.Members.Any(ambiguous.Contains)?"成员待核":
                rows.Length==0?"空合集":nums.Contains(0)?"集号待核":nums.Distinct().Count()!=nums.Length?"重复集号":
                nums.SequenceEqual(sorted)?"已升序":"乱序";
            string Protect(){
                if(s.State!=0)return "合集状态未通过";
                if(!complete||status=="成员待核")return "目录、成员或归属不全";
                if(status=="空合集")return "没有成员";
                if(rows.Any(v=>v!.State!=0))return "含非公开稿件";
                if(status=="重复集号")return "同集多稿，不能推断先后";
                if(nums.Contains(0))return "需要唯一的第 N 话或第 N 集";
                if(Special(s.Title)||rows.Any(v=>Special(v!.Title)))return "日期、番外或特殊题名";
                if(owned==null)return "未连接番库";
                var key=s.Id.ToString();
                var shows=owned[key].ToArray();
                if(shows.Length!=1)return "无唯一番库绑定";
                var owner=shows[0];
                if(!owner.Tracking||!owner.Download||!owner.Upload)return "未开启追踪、下载或上传";
                var names=new NativeAlias.Names(owner.Site,aliases!.GetValueOrDefault(key)??[]);
                if(!names.Usable)return "番名或季别待核";
                bool CollectionName(string value)=>names.Exact(value)||names.Compatible(value);
                if(!CollectionName(s.Title)||data.Seasons.Count(x=>CollectionName(x.Title))!=1||
                   rows.Any(v=>!names.Exact(Stem(v!.Title))&&!names.Compatible(Stem(v!.Title))))
                    return "番名或季别待核";
                if(db!.BangumiFor(owner.Id) is not >0||db.MigrationExcluded(owner.Id))return "需核实 Bangumi 绑定及上传范围";
                return "";
            }
            var display=nums.Select(n=>n==0?"?":n.ToString()).ToArray();
            return new(s.Id,s.Title,status,string.Join(" · ",display),
                status is "乱序" or "已升序"?string.Join(" · ",sorted):"",Protect(),
                rows.Select((v,i)=>$"{i+1}.  第 {display[i]} 集    {v?.Title??"未找到稿件"}    av{s.Members[i]}  {v?.Bvid}").ToArray());
        }
        return data.Seasons.Select(Read).OrderBy(s=>s.Status switch{"乱序"=>0,"重复集号"=>1,"已升序"=>3,_=>2}).ToArray();
    }
}
