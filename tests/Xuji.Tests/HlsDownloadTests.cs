using Xuji.Core;

public static class HlsDownloadTests {
    public static void Run(Action<bool,string> check){
        void Test(bool ok,string label)=>check(ok,"播放清单 · "+label);
        void Deny(string text,string why){
            try{HlsManifest.Parse(new Uri("https://cdn.example.com/a/1.m3u8"),text);}
            catch(InvalidDataException){Test(true,why);return;}
            Test(false,why);
        }
        const string media="#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:10\n#EXTINF:9.5,\n0.ts\n#EXTINF:8.5,\n1.ts\n#EXT-X-ENDLIST\n";
        var ok=HlsManifest.Parse(new Uri("https://cdn.example.com/a/1.m3u8"),media);
        Test(ok.Segments.Length==2&&ok.Variants.Length==0&&Math.Abs(ok.Seconds-18)<0.001&&
            ok.Segments[1].Uri.AbsoluteUri=="https://cdn.example.com/a/1.ts","顺序分片与总时长");
        var cut=HlsManifest.Parse(new Uri("https://cdn.example.com/a/1.m3u8"),
            media.Replace("#EXTINF:8.5,","#EXT-X-DISCONTINUITY\n#EXTINF:8.5,"));
        Test(!ok.Discontinuous&&cut.Discontinuous,"区分连续时间戳与分段重置");
        Test(HlsDownload.ContinuousClock((1L<<33)-90000,90000,2)&&
            !HlsDownload.ContinuousClock(90000,90000,2)&&!HlsDownload.ContinuousClock(90000,0,2),"正常时钟回绕、重复与重置");
        Test(HlsDownload.VideoClock(new byte[188*3])==null,"无合法视频时间戳时不假定连续");
        var master=HlsManifest.Parse(new Uri("https://cdn.example.com/a/1.m3u8"),
            "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2400000\nhttps://cdn2.example.com/high.m3u8\n#EXT-X-ENDLIST\n");
        Test(master.Variants.Length==2&&master.Variants[1].Bandwidth==2400000&&
            master.Variants[1].Uri.Host=="cdn2.example.com"&&master.Segments.Length==0,"清晰度列表与绝对地址");
        var map=HlsManifest.Parse(new Uri("https://cdn.example.com/a/1.m3u8"),
            "#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4\"\n#EXTINF:4,\n0.m4s\n#EXT-X-ENDLIST\n");
        Test(map.Map?.AbsoluteUri=="https://cdn.example.com/a/init.mp4"&&map.Segments.Length==1,"初始化片段");
        Deny(media.Replace("#EXT-X-ENDLIST\n",""),"未结束的直播列表");
        Deny(media.Replace("#EXTINF:9.5,","#EXT-X-KEY:METHOD=AES-128,URI=\"k\""),"加密流");
        Deny(media.Replace("0.ts","http://cdn.example.com/a/0.ts"),"非 HTTPS 分片");
        Deny(media.Replace("0.ts","https://127.0.0.1/a/0.ts"),"内网地址");
        Deny(media.Replace("0.ts","https://user:pw@cdn.example.com/a/0.ts"),"带凭据地址");
        Deny(media.Replace("0.ts","https://cdn.example.com:8443/a/0.ts"),"非标准端口");
        Deny("#EXTM3U\n#EXT-X-ENDLIST\n","空清单");
        Deny(media.Replace("#EXT-X-VERSION:3","#EXT-X-BYTERANGE:100"),"不支持的标签");
        Deny(media.Replace("0.ts","0.ts\n#EXTINF:1,"),"地址后缺少时长");
        Deny("not a playlist","非清单文本");
        try{HlsManifest.Parse(new Uri("http://cdn.example.com/a/1.m3u8"),media);Test(false,"非 HTTPS 清单");}
        catch(InvalidDataException){Test(true,"非 HTTPS 清单");}
    }
}
