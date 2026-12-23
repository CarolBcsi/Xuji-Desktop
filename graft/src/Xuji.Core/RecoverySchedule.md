# src/Xuji.Core/RecoverySchedule.cs

- RecoveryState · class · L2-L2 — public sealed record RecoveryState(string Attempt,int Failures,DateTimeOffset NextCheck,string Reason);
- Store · class · L3-L22 — public sealed partial class Store
- InitRecovery · method · L4-L4 — void InitRecovery()=>Exec("CREATE TABLE IF NOT EXISTS recovery_schedule(attempt TEXT PRIMARY KEY,failures INTEGER NOT NULL,next_check INTEGER NOT NULL,reason TEXT NOT NULL);");
- RecoveryStatus · method · L5-L5 — public RecoveryState? RecoveryStatus(string attempt){InitRecovery();using var c=Cmd("SELECT failures,next_check,reason FROM recovery_schedule WHERE attempt=$0",attempt);using var r=c.ExecuteReader();return r.Read()?new(attempt,r.GetInt32(0),DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(1)),r.GetString(2)):null;}
- RecoveryCandidates · method · L6-L10 — public List<SubmissionRow> RecoveryCandidates(DateTimeOffset now)
- DeferRecovery · method · L11-L21 — public void DeferRecovery(string attempt,DateTimeOffset now,string reason,long? expectedGeneration=null)
