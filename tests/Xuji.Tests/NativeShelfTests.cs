using System.Text.Json;
using Xuji.Core;

// Synthetic metadata only. Relative HTML hrefs are resolved by the built-in
// parsers as opaque work keys; this test neither follows nor requests them.
public static class NativeShelfTests {
    const string Show="Star35",Title="星桥";
    static string Search(string name)=>name switch {
        "七色动漫"=>"<div class='video anim'><a href='/detail/35'></a><div>封面</div><div>星桥</div></div>",
        "AGE动漫"=>"<div id='cata_video_list'><div><div><div><div></div><div><h5><a href='/detail/35'>星桥</a></h5></div></div></div></div></div>",
        "girigiri愛動漫"=>"""{"info":{"rows":[{"vod_name":"星桥","vod_id":35}]}}""",
        "xfdmnext"=>"""[{"title":"星桥","id":"35"}]""",
        "AniCh"=>"""{"data":[{"id":35,"title":"星桥","episode":3,"episodesTotal":12}]}""",
        _=>throw new InvalidOperationException()
    };
    static string Detail(SourceCandidate hit,bool newer=false,bool foreign=false){
        if(hit.Source=="AniCh")
            return JsonSerializer.Serialize(new {id=foreign?36:35,title=Title,episode=newer?4:3,episodes_total=12});
        int[] numbers=newer ? new[]{3,4} : new[]{3};
        object payload=hit.Provider switch {
            "七色动漫"=>"<div class='chat'><div class='chat-header anim'><span>主线</span></div>"+
                "<div class='message-container vod-play-list-container'>"+
                string.Concat(numbers.Select(n=>$"<span><a>第{n}話</a></span>"))+"</div></div>",
            "AGE动漫"=>"<ul class='nav nav-pills'><li><button>主线</button></li></ul><div class='tab-content'><ul>"+
                string.Concat(numbers.Select(n=>$"<li><a>EP.{n}</a></li>"))+"</ul></div>",
            "girigiri愛動漫"=>new {info=new {vod_id=35,vod_name=Title,vod_play_from="主线",
                vod_play_url=string.Join("#",numbers.Select(n=>$"{n}$-"))}},
            "xfdmnext"=>new {id="35",title=Title,sources=new[]{new {name="主线",
                episodes=numbers.Select(n=>new {title=$"第{n}集"}).ToArray()}}},
            _=>throw new InvalidOperationException()
        };
        return JsonSerializer.Serialize(new {work=foreign?"36":hit.Link,title=Title,season=1,payload});
    }
    public static Task Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"native-shelf-"+Guid.NewGuid().ToString("N"))).FullName;
        string FileFor(SourceCandidate h)=>Path.Combine(root,h.Source+".json");
        void Test(bool ok,string label)=>check(ok,"原生快照联调 · "+label);
        var dbPath=Path.Combine(root,"offline.db");
        var at=UpdateWindow.Next(DateTimeOffset.UtcNow,0,15,20);
        SourceCandidate[] hits;
        long generation;
        using(var db=new Store(dbPath)){
            db.UpsertLibraryShow(Show,Title,Title,[],"");
            db.SetPermission(Show,"tracking",true);
            foreach(var name in new[]{"七色动漫","AGE动漫","girigiri愛動漫","xfdmnext","AniCh"}){
                var provider=db.SourceProviders().Single(p=>p.Name==name||p.Id==name);
                if(db.ImportSourcePage(provider.Id,Show,1,Search(name))!=1)
                    throw new InvalidDataException(name+" 搜索结果数不符");
                var hit=db.SourceCandidates(Show,1,Title).Single(x=>x.Source==provider.Id);
                db.BindSource(hit,true);
            }
            hits=db.SourceCandidates(Show,1);
            Test(hits.Length==5&&hits.All(h=>h.Bound&&h.Title==Title)&&
                hits[0].Provider=="xfdmnext"&&hits[1] is {Source:"AniCh",Link:"AniCh-35"}&&
                hits[2..].Select(h=>h.Provider).SequenceEqual(["七色动漫","AGE动漫","girigiri愛動漫"]),
                "四种搜索布局和 AniCh 解码响应按来源分别绑定，稀饭、AniCh 优先");
            if(!db.StartOffline(db.Control().Generation,false))throw new InvalidOperationException("离线启动失败");
            generation=db.Control().Generation;
            foreach(var hit in hits){
                string file=FileFor(hit),line=hit.Source=="AniCh"?"更新集":"主线";
                File.WriteAllText(file,Detail(hit,foreign:true));
                bool denied=false;
                try{db.PreviewPack(hit,file,line,-2);}catch(InvalidDataException){denied=true;}
                var raw=Detail(hit);
                File.WriteAllText(file,raw);
                var decoded=Store.DecodeEpisodeSnapshot(hit,raw);
                var report=db.PreviewPack(hit,file,line,-2);
                Test(denied&&decoded.Work==hit.Link&&decoded.Lines is [{Episodes:[3]}]&&
                    decoded.Lines[0].Name==line&&report.Entries is [{Episode:1,Mp4:""}],
                    hit.Provider+"：拒绝同名异作；线路、原集与偏移集一致，未推断其他集");
                db.ArmShelf(hit,file,line,-2,0,15,20,generation,Store.PackDigest(report));
            }
            Test(db.ShelfSchedules().Length==5&&db.SourceRoutes(Show,1).Length==0,"五份授权独立排程，预检不发布线路");
        }
        using(var db=new Store(dbPath)){
            SourceRoute[] Routes()=>db.SourceRoutes(Show,1);
            bool Poll(DateTimeOffset slot,int count){
                for(int i=0;i<count;i++)if(!db.PollShelf(slot,generation))return false;
                return !db.PollShelf(slot,generation);
            }
            Test(Poll(at,5)&&Routes() is [{Provider:"xfdmnext",Episode:1,Original:3,Alternatives:4,Attachment:false}],
                "重开库读取五种详情，无番薯时按稀饭优先合并同集，当日不重放");
            foreach(var hit in hits.Where(h=>h.Source!="AniCh"))File.WriteAllText(FileFor(hit),Detail(hit,newer:true));
            Test(Poll(at.AddDays(1),5)&&Routes() is [{Episode:1,Alternatives:4},{Episode:2,Original:4,Alternatives:3}]&&
                Routes().All(x=>!x.Attachment),"次日四源追加集，备选仅保留已证实的当前集");
            foreach(var hit in hits.Where(h=>h.Source!="AniCh"))File.WriteAllText(FileFor(hit),Detail(hit,foreign:true));
            Test(Poll(at.AddDays(2),5)&&db.ShelfSchedules().Count(x=>x.State=="待复核")==4&&
                Routes() is [{Source:"AniCh",Episode:1,Original:3,Line:"更新集",Attachment:false,Alternatives:0}],
                "主源同名换作品仅撤下相应路线，已核准备选仍可观察");
            var fallback=hits.Single(h=>h.Source=="AniCh");
            File.WriteAllText(FileFor(fallback),Detail(fallback,newer:true));
            Test(Poll(at.AddDays(3),1)&&Routes().Length==0&&db.ShelfSchedules().All(x=>x.State=="待复核"),
                "当前集替换但缺失历史基线时保留待复核，不据总集数补齐");
            Test(db.FeedObservations().Count==0&&db.MirrorJobs().Length==0&&db.Inbox().Count==0&&
                db.Intakes().Count==0&&db.RenderJobs().Count==0&&db.Submissions().Count==0,
                "搜索、分集、排程与切换全程不创建媒体、镜像、接收或投稿任务");
            db.Stop();
        }
        return Task.CompletedTask;
    }
}
