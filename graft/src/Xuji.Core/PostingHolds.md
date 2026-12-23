# src/Xuji.Core/PostingHolds.cs

- PostingHold · class · L5-L11 — public sealed record PostingHold(string ShowId,string Title,long Collection,int Episode,long Aid,string Reason)
- NeedsNewSource · variable · L6-L6 — public bool NeedsNewSource=>Review?.Action==NativeReview.SexualHold;
- SeriesEnabled · variable · L7-L7 — public bool SeriesEnabled {get;internal init;}
- Subject · variable · L8-L8 — internal int Subject {get;init;}
- Review · variable · L9-L9 — internal NativeReview? Review {get;init;}
- Series · variable · L10-L10 — internal NativeSeriesHold? Series {get;init;}
- Store · class · L13-L102 — public sealed partial class Store
- PostingHolds · method · L14-L37 — public PostingHold[] PostingHolds(long uid)
- RequirePostingHold · method · L39-L62 — void RequirePostingHold(long uid,PostingHold item,CreatorDirectory directory)
- CheckPostingHoldAsync · method · L64-L73 — public async Task<string> CheckPostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct)
- ResumePostingHoldAsync · method · L75-L101 — public async Task<string> ResumePostingHoldAsync(long uid,PostingHold item,CreatorDirectory directory,CancellationToken ct,EpisodeSplit? split=null)
