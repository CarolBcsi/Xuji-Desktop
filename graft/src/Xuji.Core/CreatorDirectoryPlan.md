# src/Xuji.Core/CreatorDirectoryPlan.cs

- CreatorDirectoryPlan · class · L9-L131 — public sealed record CreatorDirectoryPlan(string Action,string Message,string Collection,string Title)
- Key · method · L15-L18 — static string Key(string title)
- State · method · L19-L22 — static string State(int state)=>state switch
- Evaluate · method · L24-L130 — public static CreatorDirectoryPlan Evaluate(CreatorDirectory data,CreatorQueueItem item,int weekday=0,string[]? aliases=null)
