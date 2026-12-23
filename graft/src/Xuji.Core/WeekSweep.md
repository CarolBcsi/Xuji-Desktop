# src/Xuji.Core/WeekSweep.cs

- Store · class · L6-L123 — public sealed partial class Store
- WeekPins · class · L9-L21 — sealed class WeekPins:IDisposable
- Add · method · L11-L15 — public SweepFiles Add(string folder,CancellationToken token)
- CheckLimit · method · L16-L19 — public void CheckLimit()
- Dispose · method · L20-L20 — public void Dispose(){foreach(var set in sets)set.Dispose();}
- PreviewWeek · method · L23-L29 — public WeekPreview PreviewWeek(WeekSheet sheet,WeekRow[] selected,string folder,CancellationToken token=default)
- InspectWeek · method · L30-L89 — WeekPreview InspectWeek(WeekSheet sheet,WeekRow[] picks,string directory,WeekPins pins,
- ApplyWeek · method · L90-L91 — public int ApplyWeek(WeekPreview preview,CancellationToken token=default)=>
- ArmWeek · method · L93-L94 — public long[] ArmWeek(WeekPreview preview,int hour,int minute,CancellationToken token=default)=>
- CommitWeek · method · L96-L122 — (int Writes,long[] Plans) CommitWeek(WeekPreview preview,bool schedule,int hour,int minute,CancellationToken token)
