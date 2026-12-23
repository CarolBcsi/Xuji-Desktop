# src/Xuji.Desktop/WorkspaceMcpNavigation.cs

- MainWindow · class · L7-L143 — public partial class MainWindow
- HandleDesktopNavigation · method · L13-L21 — internal CreatorReply HandleDesktopNavigation(CreatorControlRequest request)
- HandleDesktopNavigationCore · method · L22-L46 — CreatorReply HandleDesktopNavigationCore(CreatorControlRequest request)
- ObserveDesktopNavigation · method · L48-L54 — void ObserveDesktopNavigation()
- DesktopPagesSnapshot · method · L56-L59 — object DesktopPagesSnapshot()=>new
- DesktopPageReply · method · L60-L60 — CreatorReply DesktopPageReply(string state,string message)=>new(true,state,message,Snapshot:DesktopPagesSnapshot());
- InvalidDesktopArguments · method · L61-L61 — static CreatorReply InvalidDesktopArguments()=>new(false,"invalid","本机导航参数无效。");
- DesktopFields · method · L63-L70 — static bool DesktopFields(JsonElement arguments,string[] allowed,out Dictionary<string,JsonElement> fields)
- DesktopText · method · L71-L76 — static bool DesktopText(Dictionary<string,JsonElement> fields,string key,out string value)
- DesktopInteger · method · L77-L78 — static bool DesktopInteger(JsonElement field,int minimum,int maximum,out int value)=>
- DesktopPreferencesVersion · method · L80-L85 — string DesktopPreferencesVersion()
- DesktopPreferencesSnapshot · method · L86-L92 — object DesktopPreferencesSnapshot()=>new
- DesktopPreferencesReply · method · L93-L93 — CreatorReply DesktopPreferencesReply(string state,string message)=>new(true,state,message,Snapshot:DesktopPreferencesSnapshot());
- SetDesktopPreferences · method · L95-L142 — CreatorReply SetDesktopPreferences(JsonElement arguments)
