using Xuji.Core;
internal static class NetworkChecks {
    sealed class Reply(int code):HttpMessageHandler {
        public int Count;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct){
            Count++;return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)code){RequestMessage=r});
        }
    }
    public static async Task Run(string age){
        RuntimePaths.TestDirectory=Directory.CreateTempSubdirectory("xuji-net").FullName;
        if(SourceNetwork.Mode!="自动")throw new Exception("新安装未使用自动网络");
        Console.WriteLine("PASS 新安装自动选择连接，用户已保存的模式优先");
        foreach(var (mode,status,a,b) in new[]{("自动",502,1,2),("自动",403,2,0),("自动",429,2,0),("系统代理",502,2,0),("直连",200,0,2)}){
            SourceNetwork.Mode=mode;
            if(SourceNetwork.Mode!=mode)throw new Exception("未保留已选网络模式");
            var sys=new Reply(status);var plain=new Reply(200);
            using var client=new HttpClient(new SourceNetwork(sys,plain));
            for(int n=0;n<2;n++){using var response=await client.GetAsync("https://source.example/test");}
            if(sys.Count!=a||plain.Count!=b)throw new Exception(mode);
            Console.WriteLine($"PASS {mode} HTTP {status} system={a} direct={b}");
        }
        var hits=AnimeFlowProfiles.ReadResults(AnimeFlowProfiles.OfflineLayout("AGE动漫")!,File.ReadAllText(age));
        Console.WriteLine(string.Join(" ",hits.Select(h=>h.Link)));
        if(hits.Single().Link!="https://www.agedm.io/detail/20260287")throw new Exception("AGE");
    }
}
