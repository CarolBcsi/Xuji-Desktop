# tests/CreatorPrefetchCheck/Program.cs

- Fixture · class · L154-L230 — sealed class Fixture:HttpMessageHandler
- Dispose · method · L160-L160 — protected override void Dispose(bool disposing){if(disposing)Disposals++;base.Dispose(disposing);}
- Reset · method · L162-L162 — internal void Reset(){Identities=Lists=Writes=Sections=0;Members.Clear();Archives.Clear();}
- Bv · method · L163-L163 — internal static string Bv(long aid)=>$"BV{aid:D10}";
- Title · method · L164-L164 — internal static string Title(long aid)=>$"回归第 {aid} 话";
- Post · method · L165-L165 — internal static NativePost Post(long aid)=>new(99,aid>=200?72:71,(int)aid,Title(aid),"",aid,Bv(aid),"已受理",DateTimeOffset.UtcNow);
- Archive · method · L166-L166 — static object Archive(long aid)=>new{aid,bvid=Bv(aid),mid=99,title=Title(aid),state=-30,state_desc="审核中",desc="基线简介",tid=27};
- Season · method · L167-L167 — object Season(long id)=>new{id,title=Mode=="renamed"?"不同合集":$"合集{id}",mid=Mode=="member-owner"?(int?)null:99,state=0,epCount=Active&&id==71?2:1};
- Group · method · L168-L176 — object Group(Uri uri)
- Reply · method · L177-L177 — static HttpResponseMessage Reply(object body)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body))};
- SendAsync · method · L178-L229 — protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
