# src/Xuji.Desktop/CreatorManagerAccess.cs

- ManagerAccess · enum · L11-L11 — internal enum ManagerAccess { Unknown, NeedsLogin, WrongAccount, Confirmed }
- ArchiveRemovalWindow · class · L13-L163 — internal sealed partial class ArchiveRemovalWindow
- ManagerUrl · method · L14-L15 — internal static bool ManagerUrl(Uri? url)=>url is {IsAbsoluteUri:true,Scheme:"https",IsDefaultPort:true,UserInfo:""}
- IsManager · method · L16-L16 — internal static bool IsManager(Uri? url)=>ManagerUrl(url)&&url!.GetLeftPart(UriPartial.Path)==Page;
- ManagerResult · method · L17-L20 — internal static ManagerAccess ManagerResult(string? result)=>result switch
- ManagerNotice · method · L21-L26 — internal static string ManagerNotice(ManagerAccess state)=>state switch
- ManagerFolder · method · L27-L27 — static string ManagerFolder(long uid)=>Path.Combine(SavedRoot,uid.ToString(CultureInfo.InvariantCulture));
- SaveManagerCheck · method · L30-L39 — internal static void SaveManagerCheck(long uid,ManagerAccess result,bool persistent)
- ManagerProbeScript · method · L43-L64 — internal static string ManagerProbeScript(long uid,string key)
- ManagerVerifier · class · L67-L130 — sealed class ManagerVerifier(WebView2 view,long uid,bool persistent,Func<bool> alive,Action<ManagerAccess> report)
- Verified · variable · L71-L71 — public bool Verified {get;private set;}
- Attach · method · L72-L93 — public void Attach()
- Invalidate · method · L95-L97 — void Invalidate()
- CheckAsync · method · L99-L129 — public async Task CheckAsync(bool explicitCheck)
- LoginManagerAsync · method · L132-L162 — internal static async Task<bool> LoginManagerAsync(CreatorWorkspace owner,long uid,CancellationToken ct)
