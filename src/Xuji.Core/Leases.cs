namespace Xuji.Core;
public sealed record LeaseToken(string Resource,string Owner,long Fence,long Generation);
public sealed partial class Store {
 const string ValidLease="""
   typeof(resource)='text' AND length(trim(resource))>0 AND
   typeof(owner)='text' AND length(trim(owner))>0 AND
   typeof(fence)='integer' AND fence BETWEEN 1 AND 9223372036854775806 AND
   typeof(generation)='integer' AND generation BETWEEN 1 AND (SELECT generation FROM control WHERE id=1) AND
   typeof(expires)='integer' AND expires BETWEEN 0 AND 253402300799999
   """;
 void InitLeases()=>Exec("CREATE TABLE IF NOT EXISTS leases(resource TEXT PRIMARY KEY,owner TEXT NOT NULL,fence INTEGER NOT NULL,generation INTEGER NOT NULL,expires INTEGER NOT NULL);");
 static long LeaseExpiry(DateTimeOffset now,TimeSpan ttl){if(ttl<=TimeSpan.Zero||ttl>TimeSpan.FromHours(1))throw new ArgumentOutOfRangeException(nameof(ttl));return (now+ttl).ToUnixTimeMilliseconds();}
 public LeaseToken? TryAcquireLease(string resource,string owner,DateTimeOffset now,TimeSpan ttl){
  ArgumentException.ThrowIfNullOrWhiteSpace(resource);ArgumentException.ThrowIfNullOrWhiteSpace(owner);var until=LeaseExpiry(now,ttl);InitLeases();
  return Atomic<LeaseToken?>(()=>{
   var control=Control();if(control.Intent!="simulation")return null;
   long fence=0;using(var c=Cmd("SELECT fence,generation,expires,("+ValidLease+") FROM leases WHERE resource=$0",resource))using(var r=c.ExecuteReader())if(r.Read()){if(!r.GetBoolean(3))throw new InvalidOperationException("租约记录异常，保留原锁待核实。");fence=r.GetInt64(0);if(r.GetInt64(1)==control.Generation&&r.GetInt64(2)>now.ToUnixTimeMilliseconds())return null;}
   fence=checked(fence+1);Exec("INSERT INTO leases VALUES($0,$1,$2,$3,$4) ON CONFLICT(resource) DO UPDATE SET owner=excluded.owner,fence=excluded.fence,generation=excluded.generation,expires=excluded.expires",resource,owner,fence,control.Generation,until);Event("LEASE_ACQUIRED",resource+" owner="+owner+" fence="+fence);return new(resource,owner,fence,control.Generation);
  });
 }
 public bool RenewLease(LeaseToken token,DateTimeOffset now,TimeSpan ttl){var until=LeaseExpiry(now,ttl);InitLeases();return Atomic(()=>{
  var control=Control();if(control.Intent!="simulation"||control.Generation!=token.Generation)return false;
  using var c=Cmd("UPDATE leases SET expires=$0 WHERE resource=$1 AND owner=$2 AND fence=$3 AND generation=$4 AND expires>$5 AND ("+ValidLease+")",until,token.Resource,token.Owner,token.Fence,token.Generation,now.ToUnixTimeMilliseconds());return c.ExecuteNonQuery()==1;
 });}
 public bool ReleaseLease(LeaseToken token){InitLeases();return Atomic(()=>{
  // Keep fence counter even after release; deleting it would allow token reuse (ABA).
  using var c=Cmd("UPDATE leases SET expires=0 WHERE resource=$0 AND owner=$1 AND fence=$2 AND generation=$3 AND expires<>0 AND ("+ValidLease+")",token.Resource,token.Owner,token.Fence,token.Generation);var changed=c.ExecuteNonQuery()==1;if(changed)Event("LEASE_RELEASED",token.Resource+" fence="+token.Fence);return changed;
 });}
}
