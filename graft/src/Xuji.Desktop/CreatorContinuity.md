# src/Xuji.Desktop/CreatorContinuity.cs

- CreatorWorkspace · class · L8-L130 — public sealed partial class CreatorWorkspace
- ClearReconnect · method · L19-L23 — void ClearReconnect(bool reset=true)
- ScheduleReconnect · method · L26-L43 — bool ScheduleReconnect(Func<CancellationToken,Task> job,Exception failure,CancellationToken token)
- ReadOnlySync · method · L44-L44 — Task ReadOnlySync(CancellationToken ct)=>RefreshAccount(ct,false,false,false,readOnlyLogin:true);
- ReconnectReadOnly · method · L45-L53 — async Task ReconnectReadOnly()
- ConfigureContinuity · method · L54-L73 — void ConfigureContinuity()
- ResumeIfAvailable · method · L74-L78 — internal Task ResumeIfAvailable()
- AcquireProfile · method · L79-L82 — void AcquireProfile()
- SaveCurrent · method · L83-L94 — void SaveCurrent()
- ForgetSaved · method · L95-L106 — void ForgetSaved()
- Restore · method · L107-L129 — async Task Restore(CancellationToken ct)
