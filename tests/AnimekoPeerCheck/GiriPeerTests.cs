using Xuji.Core;

static class GiriPeerTests {
    internal static async Task Verify(Store db,Action<bool,string> check){
        const int subject=181899;
        const string title="星河夜话",id="AK-girigiri-ai-dongman";
        const string search="""{"code":1,"info":{"rows":[{"vod_name":"星河夜话","vod_id":34}]}}""";
        const string webpage="""
          <div class="anthology-tab"><div class="swiper-wrapper"><a>繁中 <i>4</i></a></div></div>
          <div class="anthology-list"><div class="anthology-list-box"><div class="anthology-list-play">
          <a href="/playGV34-1-1/">PV</a><a href="/playGV34-1-2/">01</a>
          <a href="/playGV34-1-3/">OVA</a><a href="/playGV34-1-4/">02</a></div></div></div>
          """;
        const string body="""
          {"code":1,"info":{"vod_id":34,"vod_name":"星河夜话","vod_play_from":"cht",
          "vod_play_url":"PV$https://example.invalid/a#01$https://example.invalid/b#OVA$https://example.invalid/c#02$https://example.invalid/d"}}
          """;
        var show=db.TrackManualSubject(new(new(subject,title,title,0,2025),2,"","TV","日本","",JapanOrigin.Japan));
        db.SetPermission(show,"download",true);
        db.SetDispatch(new(WorkMode.Prepare,PriorityMode.Normal));
        db.StartDrill();
        var owner=db.Shows().Single(s=>s.Id==show);
        var site=db.SourceProviders().Single(p=>p.Id==id);
        var flow=Store.FlowId("girigiri愛動漫");
        var hit=new SourceCandidate(show,1,flow,"girigiri愛動漫",title,"34","精确",true);
        var native=Store.ReadPublicEpisodes(hit,body);
        check(native.Lines is [{Name:"cht",Episodes:[1,2]}],"Giri 只按正式数字读取分集，PV 和 OVA 不占用集号");
        foreach(var mismatch in new[]{body.Replace(":34",":38"),body.Replace(title,"同名新作"),body.Replace("\"code\":1","\"code\":0")}){
            try{Store.ReadPublicEpisodes(hit,mismatch);throw new Exception("Giri 未拒绝冲突详情");}
            catch(InvalidDataException){}
        }
        check(true,"Giri 原生详情不接受作品编号、标题或返回状态冲突");
        async Task<AnimekoObservation> Probe(string page=webpage,string api=body){
            var remote=new Mock(uri=>(uri.IdnHost,uri.AbsolutePath) switch{
                ("m3u8.girigirilove.com","/api.php/Vod/get_list")=>search,
                ("bg.girigirilove.com","/GV34/")=>page,
                ("m3u8.girigirilove.com","/api.php/Vod/get_detail") when uri.Query=="?vod_id=34"=>api,
                _=>throw new Exception("禁止访问播放、媒体或其他站点")
            });
            using var http=new HttpClient(remote);
            var result=await db.CheckAnimeko(owner,subject,1,site,()=>{},http,default,true);
            if(remote.Count is <2 or >3)throw new Exception($"Giri 查询次数 {remote.Count}，{result.Status}");
            return result;
        }
        bool Unbound()=>db.SourceCandidates(show,1).Length==0&&db.SourceOptions(show,1).Length==0;
        check((await Probe(webpage.Replace("34-1-4/","34-1-3/"))).Episodes is [1,2]&&Unbound(),"Giri 作品一致但真实槽位不符不绑定");
        check((await Probe(webpage.Replace("34-1-4/","35-1-4/"))).Episodes is [1,2]&&Unbound(),"Giri 拒绝另一个作品的分集页");
        check((await Probe(api:body.Replace("cht","chs"))).Episodes is [1,2]&&Unbound(),"不同语言的 Giri 线路不可混用");
        check((await Probe(api:body.Replace("OVA$","02$"))).Episodes is [1,2]&&Unbound(),"Giri 线路重复集号不绑定");
        db.Stop();
        db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),"仅简中",false));
        db.StartDrill();
        check((await Probe()).Episodes is [1,2]&&Unbound(),"用户明确仅简中时，繁中目录不变为正片绑定");
        db.Stop();
        db.SaveEdition(db.PreviewEdition(db.ReadEdition(show,1),"不限",false));
        db.StartDrill();
        var linked=await Probe();
        check(linked.Episodes is [1,2]&&db.SourceCandidates(show,1).SingleOrDefault()==hit&&db.SourceOptions(show,1).Length==0,
            "Giri 同作品标题、槽位和繁中线路对应，仅复用一次搜索，已交给本机正片源复核。"+linked.Status);
        db.Stop();
    }
}
