# src/Xuji.Core/FeedLibraryPaths.cs

- Store · class · L3-L56 — public sealed partial class Store
- FeedFiles · class · L4-L4 — sealed record FeedFiles(string Cache,string Final);
- LocateFeed · method · L8-L54 — FeedFiles LocateFeed(string key,string show,int season,int episode,bool reserve=false)
- LocateFeed · method · L55-L55 — FeedFiles LocateFeed(FeedDownloadRequest request)=>LocateFeed(EpisodeKey(request),request.Show,request.Season,request.Episode);
