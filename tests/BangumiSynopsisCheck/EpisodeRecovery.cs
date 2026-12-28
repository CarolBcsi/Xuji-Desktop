using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Xuji.Core;

static class EpisodeRecovery {
    const string Zh="夏天到了，学生会开始准备集训。";
    const string Ja="友達が帰った。";
    static Task<string> NoTranslation(string _,CancellationToken ct)=>throw new Exception("不应重调翻译");
    static object Row(string desc=Zh,int ep=5,int id=1738539)=>new{subject_id=554779,type=0,sort=ep+12,ep,id,desc};
    static HttpResponseMessage Page(params object[] rows)=>new(HttpStatusCode.OK){
        Content=JsonContent.Create(new{offset=0,total=rows.Length,data=rows})
    };
    sealed class Endpoint(Func<int,HttpResponseMessage> answer):HttpMessageHandler {
        internal int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            if(request.Method!=HttpMethod.Get||request.RequestUri?.Host!="api.bgm.tv"||
                request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))throw new Exception("非预期请求");
            return Task.FromResult(answer(++Count));
        }
    }
    static async Task<string> Fetch(Func<int,HttpResponseMessage> answer,int ep=5,int subject=554779,
        Func<string,CancellationToken,Task<string>>? translate=null,CancellationToken ct=default){
        using var source=new HttpClient(new Endpoint(answer));
        return await TrackingCalendar.Synopsis(source,subject,ep,ct,translate??NoTranslation);
    }
    static async Task<EpisodeSynopsisException> Blocked(Func<Task<string>> lookup){
        try{await lookup();throw new Exception("错误地放行简介");}
        catch(EpisodeSynopsisException ex){return ex;}
    }
    internal static async Task Verify(Action<bool,string> check){
        using var handler=new Endpoint(n=>n==1?throw new HttpRequestException(HttpRequestError.ConnectionError):Page(Row()));
        using var client=new HttpClient(handler);
        var text=await TrackingCalendar.Synopsis(client,554779,5,default);
        check(text==Zh&&handler.Count==2,"重启后首次连接中断，仅重查公开分集表一次，按季内 ep 取中文");
        var before=RuntimePaths.TestDirectory;
        var home=Directory.CreateTempSubdirectory("Xuji-Episode-");
        RuntimePaths.TestDirectory=home.FullName;
        try{
            await Rejections(check);
            if(Path.GetPathRoot(home.FullName)?[0] is not ('C' or 'c'))await Cache(check);
            await Secondary(check);
        }finally{
            RuntimePaths.TestDirectory=before;
            home.Delete(true);
        }
    }
    static async Task Secondary(Action<bool,string> check){
        const string local="小队在旅途中意外发现了藏在原野的飞船。";
        static async Task<string> Read(Func<int,HttpResponseMessage> response,string backup=local){
            using var source=new HttpClient(new Endpoint(response));
            return await TrackingCalendar.Synopsis(source,554779,5,default,NoTranslation,backup);
        }
        check(await Read(_=>Page(Row()))==Zh,"优先原始 Bangumi 单集中文");
        check(await Read(_=>Page(Row(Ja)))==local,"有独立核验的本集中文时不先花费翻译额度");
        check(await Read(_=>Page(Row("")))==local&&await Read(_=>Page(Row(ep:6)))==local,"相应分集无简介时只用独立核验的同集中文");
        check(await Read(_=>Page(Row("")),"<p>网站广告</p>")==""&&await Read(_=>Page(Row("")),Ja)=="",
            "外文和标记不冒充中文单集说明");
        check(await Read(_=>throw new TimeoutException())==local,"首次连接超时即用本集已核验中文，不额外重查");
        await Blocked(()=>Read(_=>Page(Row(),Row(id:1738540))));
        await Blocked(()=>Read(_=>new HttpResponseMessage(HttpStatusCode.Forbidden)));
        await Blocked(()=>Read(_=>Page(new{subject_id=554779,type=0,sort=17,ep=5,id=1738539})));
        check(true,"分集身份冲突、站点拒绝或响应损坏不使用其他来源掩盖");
    }
    static async Task Cache(Action<bool,string> check){
        static HttpResponseMessage Unavailable(int n)=>new(HttpStatusCode.ServiceUnavailable);
        PlotTranslationCache.Remember(Ja,"朋友回来了。");
        await Blocked(()=>Fetch(Unavailable));
        check(await Fetch(_=>Page(Row(Ja)),translate:(source,_)=>Task.FromResult(PlotTranslationCache.Read(source)))=="朋友回来了。",
            "旧原文译文只有在线核对对应普通集后才能关联");
        PlotGlossary.Save(554779,[new("友達","朋友","好友")]);
        check(await Fetch(Unavailable)=="好友回来了。","新客户端遇到 503 时复用有单集凭证的译文，应用当前译名表");
        await Blocked(()=>Fetch(Unavailable,ep:17));
        await Blocked(()=>Fetch(Unavailable,subject:554780));
        check(true,"跨季排序号、其他条目不能借用原集缓存");
        check(await Fetch(_=>Page(Row()))==Zh&&await Fetch(_=>throw new TimeoutException())==Zh,
            "Bangumi 恢复后以新中文为准，超时时只复用已核实的本集中文");
        var cache=Path.Combine(MediaLibraryPaths.MediaWorkRoot,"简介译文","episodes-v1.json");
        string prior=File.ReadAllText(cache);
        foreach(var edit in new Action<JsonArray>[]{
            a=>a[0]!["At"]=DateTimeOffset.UtcNow.AddDays(-2),a=>a[0]!["At"]=DateTimeOffset.UtcNow.AddDays(1),
            a=>a[0]!["Type"]=1,a=>a[0]!["Id"]=0,a=>a.Add(a[0]!.DeepClone())
        }){
            var rows=JsonNode.Parse(prior)!.AsArray();
            edit(rows);
            File.WriteAllText(cache,rows.ToJsonString());
            if(PlotTranslationCache.ReadEpisode(554779,5)!="")throw new Exception("使用了无效集缓存 "+rows);
        }
        File.WriteAllText(cache,"{");
        check(PlotTranslationCache.ReadEpisode(554779,5)==""&&await Fetch(_=>Page(Row()))==Zh&&
            PlotTranslationCache.ReadEpisode(554779,5)==Zh,"忽略过期、未来、非普通集、编号异常、重复、损坏的记录，联网后重建");
        var missing=await Blocked(()=>Fetch(_=>Page(new{subject_id=554779,type=0,sort=17,ep=5,id=1738539})));
        check(missing.SafeReason.Contains("格式")&&PlotTranslationCache.ReadEpisode(554779,5)=="",
            "响应丢失简介字段不是明确空简介，不能回退");
        await Fetch(_=>Page(Row()));
        check(await Fetch(_=>Page(Row("")))=="","明确无简介留空，不沿用旧内容");
        await Blocked(()=>Fetch(Unavailable));
        check(true,"明确空白后再断网也不会复活旧简介");
        await Fetch(_=>Page(Row()));
        await Blocked(()=>Fetch(_=>Page(Row(),Row(id:1738540))));
        await Blocked(()=>Fetch(Unavailable));
        check(true,"重复普通集既不回退，也不保留发生冲突的旧记录");
        await Fetch(_=>Page(Row()));
        await Blocked(()=>Fetch(n=>n==1?new HttpResponseMessage(HttpStatusCode.OK){
            Content=JsonContent.Create(new{offset=0,total=2,data=new[]{Row("新篇章。")}})
        }:throw new HttpRequestException(HttpRequestError.ConnectionError)));
        check(PlotTranslationCache.ReadEpisode(554779,5)=="","读到部分分页后断连，不能借旧缓存确认变化中的条目");
        await Fetch(_=>Page(Row()));
        var failed=await Blocked(()=>Fetch(_=>Page(Row("海で夏休みを過ごす。")),translate:(_,_)=>Task.FromResult("")));
        check(failed.Message.Contains("译文")&&PlotTranslationCache.ReadEpisode(554779,5)=="",
            "原文变化且缺少译文时，不能使用旧中文或日文");
        check(await Fetch(Unavailable,translate:(_,_)=>Task.FromResult("大家在海边度过暑假。"))=="大家在海边度过暑假。",
            "独立翻译失败保留已核验新原文，翻译恢复不必重新读取 Bangumi");
        int calls=0;
        Task<string> Local(string raw,CancellationToken token){
            token.ThrowIfCancellationRequested();
            calls++;
            return Task.FromResult(raw==Ja?"朋友回来了。":"");
        }
        var full=await Fetch(_=>Page(Row(Ja,4,1738538),Row(),Row("大家开始新的准备。",7,1738541)),translate:Local);
        check(full==Zh&&calls==0,"同一次读取只处理所需集的翻译，邻集不预先请求翻译服务");
        check(await Fetch(Unavailable,7)== "大家开始新的准备。","整页已核实的其他集在接口中断时仍按相对集号读到中文");
        check(await Fetch(Unavailable,4,translate:Local)=="好友回来了。","邻集已有外文时按需取对应译文并应用本作译名表");
        await Fetch(_=>Page(Row(),Row("本集简介已更新。",7,1738541)));
        await Blocked(()=>Fetch(Unavailable,4));
        check(await Fetch(Unavailable,7)=="本集简介已更新。","下一次完整名单去掉已撤回的集，同时替换邻集旧简介");
        await Blocked(()=>Fetch(_=>Page(Row(),Row(id:1738542),Row("不能信任这一条。",7,1738541))));
        await Blocked(()=>Fetch(Unavailable,7));
        check(true,"存在冲突时既不能采用本次邻集，也不能使用旧的分集记录");
    }
    static async Task Rejections(Action<bool,string> check){
        await Fetch(_=>Page(Row()));
        int rejected=0;
        var refusal=await Blocked(()=>Fetch(n=>{
            rejected=n;
            throw new HttpRequestException(HttpRequestError.ConnectionError,"外部原始请求",
                new SocketException((int)SocketError.ConnectionRefused));
        }));
        check(rejected==1&&refusal.SafeReason.Contains("拒绝")&&!refusal.SafeReason.Contains("原始请求"),
            "明确拒绝连接不能视作暂时断连，也不借旧缓存放行");
        foreach(var code in new[]{403,429,599}){
            int calls=0;
            var failed=await Blocked(()=>Fetch(n=>{calls=n;return new((HttpStatusCode)code);}));
            check(calls==1&&failed.Subject==554779&&failed.SafeReason.Contains($"HTTP {code}"),$"HTTP {code} 不重试、不回退，原因可定位");
        }
        int attempts=0;
        var unknown=await Blocked(()=>Fetch(n=>{attempts=n;throw new HttpRequestException("不应显示的原始地址");}));
        check(attempts==1&&!unknown.Message.Contains("原始地址"),"未知错误不重试、不回退、不泄露请求明细");
        using var stop=new CancellationTokenSource();
        try{
            await Fetch(_=>{stop.Cancel();throw new HttpRequestException(HttpRequestError.ConnectionError);},ct:stop.Token);
            throw new Exception("用户取消后仍复用简介");
        }catch(OperationCanceledException){check(true,"用户取消优先于网络恢复和缓存");}
        var gone=await Blocked(()=>Fetch(_=>new(HttpStatusCode.NotFound)));
        check(gone.SafeReason.Contains("404")&&PlotTranslationCache.ReadEpisode(554779,5)=="","404 不复用并清除已撤回的集缓存");
    }
}
