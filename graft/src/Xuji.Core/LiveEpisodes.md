# src/Xuji.Core/LiveEpisodes.cs

- LiveEpisodeLine · class · L9-L10 — internal sealed record LiveEpisodeLine(int Episode,string Air,string Source,string Raw,string Output,string Receipt,
- LiveEpisodeShow · class · L11-L16 — internal sealed record LiveEpisodeShow(string Key,string Title,int Subject,int Season,string Permissions,string Collection,
- Label · variable · L13-L13 — public string Label=>Title+(Subject>0?$"   ·   {Subject}":"   ·   未关联");
- Matches · method · L14-L15 — internal bool Matches(string query)=>query.StartsWith('#')?Subject>0&&Subject.ToString()==query[1..]:
- LiveEpisodeBook · class · L17-L17 — internal sealed record LiveEpisodeBook(LiveEpisodeShow[] Shows,string Account,string Files,DateTimeOffset? Expires);
- Store · class · L19-L202 — public sealed partial class Store
- EpisodeOwner · class · L20-L20 — sealed record EpisodeOwner(ShowRow Row,int Subject,int Season,TrackProof? Proof,NativeAlias.Names Names,bool Unique,BangumiEntry? Entry);
- LiveVideo · class · L21-L21 — sealed record LiveVideo(DirectoryVideo Video,int Number,string Name,long Group,int Position);
- LiveDownload · class · L22-L22 — sealed record LiveDownload(string Provider,string Source,long Size);
- ReadLiveEpisodes · method · L24-L201 — internal LiveEpisodeBook ReadLiveEpisodes(long uid,CreatorDirectory? directory,CancellationToken ct)
