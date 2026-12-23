# src/Xuji.Core/Quota.cs

- QuotaHold · class · L2-L2 — public sealed record QuotaHold(string Account,int Code,int Failures,DateTimeOffset Due,string Token);
- Store · class · L3-L74 — public sealed partial class Store
- InitQuota · method · L4-L7 — void InitQuota()=>Exec("""
- QuotaFor · method · L8-L13 — public QuotaHold? QuotaFor(string account)
- HoldQuota · method · L14-L20 — void HoldQuota(string account,int code,DateTimeOffset now)
- RefusalEvidence · method · L21-L29 — void RefusalEvidence(string attempt,int code)
- CheckQuota · method · L30-L47 — public bool CheckQuota(string account,DateTimeOffset now,Func<int?> probe,long? expectedGeneration=null)
- SetSampleQuotaResponse · method · L48-L54 — public void SetSampleQuotaResponse(int code)
- InitQuotaFixture · method · L55-L55 — void InitQuotaFixture()=>Exec("CREATE TABLE IF NOT EXISTS fixture_quota(account TEXT PRIMARY KEY,code INTEGER NOT NULL)");
- FixtureQuota · method · L56-L60 — internal int? FixtureQuota(string account)
- RequestSampleQuotaCheck · method · L61-L65 — public void RequestSampleQuotaCheck()=>Atomic(()=>
- CheckSampleQuota · method · L66-L69 — public bool CheckSampleQuota(long? expectedGeneration=null)=>CheckQuota(SampleAccount,DateTimeOffset.UtcNow,()=>
- SampleQuotaSummary · method · L70-L73 — public string SampleQuotaSummary()
