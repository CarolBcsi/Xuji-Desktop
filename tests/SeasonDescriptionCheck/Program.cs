using System.Net;
using System.Text.Json;
using Xuji.Core;

static class Program {
    const string Title="离线测试合集",Old="古い紹介",Next="少年踏上了新的旅程。";
    const string Cover="//archive.biliimg.com/bfs/archive/test.jpg";
    sealed class Dummy:ICreatorProfile {
        public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
        public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
            Format=1,Owner=99,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
                new{Name,Value="mock-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
    }
    sealed class Service(string mode):HttpMessageHandler {
        public int Writes,Reads;
        public string Text=mode=="done"?Next:Old;
        public Action? Cancel;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token){
            HttpResponseMessage Ok(object data)=>new(HttpStatusCode.OK){
                Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
            var uri=request.RequestUri!;
            if(uri.AbsolutePath=="/x/web-interface/nav"&&request.Method==HttpMethod.Get)
                return Ok(new{isLogin=true,mid=99,uname="test"});
            var section=new{id=15,order=1,title="正片",seasonId=72,type=1,epCount=2,state=0,
                has_charging_pay=0,has_pugv_pay=0,Episodes=(object?)null};
            if(uri.AbsolutePath=="/x2/creative/web/season/section"&&uri.Query=="?id=15"&&
                request.Method==HttpMethod.Get&&mode=="separate"){
                var episodes=new[]{new{aid=31,sectionId=15},new{aid=27,sectionId=15}};
                return Ok(new{section,episodes=new{episodes}});
            }
            if(uri.AbsolutePath=="/x2/creative/web/season"&&request.Method==HttpMethod.Get&&uri.Query=="?id=72"){
                Reads++;
                if(mode=="cancel")Cancel!();
                bool changed=Writes>0;
                string current=Text;
                if(mode=="parallel")await Task.Delay(30,token);
                if(mode=="separate")return Ok(new{
                    season=new{id=72,mid=99,title=Title,desc=Text,cover="https:"+Cover,state=0,ep_num=2,
                        forbid=0,isEnd=0,is_pay=0,season_price=0,has_charging_pay=0,has_pugv_pay=0},
                    sections=new{sections=new[]{section},total=1}});
                if(changed&&mode=="limited-read")return new(HttpStatusCode.TooManyRequests);
                bool waiting=changed&&(mode is "review-hold" or "review-cancel"||mode=="review"&&Reads==2);
                var season=new{id=mode=="wrong-id"?71:72,mid=mode=="owner"?98:99,state=mode=="locked"?-1:waiting?1:0,
                    title=mode=="renamed"?"改名":Title,desc=mode=="concurrent"?"刚刚修改的简介":current,
                    cover=changed&&mode=="changed-cover"?"other":Cover,isEnd=1,season_price=mode=="paid"?5:0,
                    tid=changed&&mode=="changed-category"?32:27,epCount=mode=="missing"?4:3};
                object Group(int id,int order,params int[] aids)=>new{
                    section=new{id,order,title="小节"+id,epCount=aids.Length,seasonId=72,
                        state=mode=="review-section"&&Reads==2?-1:0},
                    episodes=aids.Select(aid=>new{aid,id=100+aid,sectionId=id})};
                var groups=new[]{Group(15,7,changed&&mode=="changed-aid"?5:2,1),
                    Group(11,changed&&mode=="changed-sort"?12:9,3)};
                return Ok(new{season,sections=new{sections=groups}});
            }
            if(uri.AbsolutePath!="/x2/creative/web/season/edit"||request.Method!=HttpMethod.Post||
               uri.Query!="?csrf=mock-only"||request.Content?.Headers.ContentType?.MediaType!="application/json")
                throw new Exception("非预期模拟调用 "+uri.AbsolutePath);
            if(++Writes!=1)throw new Exception("重复写入");
            var body=JsonSerializer.Deserialize<JsonElement>(await request.Content.ReadAsStringAsync(token));
            var expected=mode=="separate"?JsonSerializer.SerializeToElement(new{
                season=new{id=72,title=Title,desc=Next,cover="https:"+Cover,isEnd=0,season_price=0,captcha_token=""},
                sorts=new[]{new{id=15,sort=1}}}):JsonSerializer.SerializeToElement(new{
                season=new{id=72,title=Title,desc=Next,cover=Cover,isEnd=1,season_price=0,captcha_token=""},
                sorts=new[]{new{id=15,sort=7},new{id=11,sort=9}}});
            if(!JsonElement.DeepEquals(body,expected))throw new Exception("资料或小节顺序变化 "+body);
            if(mode=="limited")return new(HttpStatusCode.TooManyRequests);
            if(mode=="timeout")throw new TaskCanceledException("模拟超时");
            if(mode!="stale")Text=Next;
            if(mode=="lost")throw new HttpRequestException("模拟回执丢失");
            return new(HttpStatusCode.OK){Content=new StringContent("{\"code\":0}")};
        }
    }
    static async Task Main(){
        foreach(string mode in new[]{"separate","success","done","japanese","empty","wrong-id","owner","locked","renamed",
                "concurrent","paid","missing","cancel","limited","changed-cover","changed-category","changed-sort",
                "changed-aid","stale","timeout","lost","parallel","review","review-section","review-cancel","limited-read","review-hold"}){
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(mode=="review-hold"?60:15));
            using var service=new Service(mode){Cancel=stop.Cancel};
            using var client=new NativeCreator(service,service);
            var progress=new List<string>();
            client.SeasonDescriptionProgress=message=>{
                progress.Add(message);
                if(mode=="review-cancel")stop.Cancel();
            };
            await client.RestoreRemembered(new Dummy(),stop.Token);
            var replacement=mode switch{"japanese"=>Old,"empty"=>"",_=>Next};
            Task<NativeSeasonInfo> Apply()=>client.UpdateSeasonDescriptionAsync(72,Title,Old,replacement,stop.Token);
            if(mode=="parallel"){
                var results=await Task.WhenAll(Apply(),Apply());
                if(results.Any(r=>r.Description!=Next)||service.Writes!=1)throw new Exception("并发重复修改");
                Console.WriteLine("PASS parallel");
                continue;
            }
            bool success=mode is "separate" or "success" or "done" or "review" or "review-section";
            int expected=mode is "separate" or "success" or "limited" or "limited-read" or "stale" or "timeout" or "lost"||
                mode.StartsWith("changed-")||mode.StartsWith("review")?1:0;
            try{
                var result=await Apply();
                if(!success||result.Description!=Next||result.Id!=72||result.Title!=Title||
                   result.Cover!="https:"+Cover||result.MemberCount!=(mode=="separate"?2:3)||service.Reads<expected+1||
                   mode=="separate"&&(result.Count!=null||result.Section!=15))
                    throw new Exception("回读或保护失败 "+mode);
            }catch(InvalidDataException ex) when(!success&&mode is not ("timeout" or "lost" or "cancel" or "review-cancel")
                &&(!mode.StartsWith("limited")||NativeCreator.RequiresPause(ex))){
                string detail=mode switch{
                    "changed-cover"=>"封面","changed-category"=>"分区","changed-sort"=>"小节","changed-aid"=>"成员",
                    "paid"=>"season_price","review-hold"=>"待核","locked"=>"state",_=>""};
                if(!ex.Message.Contains(detail))throw;
            }
            catch(OperationCanceledException) when(mode is "cancel" or "timeout" or "review-cancel"){}
            catch(HttpRequestException) when(mode=="lost"){}
            if(mode is "success" or "lost"){
                if((await Apply()).Description!=Next)throw new Exception("回读已生效的变更失败");
            }
            if(mode is "timeout" or "stale"||mode.StartsWith("changed-")){
                try{await Apply();throw new Exception("此前回读不一致，不能直接报告成功 "+mode);}
                catch(InvalidDataException){}
            }
            if(service.Writes!=expected)throw new Exception("写入次数不符 "+mode);
            if(mode.StartsWith("review")&&!progress.Any(m=>m.Contains("只读回查"))||
               mode is "review" or "review-section"&&service.Reads!=3||
               mode is "limited-read" or "review-cancel"&&service.Reads!=2||
               mode=="review-hold"&&service.Reads is <3 or >8)
                throw new Exception("只读回查请求数或状态反馈不符 "+mode);
            Console.WriteLine("PASS "+mode);
        }
    }
}
