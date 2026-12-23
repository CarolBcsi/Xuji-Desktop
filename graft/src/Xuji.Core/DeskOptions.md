# src/Xuji.Core/DeskOptions.cs

- DeskOptions · class · L6-L14 — internal sealed record DeskOptions(int Accent=0,int Spacing=0,bool Opaque=false,bool Focus=false,
- Pins · variable · L10-L10 — internal string[] Pins=>Pinned.Split('|',StringSplitOptions.RemoveEmptyEntries);
- Valid · variable · L11-L13 — internal bool Valid=>Accent is >=0 and <5&&Spacing is >=0 and <3&&
- Store · class · L15-L33 — public sealed partial class Store
- DeskLayout · method · L16-L24 — internal DeskOptions DeskLayout()
- SaveDeskLayout · method · L25-L32 — internal void SaveDeskLayout(DeskOptions value)
