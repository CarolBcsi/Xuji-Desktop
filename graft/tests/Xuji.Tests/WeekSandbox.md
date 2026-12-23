# tests/Xuji.Tests/WeekSandbox.cs

- WeekSandbox · class · L2-L27 — public sealed class WeekSandbox:IDisposable
- Db · variable · L3-L3 — public Store Db {get;}
- Folder · variable · L4-L4 — public string Folder {get;}
- Database · variable · L5-L5 — public string Database {get;}
- FileFor · method · L6-L6 — public string FileFor(string name)=>Path.Combine(Folder,name);
- Board · method · L7-L7 — public WeekSheet Board()=>Db.ReadWeek(1);
- Preview · method · L8-L11 — public WeekPreview Preview()
- WeekSandbox · method · L12-L25 — public WeekSandbox(string temp,string fixture,bool bind=true)
- Dispose · method · L26-L26 — public void Dispose()=>Db.Dispose();
