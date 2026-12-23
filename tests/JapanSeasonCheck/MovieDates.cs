using System.Net;
using System.Net.Http.Json;
using Xuji.Core;

static partial class Program {
    sealed class MovieService(int id,int type,string platform,int total,bool empty):HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
            object data=request.RequestUri!.AbsolutePath switch{
                "/v0/episodes"=>new{total=empty?0:1,offset=0,data=new[]{new{ep=1,sort=1,type=0,subject_id=88,airdate=""}}.Take(empty?0:1)},
                "/v0/subjects/88"=>new{id,type,platform,total_episodes=total,eps=1,date="2026-12-01",summary="介绍",name="テスト",nsfw=true},
                _=>throw new Exception("unexpected route")
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(data),RequestMessage=request});
        }
    }
    static async Task MovieDates(){
        using var movie=new HttpClient(new MovieService(88,6,"电影",1,false));
        using var theatre=new HttpClient(new MovieService(88,2,"剧场版",1,true));
        using var tv=new HttpClient(new MovieService(88,6,"日剧",1,true));
        using var multi=new HttpClient(new MovieService(88,2,"剧场版",2,false));
        using var wrong=new HttpClient(new MovieService(89,6,"电影",1,true));
        Check((await SubjectSearch.Read(movie,"#88",2026,0,0,default)).Items.Single().Format=="三次元 · 电影","按编号获取三次元电影");
        Check((await TrackingCalendar.ReadSchedule(movie,88,default)) is [{Episode:1,Airdate:"2026-12-01"}],"电影仅 1 话且日期缺失，使用上映日");
        Check((await TrackingCalendar.ReadSchedule(theatre,88,default)) is [{Episode:1,Airdate:"2026-12-01"}],"剧场版缺分集表，以唯一上映日建排期");
        Check((await TrackingCalendar.ReadSchedule(tv,88,default)).Length==0,"日剧不能推定第一集");
        Check((await TrackingCalendar.ReadSchedule(multi,88,default)) is [{Airdate:""}],"总数冲突保留原排期");
        try{await TrackingCalendar.ReadSchedule(wrong,88,default);throw new Exception("id");}
        catch(InvalidDataException){Check(true,"错编号不能补上映日");}
        Check(await TrackingCalendar.Synopsis(movie,88,null,default)=="介绍","三次元条目作品简介");
    }
}
