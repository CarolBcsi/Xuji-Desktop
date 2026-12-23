# src/Xuji.Core/PostingPreferences.cs

- PostingCoverMode · enum · L3-L3 — public enum PostingCoverMode { Detail, Early, Middle, Late }
- PostingPreferences · class · L7-L30 — public sealed record PostingPreferences(PriorityMode Priority=PriorityMode.Normal,bool Ascending=false,
- Description · variable · L9-L12 — public string Description=>new DispatchSettings(WorkMode.Auto,Priority).PriorityLabel+" · "+
- SelectFrame · method · L16-L29 — public static VideoCoverFrame SelectFrame(VideoCoverFrame[] frames,PostingCoverMode mode)
- Store · class · L32-L64 — public sealed partial class Store
- GetPostingPreferences · method · L33-L43 — public PostingPreferences GetPostingPreferences()
- SetPostingPreferences · method · L45-L63 — public DispatchSettings SetPostingPreferences(PostingPreferences value)
