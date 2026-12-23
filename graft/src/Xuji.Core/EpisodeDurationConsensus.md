# src/Xuji.Core/EpisodeDurationConsensus.cs

- DurationSample · class · L3-L3 — public sealed record DurationSample(string Source,double Seconds,string Origin="");
- DurationVerdict · class · L5-L8 — public sealed record DurationVerdict(double? Reference,int Votes,int Sites,bool Disputed,string Message)
- Outlier · method · L6-L7 — public bool Outlier(double seconds)=>!Disputed&&Reference is double baseline&&EpisodeDurationConsensus.Valid(seconds)
- EpisodeDurationConsensus · class · L10-L74 — public static class EpisodeDurationConsensus
- Valid · method · L11-L11 — internal static bool Valid(double seconds)=>double.IsFinite(seconds)&&seconds is >0 and <=21600;
- Tolerance · method · L13-L13 — static double Tolerance(double seconds)=>Math.Clamp(seconds/120,2.5,8);
- Close · method · L14-L14 — internal static bool Close(double a,double b)=>Math.Abs(b-a)<=Tolerance(Math.Min(a,b));
- Independent · method · L18-L39 — static double[] Independent(IEnumerable<DurationSample> group,double center)
- Evaluate · method · L41-L73 — public static DurationVerdict Evaluate(IReadOnlyList<DurationSample> samples)
