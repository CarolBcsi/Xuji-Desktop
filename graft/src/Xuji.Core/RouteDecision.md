# src/Xuji.Core/RouteDecision.cs

- Store · class · L5-L189 — public sealed partial class Store
- LocalOrder · method · L6-L16 — string[] LocalOrder(string show,int season)
- RoutePolicy · method · L17-L17 — public string RoutePolicy(string show,int season)=>LocalOrder(show,season).Length==0?"全局顺序":"本季顺序";
- SeasonProviders · method · L18-L31 — public SourceProvider[] SeasonProviders(string show,int season)
- ReadRouteReview · method · L32-L36 — public RouteReview ReadRouteReview(string show,int season,CancellationToken token=default)
- RouteSnapshot · method · L37-L108 — RouteReview RouteSnapshot(string show,int season,CancellationToken token,HashSet<int>? received=null)
- FreshRoute · method · L109-L113 — RouteReview FreshRoute(RouteReview report,CancellationToken token)
- ExplainRoute · method · L114-L136 — public RouteChoice[] ExplainRoute(RouteReview report,int episode,CancellationToken token=default)
- WriteRoute · method · L137-L143 — void WriteRoute(string show,int season,string[] ids,string pin)
- PlanRoutes · method · L144-L171 — RoutePlan PlanRoutes(RouteReview report,string[] order,string pin,CancellationToken token)
- PreviewRouteOrder · method · L172-L176 — public RoutePlan PreviewRouteOrder(RouteReview report,string[] order,string pin,CancellationToken token=default)
- ApplyRouteOrder · method · L177-L188 — public void ApplyRouteOrder(RoutePlan plan,CancellationToken token=default)=>Atomic(()=>
