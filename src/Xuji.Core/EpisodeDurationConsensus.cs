namespace Xuji.Core;

public sealed record DurationSample(string Source,double Seconds,string Origin="");

public sealed record DurationVerdict(double? Reference,int Votes,int Sites,bool Disputed,string Message){
    public bool Outlier(double seconds)=>!Disputed&&Reference is double baseline&&EpisodeDurationConsensus.Valid(seconds)
        &&!EpisodeDurationConsensus.Close(baseline,seconds);
}

public static class EpisodeDurationConsensus {
    internal static bool Valid(double seconds)=>double.IsFinite(seconds)&&seconds is >0 and <=21600;
    // A minute and a half tolerates 2.5s; 10 min tolerates 5s; longer works never tolerate >8s.
    static double Tolerance(double seconds)=>Math.Clamp(seconds/120,2.5,8);
    internal static bool Close(double a,double b)=>Math.Abs(b-a)<=Tolerance(Math.Min(a,b));

    // Each station and each known media origin can participate at most once.
    // Reassigning a shared origin matters: A -> {x,y}, B -> {x} has two independent votes.
    static double[] Independent(IEnumerable<DurationSample> group,double center){
        var options=group.GroupBy(s=>s.Source,StringComparer.OrdinalIgnoreCase)
            .Select(g=>g.OrderBy(s=>Math.Abs(s.Seconds-center)).ThenBy(s=>s.Seconds)
                .ThenBy(s=>s.Origin,StringComparer.Ordinal).DistinctBy(s=>s.Origin).ToArray())
            .OrderBy(g=>g.Length).ThenBy(g=>g[0].Source,StringComparer.OrdinalIgnoreCase).ToArray();
        var used=new Dictionary<(string Origin,int UnknownSite),int>();
        var picks=new double[options.Length];
        bool Assign(int site,HashSet<(string,int)> visited){
            foreach(var sample in options[site]){
                // An absent origin is not evidence that every unlabelled source is a mirror.
                var key=(sample.Origin,sample.Origin.Length==0?site:-1);
                if(!visited.Add(key))continue;
                if(used.TryGetValue(key,out var other)&&!Assign(other,visited))continue;
                used[key]=site;
                picks[site]=sample.Seconds;
                return true;
            }
            return false;
        }
        for(int site=0;site<options.Length;site++)Assign(site,[]);
        return picks.Where(n=>n>0).Order().ToArray();
    }

    public static DurationVerdict Evaluate(IReadOnlyList<DurationSample> samples){
        ArgumentNullException.ThrowIfNull(samples);
        var rows=samples.Where(s=>s!=null&&!string.IsNullOrWhiteSpace(s.Source)&&Valid(s.Seconds))
            .Select(s=>s with{Source=s.Source.Trim(),Origin=s.Origin?.Trim()??""})
            .OrderBy(s=>s.Seconds).ToArray();
        if(rows.Length==0)return new(null,0,0,false,"没有可用的同集时长，无法跨站核对。");
        int sites=Independent(rows,0).Length;
        if(sites<2)return new(null,1,1,false,"仅 1 份独立站点证据，不能判断是否含广告。");

        double[] best=[];
        double left=0,right=0;
        int end=0;
        // Consider complete windows, not adjacent pairs. Two overlapping majorities
        // may disagree when a single site carries both the long and the short cut.
        for(int start=0;start<rows.Length;start++){
            double low=rows[start].Seconds;
            if(start>0&&low==rows[start-1].Seconds)continue;
            int previous=end;
            while(end<rows.Length&&Close(low,rows[end].Seconds))end++;
            if(end==previous||end-start<best.Length)continue; // subset of an already counted window
            double high=rows[end-1].Seconds;
            var votes=Independent(rows[start..end],(low+high)/2);
            if(votes.Length<best.Length)continue;
            if(votes.Length>best.Length){best=votes;left=low;}
            right=high;
        }
        int count=best.Length;
        if(count<=sites/2||!Close(left,right))
            return new(null,count,sites,true,$"同集时长存在分歧，{sites} 个独立来源中最多 {count} 票一致，未形成唯一多数。");
        double baseline=(best[(count-1)/2]+best[count/2])/2;
        return new(baseline,count,sites,false,
            $"同集时长 {count}/{sites} 站一致，基准 {baseline:0.###} 秒，容差约 {Tolerance(baseline):0.#} 秒。");
    }
}
