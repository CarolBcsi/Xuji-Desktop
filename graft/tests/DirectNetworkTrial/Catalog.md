# tests/DirectNetworkTrial/Catalog.cs

- DirectTrial · class · L6-L145 — static partial class DirectTrial
- Label · method · L12-L12 — static string Label(SourceProvider p)=>p.Id=="FSDM"?"番薯":p.Name=="xfdmnext"?"稀饭":p.Name;
- Row · class · L13-L26 — sealed class Row(SourceProvider p)
- Set · method · L16-L25 — public void Set(string status,string? search=null,string? detail=null,string? play=null,bool done=false)
- Safe · method · L27-L27 — static string Safe(string text)=>text.Contains("://")||text.Length>300?"未确认":text.Replace('\r',' ').Replace('\n',' ');
- ReadShared · method · L28-L32 — static string ReadShared(string path)
- Summary · method · L33-L44 — static string Summary()
- Save · method · L45-L51 — static void Save()
- DryRun · method · L52-L59 — static async Task<int> DryRun()
- Collect · method · L60-L79 — static async Task Collect(bool dry,CancellationToken ct)
- OnNetwork · method · L80-L80 — static bool OnNetwork(){var now=State();return proxy?(now.Internet&&(now.Proxy||now.Tunnel)):now.Ready;}
- One · method · L81-L144 — static async Task One(SourceProvider p,string show,bool dry,CancellationToken ct)
