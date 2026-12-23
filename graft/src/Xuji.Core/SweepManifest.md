# src/Xuji.Core/SweepManifest.cs

- SweepInput · class · L8-L8 — public sealed record SweepInput(string Provider,string Search,string Detail,string Line,int Offset);
- SweepManifest · class · L12-L94 — public sealed record SweepManifest(int Format,int Subject,int Season,SweepInput[] Inputs)
- Label · method · L22-L28 — static string Label(string value,int max)
- Leaf · method · L29-L41 — static string Leaf(string value,bool json=false)
- Checked · method · L42-L58 — SweepManifest Checked(string name,CancellationToken token)
- Validate · method · L59-L59 — public void Validate(string name)=>Checked(name,default);
- Read · method · L60-L71 — public static SweepManifest Read(string file,CancellationToken token=default)
- SaveNew · method · L72-L93 — public void SaveNew(string file)
