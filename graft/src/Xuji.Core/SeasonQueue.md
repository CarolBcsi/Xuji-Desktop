# src/Xuji.Core/SeasonQueue.cs

- SeasonRepairTask · class · L6-L9 — public sealed record SeasonRepairTask(long Id,string Account,string Show,int Season,string OldId,string Target,
- Label · variable · L8-L8 — public string Label=>$"#{Id} · {Account} · {State} · {(OldId==""?"新建":OldId)} → {(Target==""?"待绑定":Target)} · 已核 {Verified}/{Total} · {Message}";
- Store · class · L11-L142 — public sealed partial class Store
- InitSeasonQueue · method · L12-L19 — void InitSeasonQueue()=>Exec("""
- SeasonRepairs · method · L21-L32 — public List<SeasonRepairTask> SeasonRepairs()
- SeasonProof · method · L33-L37 — static string SeasonProof(SeasonRepairInput x)
- RequireSeasonPlan · method · L38-L56 — static SeasonRepairDecision RequireSeasonPlan(SeasonRepairInput x,DateTimeOffset now)
- QueueSeasonRepair · method · L57-L58 — public long QueueSeasonRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread)=>
- RetrySeasonRepair · method · L59-L60 — public long RetrySeasonRepair(SeasonRepairTask previous,SeasonRepairInput preview,Func<SeasonRepairInput> reread)=>
- ScheduleRepair · method · L61-L92 — long ScheduleRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread,SeasonRepairTask? retry)
- RepairReady · method · L93-L93 — bool RepairReady(SeasonRepairTask row)=>CanRunScope("upload",row.Show)&&!IsTransferOnly()&&QuotaFor(row.Account)==null;
- ProcessNextSeasonRepair · method · L94-L94 — public bool ProcessNextSeasonRepair(DateTimeOffset now,long? generation=null)=>RepairStep(now,null,generation);
- RepairStep · method · L95-L141 — internal bool RepairStep(DateTimeOffset now,Action? afterCommit,long? generation=null)
