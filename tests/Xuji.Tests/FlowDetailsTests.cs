using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xuji.Core;

public static class FlowDetailsTests
{
    public static Task Run(string temp,Action<bool,string> check)
    {
        void Test(bool ok,string label)=>check(ok,"AnimeFlow 分集 · "+label);
        static SourceCandidate Hit(string provider,string work="41")=>
            new("Show41",2,"AF"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(provider.ToUpperInvariant())))[..16],
                provider,"星桥",work,"精确",true);
        static string Wrap(SourceCandidate hit,object payload)=>
            JsonSerializer.Serialize(new {work=hit.Link,title=hit.Title,season=hit.Season,payload});
        void Deny(SourceCandidate hit,string raw,string why){
            try{FlowDetails.Parse(hit,raw);}
            catch(InvalidDataException){Test(true,why);return;}
            Test(false,why);
        }

        var seven=Hit("七色动漫","https://example.invalid/detail/41");
        const string chat="""
            <div class='chat'><div class='chat-header anim'><span> 线路Ａ </span></div>
            <div class='message-container vod-play-list-container'>
            <span><a>第０３話</a></span><span><a>第 1 集</a></span><a>99</a></div></div>
            """;
        var one=FlowDetails.Parse(seven,Wrap(seven,chat));
        Test(one.Lines is [{Name:"线路A"}]&&one.Lines[0].Episodes.SequenceEqual([1,3]),"七色按容器、直系锚点和全角正片标签读取");
        var age=Hit("AGE动漫",seven.Link);
        const string tabs="""
            <ul class='nav nav-pills'><li><button>主线</button></li><li><button>备线</button></li></ul>
            <div class='tab-content'><div><ul><li><a>EP. 4</a></li><li><a>PV</a></li></ul></div>
            <div><ul><li><a>02</a></li></ul></div></div>
            """;
        var two=FlowDetails.Parse(age,Wrap(age,tabs));
        Test(two.Lines is [{Name:"主线",Episodes:[4]},{Name:"备线",Episodes:[2]}],"AGE 按标签顺序对应多线路");
        var agePublic=Hit("AGE动漫","https://www.agedm.io/voddetail/41.html");
        var ageDetail=Store.ReadPublicEpisodes(agePublic,"<html><head><title>星桥 - AGE动漫</title></head><body><h1>星桥</h1>"+tabs);
        Test(Store.SupportsPublicEpisodes("AGE动漫")&&ageDetail.Lines.Length==two.Lines.Length&&
            ageDetail.Lines.Zip(two.Lines).All(pair=>pair.First.Name==pair.Second.Name&&
                pair.First.Episodes.SequenceEqual(pair.Second.Episodes)),"AGE 公开详情入口核对作品标题并读取全部线路");
        Deny(age,Wrap(age,tabs.Replace("<button>备线</button>","")),"线路名称与内容数不符时阻断");
        Deny(age,Wrap(age,tabs.Replace("备线","主线")),"同名线路不可混入");
        Deny(age,Wrap(age,chat),"拒绝不匹配的页面结构");

        var fan=Hit("Fantuan","https://acgfta.com/anime/41");
        const string page="<h1>星桥</h1><ul class='ft-line-tabs'><button class='ft-line-tab'>主线</button></ul>"+
            "<div class='ft-ep-pane'><a href='/anime/41/play/10/3'>第2集</a></div>";
        var route=new SourceRoute(fan.Show,2,4,fan.Source,fan.Provider,fan.Title,"",0,false){Line="主线",Original=2};
        Test(Store.ResolveFlowPage(fan,page,route).AbsolutePath=="/anime/41/play/10/3","保留网站实际线路与位置，使用偏移前集号");
        foreach(var bad in new[]{"https://example.org/anime/41/play/10/3","/anime/42/play/10/3"}){
            bool denied=false;
            try{Store.ResolveFlowPage(fan,page.Replace("/anime/41/play/10/3",bad),route);}
            catch(InvalidDataException){denied=true;}
            Test(denied,"拒绝跨站或跨作品的播放链接");
        }
        var flower=Hit("花子动漫");
        var flowerBody=new{data=new{vodId=41,vodName="星桥",playSources=new[]{new{sourceName="主线",episodes=new[]{new{name="第3话"}}}}}};
        Test(Store.ReadPublicEpisodes(flower,JsonSerializer.Serialize(flowerBody)).Lines is [{Name:"主线",Episodes:[3]}],"花子嵌套线路与分集标签");
        var giri=Hit("girigiri愛動漫");
        static object Giri(string labels)=>new {info=new {vod_id=41,vod_name="星桥",vod_play_from="甲$$$乙",vod_play_url=labels}};
        var three=FlowDetails.Parse(giri,Wrap(giri,Giri("03$-#第1集$-$$$EP2$-#SP1$-")));
        Test(three.Lines is [{Name:"甲",Episodes:[1,3]},{Name:"乙",Episodes:[2]}],"girigiri 分隔线路与正片标签");
        Deny(giri,Wrap(giri,Giri("01$-")),"分隔线路数不一致");
        Deny(giri,Wrap(giri,Giri("01$$$02$-")),"不把缺失字段的集号当成有效记录");
        Deny(giri,Wrap(giri,Giri("1$-#EP01$-$$$2$-")),"拒绝归一化后重复的集号");
        Deny(giri,Wrap(giri,Giri("1$-$$$0$-#SP2$-#12.5$-#1-3$-")),"全是非正片的线路不产生假更新");
        var nested=Hit("xfdmnext");
        var body=new {id="41",title="星桥",sources=new[]{new {name="主线",episodes=new[]{new {title="第2話"},new {title="第3话"}}}}};
        var json=Wrap(nested,body);
        var four=FlowDetails.Parse(nested,"\uFEFF"+json);
        var entries=four.Select(nested,"主线",1).Entries;
        Test(entries.Select(e=>e.Episode).SequenceEqual([3,4])&&entries.All(e=>e.Mp4==""&&e.Source==nested.Source),"xfdmnext 仅传观察元数据至偏移映射");
        Deny(nested,json.Replace("\"id\":\"41\"","\"id\":\"51\""),"拒绝详情内部作品冲突");
        Deny(nested,json.Replace("\"season\":2","\"season\":1,\"season\":2"),"拒绝重复字段");
        Deny(nested,json.Replace("\"episodes\"","\"items\""),"拒绝缺失分集列表");
        Deny(nested with {Season=1},json,"拒绝跨季");
        Deny(nested with {Link="42"},json,"拒绝同名异作");
        Deny(nested with {Title="星河"},json,"拒绝同标识异名");
        Deny(nested with {Bound=false},json,"拒绝未确认绑定");
        Deny(nested with {Source=giri.Source},json,"拒绝伪装为另一来源");
        Deny(nested,JsonSerializer.Serialize(body),"无本地身份外壳时不自动绑定");
        Deny(nested,new string('界',1500000),"按 UTF-8 字节限制导入");
        return Task.CompletedTask;
    }
}
