# src/Xuji.Core/EditionTags.cs

- EditionMark · class · L7-L7 — public sealed record EditionMark(string Language,bool Extra,string Reason);
- EditionTags · class · L10-L78 — public static class EditionTags
- ForAttachment · method · L13-L25 — internal static EditionMark ForAttachment(string title,string label,string url)
- Prepare · method · L37-L49 — static string? Prepare(string text)
- Language · method · L51-L54 — static int Language(string value)
- Classify · method · L56-L77 — public static EditionMark Classify(string title,string line)
