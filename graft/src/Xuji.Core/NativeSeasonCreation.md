# src/Xuji.Core/NativeSeasonCreation.cs

- SeasonCandidate · class · L7-L27 — public sealed record SeasonCandidate(string Show,int Subject,string Title,string[] Names)
- Label · variable · L8-L8 — public string Label=>$"{Title} · Bangumi {Subject}";
- Key · method · L9-L10 — static string Key(string name)=>Regex.Replace(name.Normalize(NormalizationForm.FormKC),
- CheckDirectory · method · L11-L26 — public void CheckDirectory(CreatorDirectory directory)
- Store · class · L29-L62 — public sealed partial class Store
- UnboundSeasons · method · L30-L42 — internal IEnumerable<SeasonCandidate> UnboundSeasons()
- GuardSeason · method · L43-L47 — internal void GuardSeason(SeasonCandidate candidate)
- BindNewSeason · method · L48-L61 — internal void BindNewSeason(SeasonCandidate candidate,long id,long uid,bool automatic=false)=>Atomic(()=>
- NativeCreator · class · L64-L130 — public sealed partial class NativeCreator
- UploadCoverAsync · method · L65-L81 — public async Task<string> UploadCoverAsync(byte[] jpeg,CancellationToken ct)
- CreateSeasonAsync · method · L83-L91 — internal async Task<long> CreateSeasonAsync(string database,long uid,SeasonCandidate candidate,byte[] jpeg,CancellationToken ct,string? previewSummary=null,Action? guard=null)
- CreateCheckedSeason · method · L92-L129 — async Task<long> CreateCheckedSeason(Store db,long uid,SeasonCandidate candidate,byte[] jpeg,
