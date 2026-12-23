# src/Xuji.Core/SourceInspection.cs

- SourceCheck · class · L3-L15 — public sealed record SourceCheck(string Provider,string Search,string Detail,int Episodes=0)
- NeedsVerification · variable · L4-L6 — internal bool NeedsVerification=>Search.Contains("验证")||Detail.Contains("需要验证")||
- Numbers · variable · L7-L7 — public int[] Numbers {get;init;}=[];
- Selected · variable · L8-L8 — public int[] Selected {get;init;}=[];
- Line · variable · L9-L9 — public string Line {get;init;}="";
- Lines · variable · L10-L10 — public Dictionary<int,string> Lines {get;init;}=[];
- Work · variable · L11-L11 — public int Work {get;init;}
- ExactTitle · variable · L12-L12 — public string ExactTitle {get;init;}="";
- Shift · variable · L13-L13 — public int Shift {get;init;}
- Simplified · variable · L14-L14 — public int[] Simplified {get;init;}=[];
- SourceInspection · class · L16-L19 — internal sealed class SourceInspection
- Store · class · L20-L154 — public sealed partial class Store
- SupportsPublicEpisodes · method · L21-L22 — public static bool SupportsPublicEpisodes(string name)=>SupportsFlowPage(name)||AnimeFlowProfiles.HasApiChapters(name)||
- InspectSourcesAsync · method · L23-L30 — public async Task<SourceCheck[]> InspectSourcesAsync(string show,int season,IProgress<string>? progress=null,CancellationToken token=default,bool includeSignedIn=false)
- InspectSourcesCore · method · L32-L149 — internal async Task<SourceCheck[]> InspectSourcesCore(string show,int season,Func<HttpMessageHandler> create,
- CheckInspectionMode · method · L150-L153 — void CheckInspectionMode(string show)
