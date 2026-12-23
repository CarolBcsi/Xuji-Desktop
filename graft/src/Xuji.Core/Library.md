# src/Xuji.Core/Library.cs

- PermissionResult · class · L6-L6 — public sealed record PermissionResult(string Id,bool Success,string Message);
- Store · class · L7-L111 — public sealed partial class Store
- InitLibrary · method · L8-L12 — void InitLibrary() => Exec("""
- AliasNames · method · L14-L20 — public static string[] AliasNames(string json,string property="aliases")
- CleanName · method · L21-L25 — static string CleanName(string name)
- UpsertLibraryShow · method · L26-L57 — public void UpsertLibraryShow(string id,string site,string local,string[] aliases,string season)
- LibraryFlags · method · L58-L65 — public Dictionary<string,(bool Removed,bool Full)> LibraryFlags()
- IsShowRemoved · method · L66-L66 — public bool IsShowRemoved(string id)=>LibraryFlags().GetValueOrDefault(id).Removed;
- FullCompletion · method · L67-L67 — public bool FullCompletion(string id)=>LibraryFlags().GetValueOrDefault(id).Full;
- SetFullCompletion · method · L68-L76 — public void SetFullCompletion(string id,bool value)
- RemoveLibraryShow · method · L77-L77 — public void RemoveLibraryShow(string id)=>SetRemoved(id,true);
- RestoreLibraryShow · method · L78-L78 — public void RestoreLibraryShow(string id)=>SetRemoved(id,false);
- SetRemoved · method · L79-L90 — void SetRemoved(string id,bool removed)
- BatchPermission · method · L91-L100 — public List<PermissionResult> BatchPermission(IEnumerable<string> ids,string key,bool value)
- PlanFull · method · L101-L111 — public IReadOnlyList<CompletionItem> PlanFull(string id,int? trustedLatest,IEnumerable<int> available,IEnumerable<int> local,int? season=null)
- CompletionItem · class · L112-L112 — public sealed record CompletionItem(int Episode,string Action);
