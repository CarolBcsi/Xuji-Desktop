# src/Xuji.Core/WeekIntakeHistory.cs

- WeekIntakePart · class · L3-L7 — public sealed record WeekIntakePart(long Id,string Show,int Season,int Episode,string Provider,string FileName,
- Waiting · variable · L5-L5 — public bool Waiting=>Status is "等待" or "复检";
- Action · variable · L6-L6 — public string Action=>Bind?"出片后模拟投稿":"仅准备";
- WeekIntakeBatch · class · L8-L14 — public sealed record WeekIntakeBatch(long Id,DateTimeOffset Created,long Generation,WeekIntakePart[] Items,string Stamp)
- Time · variable · L9-L9 — public string Time=>Created.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
- Pending · variable · L10-L10 — public int Pending=>Items.Count(i=>i.Waiting);
- Handed · variable · L11-L11 — public int Handed=>Items.Count(i=>i.Status=="已交接"&&i.IntakeId>0);
- Shows · variable · L12-L12 — public int Shows=>Items.Select(i=>i.Show).Distinct().Count();
- Bound · variable · L13-L13 — public int Bound=>Items.Count(i=>i.Bind);
- Store · class · L16-L102 — public sealed partial class Store
- InitWeekIntake · method · L17-L23 — void InitWeekIntake()=>Exec("""
- SaveWeekIntake · method · L24-L31 — void SaveWeekIntake(long generation,List<long> keys)
- DuplicateWeekClipException · class · L33-L33 — sealed class DuplicateWeekClipException:InvalidOperationException {}
- RequiresWeekProof · method · L34-L40 — bool RequiresWeekProof(long key,bool intake)
- CheckWeekDuplicate · method · L43-L52 — void CheckWeekDuplicate(long inbox,long intake)
- IntakeBatches · method · L53-L82 — WeekIntakeBatch[] IntakeBatches(long? only=null)
- WeekIntakeHistory · method · L83-L87 — public WeekIntakeBatch[] WeekIntakeHistory()
- CancelWeekIntake · method · L88-L101 — public int CancelWeekIntake(WeekIntakeBatch batch,CancellationToken token=default)=>Atomic(()=>
