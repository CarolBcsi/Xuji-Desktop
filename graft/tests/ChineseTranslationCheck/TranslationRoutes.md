# tests/ChineseTranslationCheck/TranslationRoutes.cs

- TranslationRoutes · class · L7-L119 — static class TranslationRoutes
- NoFallback · method · L13-L13 — static Task<string> NoFallback(string _,CancellationToken __)=>throw new Exception("意外调用公共服务");
- AzureAnswer · method · L14-L17 — static HttpResponseMessage AzureAnswer(string text,string to="zh-Hans")=>new(HttpStatusCode.OK)
- Verify · method · L19-L118 — internal static async Task Verify(Action<bool,string> check)
