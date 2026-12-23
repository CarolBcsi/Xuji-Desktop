using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xuji.Core;

static void Check(bool ok,string label){
    if(!ok)throw new Exception(label);
    Console.WriteLine("PASS "+label);
}
if(args is ["--episode-check",var number,var relative]&&int.TryParse(number,out var subjectId)&&int.TryParse(relative,out var episodeNumber)){
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(38));
    using var bg=new HttpClient(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false});
    var rows=new List<JsonElement>();
    await TrackingCalendar.Read(bg,subjectId,stop.Token,(n,value)=>{if(n==episodeNumber)rows.Add(value.Clone());});
    var current=rows.Single();
    string external="";
    var local=await BangumiSynopsis.SelectEpisodeAsync(current,(raw,_)=>{
        external=raw;return Task.FromResult("仅核对正文范围。");
    },stop.Token);
    Check(local.Length>0&&!external.Contains("STAFF")&&!external.Contains("作画監督")&&!external.Contains("補佐")&&
        !external.Contains("絵コンテ"),$"公开集 {current.GetProperty("id")} · 原文字数 {current.GetProperty("desc").GetString()!.Length} · 只送剧情 {external.Length} 字");
    if(current.GetProperty("id").GetInt32()==1738545)
        Check(external.Split('\n').Length==2&&external.Length<80,"第 11 话只保留两行剧情");
    string value=await BangumiSynopsis.EpisodeAsync(subjectId,episodeNumber,stop.Token);
    Check(value.Length>0&&BangumiSynopsis.CheckedEpisodeText(value)==value&&!value.Contains("作画监督")&&!value.Contains("监督助理"),
        $"Bangumi {subjectId} 第 {episodeNumber} 集，中文 {value.Length} 字");
    Console.WriteLine(value);
    return;
}
if(args is ["--current"] or ["--live-translation"]){
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(100));
    using var bgm=new HttpClient(new HttpClientHandler{UseCookies=false,AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(12)};
    int bad=0;
    foreach(var (subject,ep,id) in new[]{(586255,11,1746705),(637802,12,1748922),(499474,12,1749344),(657084,11,1749311)}){
        try{
            var rows=new List<JsonElement>();
            await TrackingCalendar.Read(bgm,subject,stop.Token,(n,row)=>{if(n==ep)rows.Add(row.Clone());});
            var row=rows.Single();
            Check(row.GetProperty("id").GetInt32()==id,$"条目 {subject} 季内 {ep}，集 ID {id} 唯一，sort {row.GetProperty("sort")}");
            string result=args[0]=="--live-translation"
                ?await BangumiSynopsis.EpisodeAsync(subject,ep,stop.Token)
                :await BangumiSynopsis.SelectEpisodeAsync(row,PublicPlotTranslation.RequestAsync,stop.Token);
            var content=BangumiSynopsis.CheckedEpisodeText(result);
            Check(content.Length>0&&content!=row.GetProperty("desc").GetString()&&!content.Contains("STAFF")&&!content.Contains("作画監督"),
                $"第 {ep} 话 · 中文 {content.Length} 字 · 无演职员名单");
            Console.WriteLine(content);
        }catch(Exception ex){
            Console.WriteLine($"FAIL {subject}/{ep} · {ex.GetType().Name} · {ex.Message}");bad++;
        }
    }
    Environment.ExitCode=bad;
    return;
}
if(args is ["--public"]){
    using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(35));
    var season=await BangumiSynopsis.SeasonAsync(253,stop.Token);
    var ep=await BangumiSynopsis.EpisodeAsync(253,2,stop.Token);
    Check(season.Length is >0 and <=500&&ep.Length is >0 and <=2000&&ep!=season,
        $"Bangumi 公开条目 253，合集简介 {season.Length} 字，第 2 话简介 {ep.Length} 字");
    return;
}
if(args is ["--recovery"]){
    await EpisodeRecovery.Verify(Check);
    return;
}
static async Task<string> Fetch(int? ep,params object[] pages){
    using var http=new HttpClient(new Offline(ep,pages));
    return await TrackingCalendar.Synopsis(http,101,ep,default);
}
static object Row(int ep,string? desc,int subject_id=101,int type=0,int? sort=null)=>
    new{subject_id,type,sort=sort??ep+12,ep,desc};
static object Page(params object[] rows)=>new{offset=0,total=rows.Length,data=rows};
var seasonText=await Fetch(null,new{id=101,type=2,summary="  新  一季 \r\n\r\n  \n   开始了 \t "});
Check(seasonText=="新 一季\n\n开始了","按条目 ID 和动画类型采用作品简介，保留段落");
var japanese="妹のために戦い続ける兄の物語。";
Check(await Fetch(null,new{id=101,type=2,summary=japanese})=="","仅日文且无中文依据时不填写原文");
Check(await Fetch(null,new{id=101,type=2,summary=japanese,summary_cn="两人重返家乡。"})=="两人重返家乡。","同一条目的中文字段优先");
Check(await Fetch(null,new{id=101,type=2,summary=new string('あ',650)+"。\n\n兄妹两人的旅行在这里正式开始了。"})=="兄妹两人的旅行在这里正式开始了。",
    "先选出中日双语介绍的中文段落，再限制到五百字");
Check(await Fetch(null,new{id=101,type=2,summary="兩個孩子與他們的朋友一起冒險。"})=="两个孩子与他们的朋友一起冒险。","繁体剧情转简中");
Check(await Fetch(null,new{id=101,type=2,summary=japanese,name_cn="星港",platform="TV",date="2026-10-02"})==
    "《星港》是于2026年10月2日开播的电视动画。","无译文只用已核对的中文作品资料");
Check(BangumiSynopsis.ReviewedSeason(636023).Contains("平良凪")&&BangumiSynopsis.ReviewedSeason(617273).Contains("冬树")&&
    BangumiSynopsis.ReviewedSeason(530104).Length>=50&&BangumiSynopsis.ReviewedSeason(101)=="","本地简中剧情与 Bangumi 编号精确对应");
var translated=await BangumiSynopsis.SelectSeasonAsync(101,JsonSerializer.SerializeToElement(new{id=101,type=2,summary=japanese}),
    (s,_)=>Task.FromResult(s==japanese?"为了妹妹不断战斗的哥哥的故事。":""),default);
Check(translated=="为了妹妹不断战斗的哥哥的故事。","仅日文时可以翻译公开剧情");
try{NativeCreator.SeasonBody("星港",japanese,"cover");throw new Exception("写入日文");}
catch(InvalidDataException){Check(true,"最终写入也禁止日文简介");}
using(var translation=new HttpClient(new TranslationOffline())){
    Check(await BangumiSynopsis.TranslateJapaneseAsync(translation,japanese,default)=="他为了保护妹妹继续战斗。","匿名翻译只读公开剧情且仅用中文结果");
    Check(await BangumiSynopsis.TranslateJapaneseAsync(translation,japanese,default)=="","翻译限额不可写入简介");
    Check(await BangumiSynopsis.TranslateJapaneseAsync(translation,japanese,default)=="","翻译失败返回日文也不写入简介");
}
Check(await Fetch(null,new{id=100,type=2,summary="错季"})=="","错误条目不填");
Check(await Fetch(null,new{id=101,type=1,summary="书籍"})=="","非动画不填");
var list=Page(Row(2,"二"),Row(1,"一"));
var two=await Fetch(2,list);
var one=await Fetch(1,list);
Check(two=="二"&&one=="一","先发布 2 后 1，按季内 ep 对应，忽略响应顺序和跨季 sort");
Check(await Fetch(2,Page(Row(1,"一"),Row(2,null)))=="","本季有简介但第 2 话缺失时留空");
Check(await Fetch(2,Page(Row(2,"错季",102)))=="","跨季不填");
Check(await Fetch(2,Page(Row(2,"番外",type:1)))=="","非本篇不填");
Check(await Fetch(2,Page(Row(2,"A"),Row(2,"B")))=="","重复集号不填");
Check(await Fetch(2,Page(Row(1,"一",sort:2)))=="","不能把排序号当作单集序号");
Check(await Fetch(2,new{total=2,offset=0,data=new[]{Row(2,"二")}},new{total=2,offset=1,data=new[]{Row(1,"一")}})=="二",
    "完整分页核实后采用");
Check(await Fetch(2,new{total=2,offset=0,data=new[]{Row(2,"二")}},new{total=3,offset=1,data=new[]{Row(1,"一")}})=="",
    "后续分页异常不得使用部分结果");
Check(await Fetch(null,new{id=101,type=2})=="","缺少 summary 不用标题代替");
var seasonPayload=JsonSerializer.SerializeToElement(NativeCreator.SeasonBody("标题",new string('甲',498)+"😀末尾","cover"));
Check(seasonPayload.GetProperty("desc").GetString()==new string('甲',498)+"…","合集 500 上限截断不损坏代理对");
var category=new NativeCategory(27,"动画","综合动画",127);
string? Payload(int n,string desc){
    var item=new CreatorQueueItem(n,"72","测试番",n,$"第{n}话","offline","done","pending",false,false,false,false,null,true);
    return (string?)NativeCreator.BuildSubmission(item,category,true,"","file",null,"fixture",desc)["desc"];
}
Check(Payload(2,two)=="二"&&Payload(1,one)=="一"&&Payload(3,"")=="","投稿 desc 随集号，缺失留空");
Check(Payload(4,new string('字',2200)) is {Length:2000},"视频简介长度保护");
async Task<string> SelectEpisode(object row,Func<string,CancellationToken,Task<string>>? translator=null)=>
    await BangumiSynopsis.SelectEpisodeAsync(JsonSerializer.SerializeToElement(row),translator,default);
int calls=0;
Task<string> Machine(string plot,CancellationToken ct){
    calls++;
    Check(plot==japanese&&!ct.IsCancellationRequested,"只送公开剧情，剔除演职人员");
    return Task.FromResult("為了妹妹，哥哥繼續戰鬥。");
}
Check(await SelectEpisode(new{desc=japanese,desc_cn="倆人回到故鄉。"},Machine)=="俩人回到故乡。"&&calls==0,"中文字段优先，免调机翻");
Check(await SelectEpisode(new{desc=japanese+"\n中文：两人回到了家乡。"},Machine)=="两人回到了家乡。"&&calls==0,
    "同一字段单行换行的双语剧情优先中文");
Check(await SelectEpisode(new{name_cn="回家",desc=""},Machine)==""&&calls==0,"没有剧情时不翻标题");
Check(await SelectEpisode(new{desc="脚本：田中\n兄妹为了寻找失散的家人再次踏上旅途。"},Machine)=="兄妹为了寻找失散的家人再次踏上旅途。",
    "署名后紧邻的单集剧情不丢失");
Check(await SelectEpisode(new{desc="下一话。\n"+japanese,description="兄妹在旅行中遇到了一位朋友。"},Machine)=="兄妹在旅行中遇到了一位朋友。",
    "预告标签不能覆盖另一字段的完整中文");
Check(await SelectEpisode(new{desc="两人出发。\n"+japanese,description="兄妹搭上火车，开始寻找失散的家人。"},Machine)=="兄妹搭上火车，开始寻找失散的家人。",
    "完整中文字段优先于局部片段");
Check(await SelectEpisode(new{desc="STAFF\n演出：真野 玲\n作画監督：張 昀"},Machine)==""&&calls==0,
    "只有演职员不作为简介");
Check(await SelectEpisode(new{desc=japanese+"\n\nSTAFF\n脚本：甲\n総作画監督：乙\n総作画監督補佐：あき、はる\n作画監督：丙"},
    (raw,_)=>Task.FromResult(raw==japanese?"保留剧情。":"误收名单。"))=="保留剧情。",
    "辅助作画监督和职员表不得混入公开剧情");
Check(await SelectEpisode(new{desc="STAFF\n動画検査：田中\n中文：两人终于抵达目的地。"},Machine)=="两人终于抵达目的地。",
    "名单中的陌生职员字段被隔离，明确的中文标签开启新段落");
foreach(string role in new[]{"總作畫監督補佐","總作監補佐","总作监补佐","【絵コンテ・演出】","総作画監督・作画監督"}){
    Check(await SelectEpisode(new{desc=role+"：山田 太郎\n今天两人出发了。"},Machine)=="今天两人出发了。",
        "首行演职员中日简繁写法 · "+role);
}
Check(await SelectEpisode(new{desc=japanese+"\n\n脚本：うえのきみこ\n演出：真野 玲"},Machine)=="为了妹妹，哥哥继续战斗。"&&calls==1,
    "日文翻译为简体中文，不把名单当中文");
Check(await SelectEpisode(new{desc="The brothers go back home."},(_,_)=>Task.FromResult("兄弟俩回到了家乡。"))=="兄弟俩回到了家乡。",
    "英文简介也需要中文机翻");
Check(await Fetch(12,Page(Row(12,"他们重返故乡。",sort:62)))=="他们重返故乡。","跨季 sort=62 仍按季内 12 取简介");
Check(await Fetch(12,Page(new{subject_id=101,type=0,sort=36,ep=12,desc=japanese,desc_cn="他们相遇。"}))=="他们相遇。",
    "跨季 sort=36 中文字段取自同一集");
foreach(var msg in new[]{"",japanese,"服务暂不可用","The story starts here."}){
    try{await SelectEpisode(new{desc=japanese},(_,_)=>Task.FromResult(msg));throw new Exception("错误机翻结果被采用");}
    catch(EpisodeSynopsisException){Check(true,"机翻失败、回显、错误消息不冒充可用简介");}
}
try{Payload(2,japanese);throw new Exception("漏过日文");}
catch(EpisodeSynopsisException){Check(true,"最终新投稿顶层 desc 再次拦截日文");}
Check(Store.CheckEpisodeDescription(japanese).Status=="阻止","离线预检明确提示外文");
using(var cancelled=new CancellationTokenSource()){
    try{
        await BangumiSynopsis.SelectEpisodeAsync(JsonSerializer.SerializeToElement(new{desc=japanese}),(_,_)=>{
            cancelled.Cancel();return Task.FromResult("测试剧情。");},cancelled.Token);
        throw new Exception("机翻期间取消失效");
    }catch(OperationCanceledException){Check(true,"机翻期间取消不会提交");}
}
var savedPath=RuntimePaths.TestDirectory;
var tempPath=Path.Combine(Path.GetTempPath(),"Xuji-Plot-"+Guid.NewGuid().ToString("N"));
RuntimePaths.TestDirectory=tempPath;
try{
    var testSubject=637802;
    Check(PlotGlossary.Apply(testSubject,"シャンプーが現れた。","洗发水出现了。")=="珊璞出现了。","只在本部作品匹配原文和机翻词");
    Check(PlotGlossary.Apply(testSubject,"普通表述","洗发水出现了。")=="洗发水出现了。"&&
        PlotGlossary.Apply(101,"シャンプーが現れた。","洗发水出现了。")=="洗发水出现了。","不串片，不误改无对应原名的中文");
    PlotGlossary.Save(101,[new("友達","朋友","好友"),new("友達","好友","好友们"),new("友達","好朋友","挚友")]);
    Check(PlotGlossary.Apply(101,"友達","朋友和好朋友")=="好友和挚友","本机设置跨次读取、最长优先、一次替换");
    Check(await SelectEpisode(new{subject_id=101,desc="友達が帰った。"},(_,_)=>Task.FromResult("朋友回来了。"))=="好友回来了。",
        "译名只作用于单集联机翻译结果");
    Check(await SelectEpisode(new{subject_id=101,desc="友達が帰った。",desc_cn="朋友回来了。"},Machine)=="朋友回来了。",
        "保留站内已有中文，避免覆盖正常用语");
    try{PlotGlossary.Save(101,[new("友達","朋友","好友"),new("友人","朋友","故人")]);throw new Exception("冲突名被保存");}
    catch(InvalidDataException){Check(PlotGlossary.Read(101).Length==3,"无效更改保留之前设置");}
    PlotGlossary.Save(testSubject,[]);
    Check(PlotGlossary.Read(testSubject).Length==0&&PlotGlossary.Default(testSubject).Length==1,"可停用并恢复默认译名");
    if(Path.GetPathRoot(tempPath)?[0] is not ('c' or 'C')){
        PlotTranslationCache.Remember(japanese,"他为保护妹妹而战。");
        Check(PlotTranslationCache.Read(japanese)=="他为保护妹妹而战。"&&PlotTranslationCache.Read(japanese+"…")=="",
            "译文跨次保存，原文有变化则重新翻译");
        PlotTranslationCache.Remember(japanese,"原文が変わった。");
        Check(PlotTranslationCache.Read(japanese)=="他为保护妹妹而战。","外文不能污染有效缓存");
        var cacheFile=Path.Combine(tempPath,"出片",".序集工作区","简介译文","machine-v1.json");
        File.WriteAllText(cacheFile,"{");
        Check(PlotTranslationCache.Read(japanese)=="","缓存损坏时重新查，不带入投稿");
        File.Delete(cacheFile);
        Directory.Delete(Path.GetDirectoryName(cacheFile)!);
        Directory.Delete(Path.Combine(tempPath,"出片",".序集工作区"));
        Directory.Delete(Path.Combine(tempPath,"出片"));
    }
}finally{
    RuntimePaths.TestDirectory=savedPath;
    var sub=Path.Combine(tempPath,"PlotTerms");
    if(Directory.Exists(sub)){
        foreach(var id in new[]{101,637802})File.Delete(Path.Combine(sub,id+".json"));
        Directory.Delete(sub);
    }
    if(Directory.Exists(tempPath))Directory.Delete(tempPath);
}
foreach(var mode in new[]{"ok","wrong-source","wrong-language","empty","warning","expired","quota","redirect","missing","bad-json"}){
    var fake=new PublicStub(mode);
    using var publicHttp=new HttpClient(fake);
    var endpoint=new PublicPlotTranslation.Endpoint(publicHttp);
    var result=await endpoint.TranslateAsync(japanese,default);
    Check(mode=="ok"?result=="他为保护妹妹而战。":result=="","标准文本接口回读 · "+mode);
    if(mode=="quota"){
        Check(await endpoint.TranslateAsync(japanese+"。",default)==""&&fake.Requests==1,"公开接口限流后冷却，不重复请求");
    }
}
var draft=new PostDraft(1,1,2,"测试番第2话","27","","动画","自制","","72","99",true);
foreach(var text in new[]{"",two}){
    var fields=PreviewBoundary.Fields(draft with{Description=text});
    var result=Store.CheckEpisodeDescription(text);
    Check(fields["简介"]==text&&result.Status=="通过"&&result.Reason.Contains(text==""?"留空":"已填写"),
        "离线草稿按原样保留"+(text==""?"空简介":"单集简介"));
}
Check(Store.CheckEpisodeDescription(new string('字',BangumiSynopsis.EpisodeLimit+1)).Status=="阻止","过长草稿预检提示缩短，不静默截断");
try{await BangumiSynopsis.EpisodeAsync(101,1,new CancellationToken(true));throw new Exception("取消未生效");}
catch(OperationCanceledException){Check(true,"用户取消不转为空简介继续写入");}
await EpisodeRecovery.Verify(Check);

sealed class PublicStub(string mode):HttpMessageHandler {
    internal int Requests;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        Requests++;
        if(request.Method!=HttpMethod.Post||request.RequestUri?.ToString()!="https://uapis.cn/api/v1/translate/text"||
           request.Headers.Contains("Cookie")||request.Headers.Authorization!=null)throw new Exception("机翻意外请求");
        var json=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        if(json.GetProperty("to_lang").GetString()!="zh"||json.EnumerateObject().Count()!=2)throw new Exception("机翻包含额外信息");
        var text=json.GetProperty("text").GetString();
        if(mode=="wrong-source")text="同名作品的简介";
        string translate=mode switch{
            "wrong-language"=>text!, "empty"=>"","warning"=>"无Key调用仅供测试随时失效",_=>"他为保护妹妹而战。"
        };
        return new HttpResponseMessage(mode switch{
            "expired"=>HttpStatusCode.Forbidden,"quota"=>HttpStatusCode.TooManyRequests,"redirect"=>HttpStatusCode.Redirect,
            _=>HttpStatusCode.OK
        }){Content=mode switch{
            "missing"=>JsonContent.Create(new{translate}),"bad-json"=>new StringContent("invalid"),
            _=>JsonContent.Create(new{text,translate})
        }};
    }
}
sealed class TranslationOffline:HttpMessageHandler {
    int calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var uri=request.RequestUri!;
        if(request.Method!=HttpMethod.Get||uri.Host!="api.mymemory.translated.net"||uri.AbsolutePath!="/get"||
           request.Headers.Authorization!=null||request.Headers.Contains("Cookie")||
           !Uri.UnescapeDataString(uri.Query).Contains("langpair=ja|zh-CN")||!Uri.UnescapeDataString(uri.Query).Contains("妹のために"))
            throw new Exception("意外的翻译请求");
        calls++;
        return Task.FromResult(new HttpResponseMessage(calls==2?HttpStatusCode.TooManyRequests:HttpStatusCode.OK){
            Content=JsonContent.Create(new{responseStatus=200,responseData=new{translatedText=calls==3?"妹のために戦う。":"他为了保护妹妹继续战斗。"}})
        });
    }
}
sealed class Offline(int? episode,object[] pages):HttpMessageHandler {
    int index;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        var url=request.RequestUri!;
        if(request.Method!=HttpMethod.Get||url.Host!="api.bgm.tv"||url.Scheme!="https"||
           (episode==null?url.AbsolutePath!="/v0/subjects/101":url.AbsolutePath!="/v0/episodes"||
            !url.Query.Contains("subject_id=101&type=0")||index>0&&!url.Query.Contains("offset=1"))||
           request.Headers.Authorization!=null||request.Headers.Contains("Cookie"))throw new Exception("非预期请求");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=JsonContent.Create(pages[index++])});
    }
}
