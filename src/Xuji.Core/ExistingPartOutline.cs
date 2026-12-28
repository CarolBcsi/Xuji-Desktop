using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// View-only observations. Key by the exact in-memory archive reply, not by
// AID: a refresh, a patched detail or a restored report must lose this proof.
// Never add fields to the signed directory, receipt or membership records.
internal sealed partial record ExistingPartOutline(long Uid,long Collection,int[] Episodes,long FirstCid,int Count) {
    static readonly ConditionalWeakTable<NativeDetail,ExistingPartOutline> Seen=new();
    static readonly Regex CountLabel=new(@"全\s*([0-9一二两兩三四五六七八九十]{1,3})\s*[集话話]",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex Subtitle=new(@"【(?:简中|簡中|繁中|中文)字幕】",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    static readonly Regex PartLabel=new(@"\A[Pp]([0-9]{1,3})[\s.·、:_-]*",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    static (string Name,int Count) Work(string title,bool removeEpisode){
        if(title.Length>512||!title.Contains('全'))return ("",0);
        var s=title.Normalize(NormalizationForm.FormKC);
        var count=CountLabel.Matches(s);
        if(count.Count!=1)return ("",0);
        var number=ExistingOrder.Episode("第"+count[0].Groups[1].Value+"集");
        if(number is <2 or >99)return ("",0);
        if(removeEpisode)s=ExistingOrder.Stem(s);
        return (Key(CountLabel.Replace(s,"")),number);
    }
    static string Key(string s)=>Subtitle.Replace(s,"").Replace("【","").Replace("】","").Replace(" ","").Trim();
    internal static int PartEpisode(string part,string title,int position){
        if(string.IsNullOrWhiteSpace(part)||part.Length>512||part.Any(char.IsControl))return 0;
        var label=part.Normalize(NormalizationForm.FormKC).Trim();
        var prefix=PartLabel.Match(label);
        if(prefix.Success){
            if(!int.TryParse(prefix.Groups[1].Value,out var ordinal)||ordinal!=position)return 0;
            label=label[prefix.Length..];
        }
        var marks=NativeOrder.Labels.Matches(label);
        if(marks.Count!=1||!marks[0].Value.StartsWith('第')||!NativeOrder.TryNumber(marks[0],out var ep))return 0;
        var extra=Key(ExistingOrder.Stem(label));
        if(extra.Length==0)return ep;
        var expected=Work(title,true);
        if(extra==expected.Name||Work(label,true)==expected&&expected.Name!="")return ep;
        return 0;
    }
    internal static void Remember(NativeDetail detail,ExistingPartOutline proof)=>Seen.Add(detail,proof);

    // A group is a verified overlap only when each caption starts at its own
    // episode and all individual P titles prove the complete remaining range.
    // An ordinary duplicate (including two single-P releases) stays a duplicate.
    internal static int Project(CreatorDirectory directory,long uid,NativeDetail[] details,
        ExistingOrderRow[] rows,ref ExistingDuplicate[] duplicates){
        if(uid<=0||directory.Seasons.Length==0||directory.Pages!=Math.Max(1,(directory.Videos.Length+49)/50))return 0;
        var candidates=directory.Seasons.Where(s=>s is {Complete:true,State:0,Count:>=2 and <=100}
            &&s.Count==s.Members.Length&&s.Title.Contains('全')).ToArray();
        if(candidates.Length==0)return 0;
        var videos=directory.Videos.ToDictionary(v=>v.Aid);
        var observations=details.ToLookup(d=>d.Aid);
        var ownership=directory.Seasons.SelectMany(s=>s.Members).ToLookup(id=>id);
        var projections=new Dictionary<long,ExistingOrderRow>();
        foreach(var group in candidates){
            var row=rows.FirstOrDefault(x=>x.Id==group.Id);
            if(row==null||row.Status is not ("重复集号" or "已升序" or "乱序")||
                directory.Seasons.Count(s=>s.Id==group.Id)!=1)continue;
            var expected=Work(group.Title,false);
            if(expected.Name==""||group.Members.Length<expected.Count)continue;
            var labels=new List<int>();
            var parts=new List<int[]>();
            foreach(var aid in group.Members){
                if(ownership[aid].Count()!=1||!videos.TryGetValue(aid,out var v)||v.State!=0||
                    Work(v.Title,true)!=expected||observations[aid].Count()>1)break;
                var label=ExistingOrder.Episode(v.Title);
                if(label<=0||label>expected.Count)break;
                var d=observations[aid].SingleOrDefault();
                if(d!=null&&(d.Title!=v.Title||d.Bvid!=v.Bvid||d.State!=0))break;
                labels.Add(label);
                parts.Add(d!=null&&Seen.TryGetValue(d,out var item)&&item.Uid==uid&&item.Collection==group.Id?
                    item.Episodes:[]);
            }
            if(labels.Count!=group.Members.Length||labels.Distinct().Count()!=expected.Count||parts.All(p=>p.Length==1))continue;
            var cidEvidence=For(directory,uid,group);
            bool proved=labels.Count==expected.Count&&!cidEvidence.Values.Any(c=>c.State=="different_cid")&&labels.Select((ep,i)=>
                parts[i].SequenceEqual(Enumerable.Range(ep,expected.Count-ep+1))).All(x=>x);
            if(!proved&&(row.Status!="重复集号"||!ExistingOrder.Special(group.Title)&&!parts.Any(p=>p.Length>1)))continue;
            var entries=row.Entries.Select((entry,i)=>entry+"　"+
                (parts[i].Length==0?"分 P 资料不全":string.Join("、",parts[i].Select((n,j)=>$"P{j+1} 第{n}集")))+
                (cidEvidence.GetValueOrDefault(group.Members[i])?.State switch{
                    "first_cid_match"=>" · 合集指向首 P","different_cid"=>" · 与首 P 不同",_=>""
                })).ToArray();
            var protection=proved?"各稿从标题集号收录到末集，分 P 范围重叠，保留原顺序。":
                $"标题标注全 {expected.Count} 集，合集有 {labels.Count} 条原稿。分 P 内容尚未逐一核实，保留全部成员。";
            projections[group.Id]=row with{Status=proved?"分 P 重叠":"分 P 待核",Protection=protection,
                Entries=entries,Desired="",Current=proved?string.Join(" · ",parts.Select(p=>p.Length>1?$"{p[0]}–{p[^1]}":p[0].ToString())):row.Current};
        }
        if(projections.Count==0)return 0;
        for(int i=0;i<rows.Length;i++)if(projections.TryGetValue(rows[i].Id,out var updated))rows[i]=updated;
        duplicates=duplicates.Where(d=>!projections.ContainsKey(d.Collection)).ToArray();
        return projections.Count;
    }
}

public sealed partial class NativeCreator {
    static void ObservePartOutline(long uid,NativeDetail d,JsonElement arc,JsonElement parts){
        if(uid<=0||d.State!=0||d.Parts==1&&!d.Title.Contains('全')||N(arc,"mid")!=uid||
            N(arc,"season_id") is not (>0 and long collection)||parts.ValueKind!=JsonValueKind.Array||
            d.Parts is not (>=1 and <=1000 and int count)||count!=N(arc,"videos"))return;
        var episodes=new int[count];
        var cids=new HashSet<long>();
        int i=0;
        long first=0;
        bool labels=d.Title.Contains('全');
        foreach(var part in parts.EnumerateArray()){
            static bool Matches(JsonElement node,string key,long id)=>Field(node,key).ValueKind==JsonValueKind.Undefined||N(node,key)==id;
            if(!Matches(part,"mid",uid)||!Matches(part,"aid",d.Aid)||!Matches(part,"season_id",collection)||
                !Matches(part,"page",i+1)||Field(part,"bvid").ValueKind!=JsonValueKind.Undefined&&S(part,"bvid")!=d.Bvid||
                N(part,"cid") is not (>0 and long cid)||!cids.Add(cid))return;
            if(i==0)first=cid;
            if(!labels){i++;continue;}
            var title=S(part,"title");
            var alternate=S(part,"part");
            if(title.Length>0&&alternate.Length>0&&title!=alternate)labels=false;
            int episode;
            try{episode=ExistingPartOutline.PartEpisode(title.Length>0?title:alternate,d.Title,i+1);}
            catch(Exception error)when(error is RegexMatchTimeoutException or ArgumentException){episode=0;}
            if(episode<=0)labels=false;
            episodes[i++]=episode;
        }
        if(i==count)ExistingPartOutline.Remember(d,new(uid,collection,labels?episodes:[],first,count));
    }
}
