# tests/BangumiSynopsisCheck/EpisodeRecovery.cs

- EpisodeRecovery · class · L7-L140 — static class EpisodeRecovery
- NoTranslation · method · L10-L10 — static Task<string> NoTranslation(string _,CancellationToken ct)=>throw new Exception("不应重调翻译");
- Row · method · L11-L11 — static object Row(string desc=Zh,int ep=5,int id=1738539)=>new{subject_id=554779,type=0,sort=ep+12,ep,id,desc};
- Page · method · L12-L14 — static HttpResponseMessage Page(params object[] rows)=>new(HttpStatusCode.OK)
- Endpoint · class · L15-L22 — sealed class Endpoint(Func<int,HttpResponseMessage> answer):HttpMessageHandler
- SendAsync · method · L17-L21 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
- Fetch · method · L23-L27 — static async Task<string> Fetch(Func<int,HttpResponseMessage> answer,int ep=5,int subject=554779,
- Blocked · method · L28-L31 — static async Task<EpisodeSynopsisException> Blocked(Func<Task<string>> lookup)
- Verify · method · L32-L47 — internal static async Task Verify(Action<bool,string> check)
- Cache · method · L48-L113 — static async Task Cache(Action<bool,string> check)
- Rejections · method · L114-L139 — static async Task Rejections(Action<bool,string> check)
