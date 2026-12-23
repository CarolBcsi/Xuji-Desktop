# src/Xuji.Core/ShelfHealth.cs

- ShelfRepair · class · L4-L4 — public sealed record ShelfRepair(ShelfHealth Row,int[] Episodes,int[] Added,string Stamp,long Generation);
- Store · class · L5-L138 — public sealed partial class Store
- HealthOrigin · method · L7-L10 — string HealthOrigin(ShelfSchedule plan)=>SweepHash(new
- HealthCheckpoint · method · L11-L27 — void HealthCheckpoint(long id,string result,DateTimeOffset now,int[]? episodes,int[] added,ShelfSchedule? failed=null)
- ReadHealth · method · L28-L32 — public ShelfReport ReadHealth()
- HealthSnapshot · method · L33-L75 — ShelfReport HealthSnapshot()
- PreviewRepair · method · L76-L81 — public ShelfRepair PreviewRepair(ShelfHealth row,CancellationToken token=default)
- InspectRepair · method · L82-L116 — (ShelfRepair Preview,ShelfSchedule Plan,FeedReport Report) InspectRepair(ShelfHealth row,SweepFiles? pins,CancellationToken token)
- ApplyRepair · method · L117-L137 — public int ApplyRepair(ShelfRepair preview,CancellationToken token=default)
