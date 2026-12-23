# src/Xuji.Core/WorkerHealth.cs

- WorkerIdentity · class · L9-L24 — public sealed record WorkerIdentity(int Pid,long StartTicks,string Executable)
- Current · method · L10-L13 — public static WorkerIdentity Current()
- Find · method · L14-L23 — public static WorkerIdentity? Find(int pid)
- WorkerBeat · class · L26-L26 — public sealed record WorkerBeat(long Generation,WorkerIdentity Owner,string Fingerprint,long Stamp,int Attempts,long Due,string Ticket);
- RecoveryDecision · class · L27-L51 — public sealed record RecoveryDecision(string State,string Message,long DelaySeconds=0)
- Decide · method · L28-L50 — public static RecoveryDecision Decide(WorkerBeat beat,long generation,string expected,WorkerIdentity? live,long now,
- WorkerLaunch · class · L53-L63 — public sealed record WorkerLaunch(string Database,long? Generation=null,string Ticket="")
- Parse · method · L54-L61 — public static WorkerLaunch? Parse(string[] args)
- Authorize · method · L62-L62 — public bool Authorize(Store startup)=>Generation==null||startup.ConsumeWorkerTicket(this);
- WorkerHealth · class · L65-L94 — public static class WorkerHealth
- Fingerprint · method · L68-L77 — internal static string Fingerprint(string exe)
- Pulse · method · L78-L93 — public static async Task Pulse(string database,CancellationToken token)
- Store · class · L96-L191 — public sealed partial class Store
- RecordWorkerBeat · method · L97-L111 — internal void RecordWorkerBeat(long generation,WorkerIdentity owner,string build)=>Atomic(()=>
- ReadWorkerBeat · method · L113-L119 — public WorkerBeat? ReadWorkerBeat()
- WorkerBusy · method · L120-L130 — bool WorkerBusy(long generation,long now)
- ConsumeWorkerTicket · method · L132-L146 — internal bool ConsumeWorkerTicket(WorkerLaunch launch)
- SuperviseWorker · method · L148-L190 — public RecoveryDecision SuperviseWorker(string expected,bool online,CancellationToken stop=default)
