using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xuji.Core;
using Service=Xuji.Core.ChineseMachineTranslation.Service;

static class TranslationRoutes {
    const string Ja="新学期が始まり、二人は海辺の学校に通い始める。";
    const string Ko="새 학기가 시작되자 두 친구는 바닷가 학교에 다니기 시작한다.";
    const string Fr="Au printemps, deux amis se retrouvent dans une petite ville.";
    const string Zh="新学期开始了，两位朋友一起去海边的学校上学。";
    const string Notice="无Key调用仅供测试随时失效";
    static Task<string> NoFallback(string _,CancellationToken __)=>throw new Exception("意外调用公共服务");
    static HttpResponseMessage AzureAnswer(string text,string to="zh-Hans")=>new(HttpStatusCode.OK){
        Content=JsonContent.Create(new[]{new{detectedLanguage=new{language="ko",score=1},
            translations=new[]{new{text,to}}}})
    };

    internal static async Task Verify(Action<bool,string> check){
        using(var transport=ChineseMachineTranslation.Transport())
            check(!transport.AllowAutoRedirect&&!transport.UseCookies&&!transport.UseDefaultCredentials,
                "正式 HTTP 传输关闭重定向、Cookie 和默认凭据");
        foreach(string invalid in new[]{Notice,"无 ＫＥＹ 调用，仅供测试，随时失效","無Key調用僅供測試隨時失效",
            "译文仅供参考，接口仅供测试。",Zh+" 请先申请 API Key",Zh+" This is an untranslated sentence."})
            if(ChineseMachineTranslation.IsChinese(invalid))throw new Exception("误收接口提示或残留原文");
        check(!ChineseMachineTranslation.Accepts(Notice)&&!ChineseMachineTranslation.Accepts("ＳＥＳＳＤＡＴＡ＝示例")
            &&!ChineseMachineTranslation.Accepts(Ja+" https：//example.invalid")&&ChineseMachineTranslation.Accepts(Ja),
            "拦截第三方调用提示、全角账号标识和外链");

        // A per-run random marker only. No environment or account is consulted.
        var marker=Guid.NewGuid().ToString("N");
        const string keyHeader="Ocp-Apim-Subscription-Key",regionHeader="Ocp-Apim-Subscription-Region";
        foreach(string? region in new string?[]{null,"eastasia"}){
            using var fake=new Handler(async(r,ct)=>{
                if(r.Method!=HttpMethod.Post||
                    r.RequestUri!.AbsoluteUri!="https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hans"||
                    r.Headers.GetValues(keyHeader).Single()!=marker||r.Headers.Contains("Cookie")||r.Headers.Authorization!=null||
                    (region==null?r.Headers.Contains(regionHeader):r.Headers.GetValues(regionHeader).Single()!=region))
                    throw new Exception("不符合 Azure 文本翻译请求规范");
                using var json=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
                var body=json.RootElement;
                if(body.GetArrayLength()!=1||body[0].EnumerateObject().Count()!=1||body[0].GetProperty("Text").GetString()!=Ko)
                    throw new Exception("Azure 请求体包含非正文内容");
                return AzureAnswer(Zh);
            });
            using var http=new HttpClient(fake);
            var service=new Service(http,azureKey:marker,azureRegion:region,primary:NoFallback);
            check(service.HasConfiguredService&&await service.TranslateAsync(Ko,default)==Zh&&fake.Count==1&&
                !http.DefaultRequestHeaders.Contains(keyHeader)&&!http.DefaultRequestHeaders.Contains(regionHeader),
                region==null?"Azure 全局资源，正文自动检测语言，密钥仅属于单次请求":"Azure 区域资源，区域仅通过请求头传递");
        }
        using(var fake=new Handler((_,_)=>throw new Exception("错误配置触发请求")))
        using(var http=new HttpClient(fake)){
            foreach(var service in new[]{
                new Service(http,azureRegion:"eastasia",primary:NoFallback),
                new Service(http,azureKey:"\r\n"+marker,primary:NoFallback),
                new Service(http,azureKey:marker,azureRegion:"invalid/region",primary:NoFallback),
                new Service(http,"http://example.invalid/translate",marker,primary:NoFallback)})
                if(!service.HasConfiguredService||await service.TranslateAsync(Fr,default)!="")throw new Exception("错误配置回退");
            check(fake.Count==0,"错误显式配置独享，拒绝降级到其他服务");
        }
        using(var fake=new Handler(async(r,ct)=>{
            if(r.RequestUri!.Host!="example.invalid"||r.Headers.Contains(keyHeader)||r.Headers.Contains(regionHeader))
                throw new Exception("LibreTranslate 收到其他服务信息");
            using var obj=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(ct));
            if(obj.RootElement.GetProperty("source").GetString()!="auto")throw new Exception("未启用自动检测");
            return new(HttpStatusCode.OK){Content=JsonContent.Create(new{translatedText=Zh})};
        }))
        using(var http=new HttpClient(fake)){
            var service=new Service(http,"https://example.invalid/translate",marker,"eastasia",NoFallback);
            check(await service.TranslateAsync(Fr,default)==Zh&&fake.Count==1,"同时配置时仅用 LibreTranslate，自动识别法文");
        }
        foreach(var response in new[]{
            new HttpResponseMessage(HttpStatusCode.TemporaryRedirect){Headers={Location=new Uri("https://example.invalid/")}},
            new HttpResponseMessage(HttpStatusCode.Unauthorized),AzureAnswer(Notice),AzureAnswer(Fr),AzureAnswer(Zh,"fr"),
            AzureAnswer(Zh+marker),new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new[]{new{translations=Array.Empty<int>()}})}}){
            using var fake=new Handler((_,_)=>Task.FromResult(response));
            using var http=new HttpClient(fake);
            if(await new Service(http,azureKey:marker,primary:NoFallback).TranslateAsync(Fr,default)!=""||fake.Count!=1)
                throw new Exception("错误响应被接受或降级");
        }
        check(true,"Azure 拒绝跳转、认证失败、错语种、密钥回显、照抄和空译文");

        using(var fake=new Handler((_,_)=>throw new Exception("意外请求后备翻译")))
        using(var http=new HttpClient(fake)){
            int calls=0;
            string plot=string.Concat(Enumerable.Repeat(Ja,19));
            string answer=string.Concat(Enumerable.Repeat(Zh,19));
            var api=new Service(http,primary:(source,_)=>{
                if(source!=plot)throw new Exception("优先服务没有收到完整简介");
                calls++;
                return Task.FromResult(answer);
            });
            check(!api.HasConfiguredService&&await api.TranslateAsync(plot,default)==answer&&
                await api.TranslateAsync(plot,default)==answer&&calls==1&&fake.Count==0,"未配置时先完整翻译，成功后复用缓存");
        }
        foreach(var (lang,source) in new[]{("ko",Ko),("fr",Fr),("es","Dos amigos vuelven a casa con sus familias."),
            ("de","Zwei Freunde ziehen in eine kleine Stadt."),("it","Due amici iniziano la scuola."),
            ("ru","Два друга отправляются в новую школу."),("el","Δύο φίλοι ταξιδεύουν στην ακτή.")}){
            using var fake=new Handler((r,_)=>{
                if(r.RequestUri!.Host!="api.mymemory.translated.net"||
                    !Uri.UnescapeDataString(r.RequestUri.Query).Contains("langpair="+lang+"|zh-CN"))
                    throw new Exception("错误的后备语言 "+lang);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){
                    Content=JsonContent.Create(new{responseStatus=200,responseData=new{translatedText=Zh}})});
            });
            using var http=new HttpClient(fake);
            int calls=0;
            var api=new Service(http,primary:(s,_)=>{
                if(s!=source)throw new Exception("被截断");
                calls++;
                return Task.FromResult(lang=="ko"?Notice:"");
            });
            if(ChineseMachineTranslation.IsChinese(source)||await api.TranslateAsync(source,default)!=Zh||calls!=1||fake.Count!=1)
                throw new Exception("外文回退未生效 "+lang);
        }
        check(true,"韩、法、西、德、意、俄、希腊语先自动识别，优先接口无效后走对应语言");
    }
}
