# tests/AniChPolicyCheck/Program.cs

- Notes · class · L238-L241 — sealed class Notes:IProgress<string>
- Messages · variable · L239-L239 — public List<string> Messages {get;}=[];
- Report · method · L240-L240 — public void Report(string value)=>Messages.Add(value);
- TimingFixture · class · L242-L256 — sealed class TimingFixture(List<string> trace):HttpMessageHandler
- SendAsync · method · L243-L255 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
- Fake · class · L258-L268 — sealed class Fake(Action change,bool mp4=false):HttpMessageHandler
- SendAsync · method · L260-L267 — protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
