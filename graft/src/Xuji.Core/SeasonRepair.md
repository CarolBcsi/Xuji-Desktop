# src/Xuji.Core/SeasonRepair.cs

- SeasonRepairMedia · class · L8-L29 — public sealed record SeasonRepairMedia(string Show,int Season,int Episode,int Width,int Height,byte[] Frames,string Hash)
- VerifiedJpeg · variable · L9-L9 — internal (string Show,int Season,int Episode,string Digest)? VerifiedJpeg{get;init;}
- Valid · variable · L10-L15 — public bool Valid => VerifiedJpeg is {} proof
- Cover · method · L16-L28 — internal byte[] Cover()
- SeasonMatch · class · L31-L31 — public sealed record SeasonMatch(string Id,string Site,string Show,int Season,string Title);
- SeasonRepairInput · class · L32-L34 — public sealed record SeasonRepairInput(CollectionSnapshot Snapshot,string Site,string[] Aliases,Permissions Permission,
- SeasonRepairDecision · class · L35-L35 — public sealed record SeasonRepairDecision(bool Allowed,string Reason,string Target,string Title,bool Create,long[] PublicOrder);
- SeasonRepairResult · class · L36-L36 — public sealed record SeasonRepairResult(string Id,string Title,byte[] Cover,long[] Members,bool Changed);
- SeasonRepair · class · L38-L81 — public static class SeasonRepair
- Norm · method · L39-L39 — static string Norm(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c))).ToLowerInvariant();
- Numeric · method · L40-L40 — static bool Numeric(string value)=>value.Length>0&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&long.TryParse(value,out _);
- Evaluate · method · L42-L69 — public static SeasonRepairDecision Evaluate(SeasonRepairInput x,DateTimeOffset now)
- DreamFixture · method · L71-L80 — public static SeasonRepairInput DreamFixture(DateTimeOffset now)
- Store · class · L83-L133 — public sealed partial class Store
- ApplySeasonRepair · method · L86-L132 — public SeasonRepairResult ApplySeasonRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread)
