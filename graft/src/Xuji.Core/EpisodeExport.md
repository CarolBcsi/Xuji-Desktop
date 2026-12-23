# src/Xuji.Core/EpisodeExport.cs

- EpisodeExport · class · L6-L84 — public static class EpisodeExport
- Destination · method · L9-L32 — static string Destination(string destination)
- TextCell · method · L34-L42 — static string TextCell(string value)
- Number · method · L43-L43 — static string Number(long? value)=>value?.ToString(CultureInfo.InvariantCulture)??"";
- Line · method · L44-L53 — static string Line(EpisodeCell row,string prefix,string suffix)
- Write · method · L55-L83 — public static void Write(string destination,string site,string id,int season,string status,DateTimeOffset captured,
