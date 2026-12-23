# tests/SeasonTrial/Preview.cs

- Trial · class · L6-L50 — internal static partial class Trial
- PreviewRecord · class · L7-L8 — sealed record PreviewRecord(int Subject,int Episode,string Digest,string Title,string Caption,string Description,
- PreviewFile · method · L9-L9 — static string PreviewFile(string folder,int episode)=>Path.Combine(folder,$"preview-E{episode}.json");
- Preview · method · L10-L49 — static async Task Preview(string folder,string path,int subject,long uid,string ffmpeg,CreatorDirectory previous,CancellationToken ct)
