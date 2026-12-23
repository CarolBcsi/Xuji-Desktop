# src/Xuji.Core/AutoFeedRoute.cs

- AutoFeedRoute · class · L7-L19 — public sealed class AutoFeedRoute
- Route · variable · L8-L8 — public SourceRoute Route {get;}
- Host · variable · L9-L9 — public string Host=>new Uri(Mp4).IdnHost;
- Language · variable · L10-L10 — public string Language {get;}
- Mp4 · variable · L11-L11 — internal string Mp4 {get;}
- Direct · variable · L12-L12 — internal FsdmDirect? Direct {get;}
- Ticket · variable · L13-L13 — internal ArrivalTicket Ticket {get;}
- Stamp · variable · L14-L14 — internal string Stamp {get;}
- PrimaryStamp · variable · L15-L15 — internal string? PrimaryStamp {get;init;}
- AutoFeedRoute · method · L16-L18 — internal AutoFeedRoute(SourceRoute route,string mp4,ArrivalTicket ticket,string language,string stamp,FsdmDirect? direct=null)
- Store · class · L21-L174 — public sealed partial class Store
- NextFeedRoute · method · L22-L22 — public AutoFeedRoute NextFeedRoute(string show,int season)=>ReadFeedPlan(show,season,false).Route!;
- ReadFeedPlan · method · L24-L28 — (AutoFeedRoute? Route,FsdmPlan? Page) ReadFeedPlan(string show,int season,bool direct)
- SelectFeedRoute · method · L30-L109 — (AutoFeedRoute?,FsdmPlan?) SelectFeedRoute(string show,int season,bool direct)
- PrepareAutoFeedAsync · method · L111-L173 — public async Task<long> PrepareAutoFeedAsync(AutoFeedRoute choice,string tail,bool authorized,
