# src/Xuji.Core/ShelfFiles.cs

- ShelfFiles · class · L7-L108 — public static class ShelfFiles
- Component · method · L15-L22 — static void Component(string name)
- Folder · method · L24-L49 — public static string Folder(string path)
- FilePath · method · L51-L63 — static string FilePath(string folder,string name,string extension,bool allowMissing)
- Manifest · method · L66-L66 — internal static string Manifest(string folder,string name)=>FilePath(folder,name,".json",false);
- Sample · method · L67-L67 — public static string Sample(string folder,string name)=>FilePath(folder,name,".mp4",true);
- Programme · method · L68-L69 — internal static string Programme(string folder,string name)=>FilePath(folder,name,
- SearchFile · method · L71-L75 — internal static string SearchFile(string folder,string name)
- ReadSearch · method · L76-L76 — public static string ReadSearch(string folder,string name,CancellationToken token=default)=>ReadText(folder,name,true,token);
- ReadSnapshot · method · L77-L77 — public static string ReadSnapshot(string folder,string name,CancellationToken token=default)=>ReadText(folder,name,false,token);
- ReadText · method · L78-L107 — static string ReadText(string folder,string name,bool search,CancellationToken token)
