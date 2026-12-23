# src/Xuji.Core/EpisodeWork.cs

- EpisodeTarget · class · L3-L3 — public sealed record EpisodeTarget(string Site,string Id,int Season,string Account="");
- EpisodeStamp · class · L4-L7 — public sealed record EpisodeStamp(EpisodeTarget Target,DateTimeOffset LastGood,long Generation,string? Batch,long Revision)
- SubscriptionRevision · variable · L5-L5 — public long SubscriptionRevision{get;internal init;}
- FullRevision · variable · L6-L6 — public string? FullRevision{get;internal init;}
- EpisodeWork · class · L8-L9 — public sealed record EpisodeWork(EpisodeStamp Stamp,string Title,string Status,EpisodeSheet Sheet,int[] Candidates,int[] Occupied,
- EpisodePick · class · L10-L12 — public sealed record EpisodePick(EpisodeStamp Stamp,int[] Episodes)
- IsFull · variable · L11-L11 — public bool IsFull{get;internal init;}
- Store · class · L14-L90 — public sealed partial class Store
- EpisodeArchive · method · L16-L25 — CaptureView? EpisodeArchive(EpisodeTarget target)
- ReadEpisodeWork · method · L26-L65 — public EpisodeWork ReadEpisodeWork(EpisodeTarget target)
- PrepareEpisodePick · method · L66-L74 — public EpisodePick PrepareEpisodePick(EpisodeStamp stamp,IEnumerable<int> episodes)
- ValidateEpisodePick · method · L76-L89 — DateTimeOffset? ValidateEpisodePick(EpisodePick pick,DiscoveryRow current,DiscoveryEpisode[] selected,bool bind,long generation)
