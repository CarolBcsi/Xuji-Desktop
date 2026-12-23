# src/Xuji.Core/Leases.cs

- LeaseToken · class · L2-L2 — public sealed record LeaseToken(string Resource,string Owner,long Fence,long Generation);
- Store · class · L3-L29 — public sealed partial class Store
- InitLeases · method · L11-L11 — void InitLeases()=>Exec("CREATE TABLE IF NOT EXISTS leases(resource TEXT PRIMARY KEY,owner TEXT NOT NULL,fence INTEGER NOT NULL,generation INTEGER NOT NULL,expires INTEGER NOT NULL);");
- LeaseExpiry · method · L12-L12 — static long LeaseExpiry(DateTimeOffset now,TimeSpan ttl){if(ttl<=TimeSpan.Zero||ttl>TimeSpan.FromHours(1))throw new ArgumentOutOfRangeException(nameof(ttl));return (now+ttl).ToUnixTimeMilliseconds();}
- TryAcquireLease · method · L13-L20 — public LeaseToken? TryAcquireLease(string resource,string owner,DateTimeOffset now,TimeSpan ttl)
- RenewLease · method · L21-L24 — public bool RenewLease(LeaseToken token,DateTimeOffset now,TimeSpan ttl){var until=LeaseExpiry(now,ttl);InitLeases();return Atomic(()=>
- ReleaseLease · method · L25-L28 — public bool ReleaseLease(LeaseToken token){InitLeases();return Atomic(()=>
