using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Input is a public plot from Bangumi. Never borrow a creator or media-site client.
internal static class ChineseMachineTranslation {
    static readonly Lazy<Service> Public=new(()=>{
        var http=new HttpClient(Transport()){Timeout=TimeSpan.FromSeconds(5),MaxResponseContentBufferSize=65536};
        var libre=Environment.GetEnvironmentVariable("XUJI_LIBRETRANSLATE_URL");
        if(!string.IsNullOrEmpty(libre))return new Service(http,libre);
        return new Service(http,azureKey:Environment.GetEnvironmentVariable("XUJI_TRANSLATOR_KEY"),
            azureRegion:Environment.GetEnvironmentVariable("XUJI_TRANSLATOR_REGION"),primary:WebPlotTranslation.RequestAsync);
    });
    internal static HttpClientHandler Transport()=>new(){AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false};
    internal static bool HasConfiguredService=>Public.Value.HasConfiguredService;

    const RegexOptions Options=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking;
    static readonly Regex Unsafe=new(
        @"https?[:：]|www\.|[<>@\\]|(?:cookie|bearer|token|sessdata|password|authorization|bili_jct|密码|账号|密钥)\s*[:=： ]|[0-9]{11,}|添加微信|点击链接|博彩|賭博|赌博|充值|扫码|邀请码",Options);
    static readonly Regex Invalid=new(
        @"[\ufffd\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069\ue000-\uf8ff]|锟斤拷|ï»¿|Ã.|â€|MYMEMORY|RATE LIMIT|QUOTA EXCEEDED|TOO MANY REQUESTS|翻译(?:失败|额度|限额|服务异常)|(?:请求|访问)(?:频繁|过多)|(?:超出|超过|用尽).{0,10}(?:限额|配额|额度)|服务暂不可用",Options);
    static readonly Regex Notice=new(
        @"[\u200b\u2028\u2060\ufeff]|(?:无|無|未提供|不带|未携带|未携帶|免费|免費)\s*(?:api[\s_-]*)?key\s*(?:调用|調用|模式|服务|服務)|(?:接口|调用|調用|翻译|翻譯|服务|服務|api).{0,12}(?:仅供测试|僅供測試|随时失效|隨時失效)|(?:仅供测试|僅供測試).{0,16}(?:随时失效|隨時失效)|(?:请|請)(?:先)?(?:申请|申請|购买|購買|设置|設置|提供)\s*(?:api[\s_-]*)?(?:key|密钥|密鑰)",Options);
    static readonly Regex Japanese=new(@"[\u3040-\u30fa\u30fc-\u30ff\u31f0-\u31ff\uff66-\uff9f]",Options);
    static readonly Regex Korean=new(@"[\u1100-\u11ff\u3130-\u318f\uac00-\ud7af]",Options);
    static readonly Regex English=new(@"[a-z]{2,}(?:[\s,.'\-]+[a-z]+)+",Options);
    static readonly Regex LatinSentence=new(@"\b[a-z]{2,}(?:[ \t]+[a-z]+){3,}\b",Options);
    internal static bool Han(char c)=>c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
    internal static bool Accepts(string? text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>64000)return false;
        try{
            var normalized=text.Normalize(NormalizationForm.FormKC);
            return !Invalid.IsMatch(normalized)&&!Unsafe.IsMatch(normalized)&&!Notice.IsMatch(normalized);
        }catch(ArgumentException){return false;}
    }

    internal static bool IsChinese(string? text){
        if(string.IsNullOrWhiteSpace(text)||text.Length>64000||Japanese.IsMatch(text)||Invalid.IsMatch(text))return false;
        int han=0,latin=0;
        foreach(var rune in text.EnumerateRunes()){
            if(rune.IsBmp&&Han((char)rune.Value)||rune.Value is >=0x20000 and <=0x2ee5f)han++;
            else if(rune.IsAscii&&char.IsAsciiLetter((char)rune.Value))latin++;
            else if(rune==Rune.ReplacementChar||Rune.IsLetter(rune))return false;
        }
        return han>0&&latin<=Math.Max(6,han*2)&&!(latin>han&&English.IsMatch(text))
            &&!(latin>=5&&LatinSentence.IsMatch(text))&&!Notice.IsMatch(text.Normalize(NormalizationForm.FormKC));
    }

    internal static Task<string> TranslateAsync(string text,CancellationToken ct)=>Public.Value.TranslateAsync(text,ct);

    internal sealed class Service(HttpClient http,string? libreUrl=null,string? azureKey=null,string? azureRegion=null,
        Func<string,CancellationToken,Task<string>>? primary=null){
        const int Limit=128;
        readonly object sync=new();
        readonly Dictionary<string,string> cache=new(StringComparer.Ordinal);
        readonly Queue<string> order=[];
        readonly Dictionary<string,Work> pending=new(StringComparer.Ordinal);
        sealed class Work {
            internal readonly SemaphoreSlim Gate=new(1,1);
            internal int Users;
            internal string? Reply;
        }
        long resumeAt;
        // A bad explicit configuration must not send text to another provider.
        internal bool HasConfiguredService=>!string.IsNullOrEmpty(libreUrl)||!string.IsNullOrEmpty(azureKey)||!string.IsNullOrEmpty(azureRegion);
        bool Azure=>string.IsNullOrEmpty(libreUrl)&&HasConfiguredService;
        bool ValidAzure=>azureKey is {Length:>0 and <=512}&&azureKey.All(c=>c is >= '!' and <= '~')
            &&(string.IsNullOrEmpty(azureRegion)||azureRegion.Length<=64&&azureRegion.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'));
        readonly Uri? libre=Uri.TryCreate(libreUrl,UriKind.Absolute,out var endpoint)
            &&(endpoint.Scheme=="https"||endpoint.Scheme=="http"&&endpoint.IsLoopback)
            &&endpoint.UserInfo==""&&endpoint.Query==""&&endpoint.Fragment==""
            &&endpoint.AbsolutePath.EndsWith("/translate",StringComparison.Ordinal)?endpoint:null;

        string Language(string text){
            if(Japanese.IsMatch(text))return "ja";
            if(Korean.IsMatch(text))return "ko";
            // Both Azure and LibreTranslate support automatic language detection.
            if(HasConfiguredService)return text.Any(char.IsLetter)?"auto":"";
            // MyMemory needs an explicit source language.
            if(text.Any(c=>c is >= '\u0370' and <= '\u03ff'))return "el";
            if(text.Any(c=>c is >= '\u0400' and <= '\u04ff'))return text.IndexOfAny(['і','ї','є','ґ','І','Ї','Є','Ґ'])>=0?"uk":"ru";
            if(Regex.IsMatch(text,@"[¿¡ñ]|\b(?:los|las|del|una vez|dos amigos|con sus|en una)\b",Options))return "es";
            if(Regex.IsMatch(text,@"[ãõ]|\b(?:dois|uma|com os|seus|são)\b",Options))return "pt";
            if(Regex.IsMatch(text,@"[ßäöü]|\b(?:ein|eine|der|die|das|zwei|und|sind)\b",Options))return "de";
            if(Regex.IsMatch(text,@"\b(?:il|gli|una|due|nella|della|amici)\b",Options))return "it";
            if(Regex.IsMatch(text,@"[éèêçœ]|\b(?:dans|une|les|deux|des|avec|du|sont)\b",Options))return "fr";
            return English.IsMatch(text)?"en":"";
        }

        internal async Task<string> TranslateAsync(string text,CancellationToken ct){
            ct.ThrowIfCancellationRequested();
            if(!Accepts(text))return "";
            var clean=BangumiSynopsis.Clean(text,BangumiSynopsis.EpisodeLimit);
            if(IsChinese(clean))return SourceMatching.Simplify(clean);
            if(Azure ? !ValidAzure : HasConfiguredService&&libre==null)return "";
            string lang=Language(clean);
            if(lang==""&&(primary==null||!clean.Any(char.IsLetter)))return "";
            Work job;
            lock(sync){
                if(cache.TryGetValue(clean,out var saved))return saved;
                if(!pending.TryGetValue(clean,out job!)){
                    if(pending.Count>=8)return "";
                    pending[clean]=job=new();
                }
                job.Users++;
            }
            using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(8));
            try{
                await job.Gate.WaitAsync(budget.Token).ConfigureAwait(false);
                try{
                    if(job.Reply!=null)return job.Reply;
                    var result=await TranslatePlot(clean,lang,budget.Token).ConfigureAwait(false);
                    budget.Token.ThrowIfCancellationRequested();
                    if(result!="")lock(sync){
                        if(order.Count>=Limit)cache.Remove(order.Dequeue());
                        cache[clean]=result;
                        order.Enqueue(clean);
                    }
                    return job.Reply=result;
                }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return job.Reply="";}
                catch(Exception ex)when(ex is IOException or HttpRequestException or JsonException or KeyNotFoundException
                    or InvalidOperationException or FormatException or OverflowException){
                    ct.ThrowIfCancellationRequested();
                    return job.Reply="";
                }finally{job.Gate.Release();}
            }catch(OperationCanceledException)when(!ct.IsCancellationRequested){return "";}
            finally{
                lock(sync)if(--job.Users==0){
                    pending.Remove(clean);
                    job.Gate.Dispose();
                }
            }
        }

        static bool ValidReply(string? value,string source,string lang)=>
            value is {Length:>0 and <=BangumiSynopsis.EpisodeLimit*2}&&Accepts(value)&&IsChinese(value)
            &&!value.Trim().Equals(source.Trim(),StringComparison.OrdinalIgnoreCase)
            &&value.Count(Han)>=Math.Max(1,source.Length/(lang is "ja" or "ko"?5:10));

        async Task<string> TranslatePlot(string source,string lang,CancellationToken ct){
            if(!HasConfiguredService&&primary!=null){
                var answer=await primary(source,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if(ValidReply(answer,source,lang))
                    return BangumiSynopsis.Clean(SourceMatching.Simplify(answer),BangumiSynopsis.EpisodeLimit);
                if(lang=="")return "";
            }
            var plot=new StringBuilder();
            foreach(var part in Parts(source,HasConfiguredService?8192:500)){
                ct.ThrowIfCancellationRequested();
                if(Interlocked.Read(ref resumeAt)>Environment.TickCount64)return "";
                string value=await Request(part,lang,ct).ConfigureAwait(false);
                if(!ValidReply(value,part,lang))return "";
                plot.Append(value.Trim());
                if(part.EndsWith('\n'))plot.Append('\n');
            }
            var result=BangumiSynopsis.Clean(SourceMatching.Simplify(plot.ToString()),BangumiSynopsis.EpisodeLimit);
            return IsChinese(result)?result:"";
        }

        // MyMemory's q parameter accepts up to 500 UTF-8 bytes, not 500 chars.
        static IEnumerable<string> Parts(string text,int limit){
            int start=0;
            while(start<text.Length){
                int end=start,bytes=0,sentence=start,word=start;
                while(end<text.Length){
                    if(!Rune.TryGetRuneAt(text,end,out var rune))throw new FormatException();
                    if((bytes+=rune.Utf8SequenceLength)>limit)break;
                    end+=rune.Utf16SequenceLength;
                    if("。！？!?;\n.".Contains(text[end-1]))sentence=end;
                    if(" ，、,".Contains(text[end-1]))word=end;
                }
                if(end<text.Length)end=sentence>start?sentence:word>start?word:end;
                var part=text[start..end];
                if(!string.IsNullOrWhiteSpace(part))yield return part;
                start=end;
            }
        }

        string Pause(HttpResponseMessage response){
            var hint=response.Headers.RetryAfter;
            var retry=hint?.Delta??hint?.Date-DateTimeOffset.UtcNow;
            var delay=Math.Max(HasConfiguredService?60000L:86400000L,(long)(retry?.TotalMilliseconds??0));
            var until=Environment.TickCount64+delay;
            lock(sync)if(until>resumeAt)Interlocked.Exchange(ref resumeAt,until);
            return "";
        }

        HttpRequestMessage BuildRequest(string part,string lang){
            if(libre!=null)return new(HttpMethod.Post,libre){Content=JsonContent.Create(new{q=part,source=lang,target="zh",format="text"})};
            if(!Azure)return new(HttpMethod.Get,$"https://api.mymemory.translated.net/get?langpair={lang}%7Czh-CN&mt=1&q="+Uri.EscapeDataString(part));
            // Azure Translator v3 detects the input when 'from' is omitted.
            // Credentials belong to this fixed-host request only, never the client.
            const string url="https://api.cognitive.microsofttranslator.com/translate?api-version=3.0&to=zh-Hans";
            var request=new HttpRequestMessage(HttpMethod.Post,url){
                Content=JsonContent.Create(new[]{new{Text=part}},options:JsonSerializerOptions.Default)
            };
            request.Headers.Add("Ocp-Apim-Subscription-Key",azureKey);
            if(!string.IsNullOrEmpty(azureRegion))request.Headers.Add("Ocp-Apim-Subscription-Region",azureRegion);
            return request;
        }

        async Task<string> Request(string part,string lang,CancellationToken ct){
            using var request=BuildRequest(part,lang);
            request.Headers.UserAgent.ParseAdd("XujiStudio/XujiDesktop");
            using var response=await http.SendAsync(request,ct).ConfigureAwait(false);
            if(response.StatusCode==HttpStatusCode.TooManyRequests)return Pause(response);
            if(response.StatusCode!=HttpStatusCode.OK)return "";
            using var body=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
                new JsonDocumentOptions{MaxDepth=16,AllowDuplicateProperties=false});
            var root=body.RootElement;
            if(Azure){
                if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()!=1)return "";
                var translations=root[0].GetProperty("translations");
                if(translations.GetArrayLength()!=1||translations[0].GetProperty("to").GetString()!="zh-Hans")return "";
                var translated=translations[0].GetProperty("text").GetString()??"";
                return translated.Contains(azureKey!,StringComparison.Ordinal)?"":translated;
            }
            if(root.TryGetProperty("error",out _))return "";
            if(libre==null){
                var status=root.GetProperty("responseStatus").GetInt32();
                if(status==429||root.TryGetProperty("quotaFinished",out var quota)&&quota.ValueKind==JsonValueKind.True)return Pause(response);
                if(status!=200||root.TryGetProperty("responseDetails",out var details)&&!string.IsNullOrWhiteSpace(details.GetString()))return "";
                root=root.GetProperty("responseData");
            }
            var text=WebUtility.HtmlDecode(root.GetProperty("translatedText").GetString())??"";
            if(libre==null&&text.Contains("MYMEMORY WARNING",StringComparison.OrdinalIgnoreCase))return Pause(response);
            return text;
        }
    }
}
