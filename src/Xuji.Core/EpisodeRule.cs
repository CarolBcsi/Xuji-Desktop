using System.Globalization;

namespace Xuji.Core;

// Keep only the normalized intervals. No expansion, even for an open-ended subscription.
public sealed record EpisodeRule(string Mode,string Expression){
    const int LastEpisode=99999;
    public const int MaxLength=2048;
    readonly (string Text,(int Start,int End)[] Intervals) rule=Normalize(Mode,Expression);
    public string Mode{get;}=Mode;
    public string Expression=>rule.Text;
    public string Label=>Mode=="全季"?Mode:Mode+" "+Expression;
    public static EpisodeRule Parse(string mode,string expression)=>new(mode,expression);
    public bool Equals(EpisodeRule? other)=>other!=null&&Mode==other.Mode&&Expression==other.Expression;
    public override int GetHashCode()=>HashCode.Combine(Mode,Expression);

    public bool Includes(int episode){
        if(episode is <1 or >LastEpisode)return false;
        if(Mode=="全季")return true;
        int lo=0,hi=rule.Intervals.Length-1;
        while(lo<=hi){
            int mid=(lo+hi)/2;
            var (start,end)=rule.Intervals[mid];
            if(episode<start)hi=mid-1;
            else if(episode>end)lo=mid+1;
            else return Mode=="只追";
        }
        return Mode=="跳过";
    }

    static int Number(ReadOnlySpan<char> token){
        token=token.Trim();
        if(token.Length is <1 or >5||token.ContainsAnyExceptInRange('0','9')||
            !int.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out int n)||n<1)
            throw new ArgumentException("集号须为 1–99999 的整数。示例：1,3-6,9+");
        return n;
    }

    static (string Text,(int Start,int End)[] Intervals) Normalize(string mode,string expression){
        if(mode is not ("全季" or "只追" or "跳过"))throw new ArgumentException("请选择全季、只追或跳过。");
        if(expression==null||expression.Length>MaxLength)throw new ArgumentException($"订阅范围须为不超过 {MaxLength} 字符的文本。");
        if(mode=="全季"){
            if(!string.IsNullOrWhiteSpace(expression))throw new ArgumentException("追踪全季时请清空集号范围。");
            return ("",[]);
        }
        var input=new List<(int Start,int End)>();
        bool open=false;
        foreach(string part in expression.Split([',','，','、'],StringSplitOptions.TrimEntries)){
            if(part.Length==0)throw new ArgumentException("订阅范围不能有空项。示例：1,3-6,9+");
            int dash=part.IndexOf('-');
            if(dash>=0){
                int start=Number(part.AsSpan(0,dash)),end=Number(part.AsSpan(dash+1));
                if(start>end)throw new ArgumentException("范围的结束集号不能小于开始集号。");
                input.Add((start,end));
            }else if(part.EndsWith('+')){
                input.Add((Number(part.AsSpan(0,part.Length-1)),LastEpisode));
                open=true;
            }else{
                int n=Number(part);
                input.Add((n,n));
            }
        }
        input.Sort();
        var merged=new List<(int Start,int End)>();
        foreach(var interval in input){
            if(merged.Count==0||interval.Start>merged[^1].End+1)merged.Add(interval);
            else if(interval.End>merged[^1].End)merged[^1]=(merged[^1].Start,interval.End);
        }
        var text=string.Join(",",merged.Select(r=>open&&r.End==LastEpisode?$"{r.Start}+":
            r.Start==r.End?r.Start.ToString(CultureInfo.InvariantCulture):$"{r.Start}-{r.End}"));
        return (text,merged.ToArray());
    }
}
