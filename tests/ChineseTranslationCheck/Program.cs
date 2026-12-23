using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xuji.Core;
using Service=Xuji.Core.ChineseMachineTranslation.Service;

const string ja="春になると、主人公は幼なじみと一緒に海辺の学校へ通い始める。";
const string en="In spring, two friends start a new life in a small town by the sea.";
const string zh="春天到来时，两位青梅竹马一起去海边的学校上学。";
int tests=0;
void Check(bool valid,string name){
    if(!valid)throw new Exception(name);
    Console.WriteLine("PASS "+name);
    tests++;
}
static HttpResponseMessage Answer(string text,int status=200,bool quota=false)=>new(HttpStatusCode.OK){
    Content=JsonContent.Create(new{responseStatus=status,quotaFinished=quota,responseData=new{translatedText=text}})
};
static string Plot(HttpRequestMessage r,string lang){
    var uri=r.RequestUri!;
    var prefix="?langpair="+lang+"|zh-CN&mt=1&q=";
    var query=Uri.UnescapeDataString(uri.Query);
    if(uri.GetLeftPart(UriPartial.Path)!="https://api.mymemory.translated.net/get"||r.Method!=HttpMethod.Get||
        r.Headers.Authorization!=null||r.Headers.Contains("Cookie")||r.Content!=null||!query.StartsWith(prefix,StringComparison.Ordinal))
        throw new Exception("非预期的匿名请求");
    return query[prefix.Length..];
}
Check(ChineseMachineTranslation.IsChinese("第 2 话 TV 动画")&&ChineseMachineTranslation.IsChinese("二")&&
    ChineseMachineTranslation.IsChinese("故乡的花开了🌸")&&!ChineseMachineTranslation.IsChinese("破损\ud800")&&
    !ChineseMachineTranslation.IsChinese("The Chinese title is 星空")&&!ChineseMachineTranslation.IsChinese(ja)&&
    !ChineseMachineTranslation.IsChinese("你好�")&&!ChineseMachineTranslation.IsChinese("没有中文。あ"),"中文字幕与伪中文识别");
using(var h=new Handler((_,_)=>throw new Exception("不应联网")))
using(var http=new HttpClient(h)){
    var api=new Service(http);
    Check(await api.TranslateAsync("  兩位朋友一起去上學。  ",default)=="两位朋友一起去上学。","中文本机保留，繁体转简体");
    foreach(string bad in new[]{ja+" https://example.invalid/?id=31",ja+" SESSDATA=sample",ja+" name@example.invalid",
        ja+" C:\\Account\\file.mp4",ja+" token:sample",ja+" <div>",ja+" @user",ja+"�","",new string('あ',64001)})
        if(await api.TranslateAsync(bad,default)!="")throw new Exception("误发非简介");
    Check(h.Count==0,"链接、账号、路径、乱码、空白和超长文本不联网");
    using var cancelled=new CancellationTokenSource();
    cancelled.Cancel();
    try{await api.TranslateAsync(ja,cancelled.Token);throw new Exception("忽略取消");}
    catch(OperationCanceledException){Check(h.Count==0,"预先取消不请求");}
}
using(var h=new Handler(async(r,ct)=>{
    if(Plot(r,"ja")!=ja)throw new Exception("额外提交数据");
    await Task.Delay(35,ct);
    return Answer("春天到來時，兩位青梅竹馬一起去海邊的學校上學。");
}))
using(var http=new HttpClient(h)){
    var api=new Service(http);
    var replies=await Task.WhenAll(Enumerable.Range(0,16).Select(_=>api.TranslateAsync(ja,default)));
    Check(replies.All(x=>x==zh)&&h.Count==1,"16 个同时请求共用一次日译中，结果为简体");
    Check(await api.TranslateAsync(ja,default)==zh&&h.Count==1,"命中已核验译文缓存");
}
using(var h=new Handler((r,_)=>Task.FromResult(Plot(r,"en")==en?Answer(zh):throw new Exception("英文参数"))))
using(var http=new HttpClient(h))
    Check(await new Service(http).TranslateAsync(en,default)==zh&&h.Count==1,"英文请求只包含公开正文和语言参数");
var segments=new List<string>();
using(var h=new Handler((r,_)=>{
    string text=Plot(r,"ja");
    segments.Add(text);
    return Task.FromResult(Answer(new string('春',text.Length/2)));
}))
using(var http=new HttpClient(h)){
    string original=string.Concat(Enumerable.Repeat(ja+"🌸",22));
    Check((await new Service(http).TranslateAsync(original,default)).Length>200&&segments.Count>1&&
        segments.All(x=>Encoding.UTF8.GetByteCount(x)<=500)&&string.Concat(segments)==original,
        "长简介按 UTF-8 上限分段且原文不丢字");
}
int calls=0;
using(var h=new Handler((_,_)=>Task.FromResult(++calls==1?Answer(new string('春',128)):Answer(ja))))
using(var http=new HttpClient(h))
    Check(await new Service(http).TranslateAsync(new string('あ',340),default)==""&&calls==2,"后段返回日文拒绝整段，不提交半条简介");
foreach(var text in new[]{ja,en,"原文照抄 "+ja,zh+"�","译文锟斤拷","翻译额度已用尽，请稍后再试。",
    "请前往 &lt;div&gt; 网站查看。","这是测试译文，请点击链接。","MYMEMORY WARNING 中文","甲"}){
    using var http=new HttpClient(new Handler((_,_)=>Task.FromResult(Answer(text))));
    if(await new Service(http).TranslateAsync(ja,default)!="")throw new Exception("伪成功正文");
}
Check(true,"拒绝照抄、残留假名、异常字符、广告、配额提示和过短文本");
foreach(int mode in new[]{0,1,2,3}){
    using var h=new Handler((_,_)=>Task.FromResult(mode==0?new HttpResponseMessage(HttpStatusCode.TooManyRequests):
        mode==1?Answer(zh,429):mode==2?Answer(zh,quota:true):Answer("MYMEMORY WARNING: DAILY LIMIT")));
    using var http=new HttpClient(h);
    var api=new Service(http);
    Check(await api.TranslateAsync(ja,default)==""&&await api.TranslateAsync(en,default)==""&&h.Count==1,
        "限流暂停后续请求 "+mode);
}
using(var h=new Handler(async(_,ct)=>{
    await Task.Delay(60,ct);
    return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{")};
}))
using(var http=new HttpClient(h)){
    var api=new Service(http);
    var replies=await Task.WhenAll(Enumerable.Range(0,10).Select(_=>api.TranslateAsync(en,default)));
    Check(replies.All(x=>x=="")&&h.Count==1,"无效响应也只发一次，不将异常文本写入简介");
}
using(var h=new Handler(async(_,ct)=>{
    await Task.Delay(140,ct);
    return Answer(zh);
}))
using(var http=new HttpClient(h)){
    var api=new Service(http);
    var leader=api.TranslateAsync(ja,default);
    using var stop=new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
    try{await api.TranslateAsync(ja,stop.Token);throw new Exception("排队时忽略取消");}
    catch(OperationCanceledException){Check(await leader==zh&&h.Count==1,"取消一个等待者不影响原请求");}
}
using(var h=new Handler(async(_,ct)=>{
    await Task.Delay(1500,ct);
    return Answer(zh);
}))
using(var http=new HttpClient(h){Timeout=TimeSpan.FromMilliseconds(50)})
    Check(await new Service(http).TranslateAsync(en,default)==""&&h.Count==1,"服务超时安全返回空值");
using(var h=new Handler((r,_)=>Task.FromResult(Answer(zh))))
using(var http=new HttpClient(h)){
    var api=new Service(http);
    for(int i=0;i<129;i++)await api.TranslateAsync(ja+i,default);
    Check(await api.TranslateAsync(ja+"0",default)==zh&&h.Count==130,"成功缓存最多 128 条");
}
using(var h=new Handler(async(_,ct)=>{await Task.Delay(TimeSpan.FromSeconds(15),ct);return Answer(zh);}))
using(var http=new HttpClient(h)){
    using var stop=new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
    try{await new Service(http).TranslateAsync(ja,stop.Token);throw new Exception("未传递取消");}
    catch(OperationCanceledException){Check(h.Count==1,"已发请求接受调用方取消");}
}
using(var h=new Handler(async(r,ct)=>{
    using var doc=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
    var obj=doc.RootElement;
    if(r.Method!=HttpMethod.Post||r.RequestUri!.AbsoluteUri!="http://127.0.0.1:5000/translate"||
       obj.EnumerateObject().Count()!=4||obj.GetProperty("q").GetString()!=ja||obj.GetProperty("source").GetString()!="ja"||
       obj.GetProperty("target").GetString()!="zh"||obj.GetProperty("format").GetString()!="text")
        throw new Exception("错误的 LibreTranslate 请求");
    return new(HttpStatusCode.OK){Content=JsonContent.Create(new{translatedText=zh})};
}))
using(var http=new HttpClient(h)){
    foreach(string url in new[]{"http://external.invalid/translate","https://example.invalid/translate?k=x","https://example.invalid/typo"})
        if(await new Service(http,url).TranslateAsync(ja,default)!="")throw new Exception("错误配置被采纳");
    Check(h.Count==0,"无效自有配置阻止发送");
    Check(await new Service(http,"http://127.0.0.1:5000/translate").TranslateAsync(ja,default)==zh&&h.Count==1,
        "显式配置使用本地 LibreTranslate，正文无账号信息");
}
await TranslationRoutes.Verify(Check);
Console.WriteLine($"共通过 {tests} 项");

sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler {
    internal int Count;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        Interlocked.Increment(ref Count);
        return send(request,ct);
    }
}
