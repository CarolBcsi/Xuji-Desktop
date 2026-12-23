# src/Xuji.Core/CreatorTitles.cs

- TitlePlan · class · L7-L7 — public sealed record TitlePlan(string Collection,string Show,string Template);
- TitlePrior · class · L8-L8 — public sealed record TitlePrior(string Collection,string Show,int Episode,string Title);
- TitleSuggestion · class · L9-L9 — public sealed record TitleSuggestion(string Title,string Basis,bool Duplicate);
- CreatorTitles · class · L11-L97 — public static class CreatorTitles
- DefaultTags · method · L12-L16 — public static string DefaultTags(string show)
- Suggest · method · L22-L60 — public static TitleSuggestion Suggest(string collection,string show,int episode,TitlePlan[] plans,TitlePrior[] history)
- DefaultTemplate · method · L61-L61 — static string DefaultTemplate(string show)=>$"第§N§话【{show}】【简中字幕】";
- FirstTitle · method · L62-L66 — internal static string FirstTitle(string show,int episode)
- FormatTitle · method · L67-L77 — static string FormatTitle(string template,int episode)
- ParseNumber · method · L80-L96 — static int ParseNumber(string text)
