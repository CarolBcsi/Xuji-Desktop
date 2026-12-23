using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ProofPathTests {
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        void Test(bool ok,string text)=>check(ok,"交付长路径 · "+text);
        const string leaf="offline.db",account="fixture-local",attempt="long-path-first";
        var root=Directory.CreateTempSubdirectory("xuji-proof-");
        try{
            var directory=root.FullName;
            // Leave at least two characters for the next separator and segment.
            int gap=197-Path.Combine(directory,leaf).Length;
            if(gap<0||gap==1)throw new IOException("临时目录太长，不能构造 197 字符主库路径。");
            while(gap>0){
                int length=gap<=33?gap-1:Math.Min(32,gap-3);
                directory=Path.Combine(directory,new string('p',length));
                gap-=length+1;
            }
            Directory.CreateDirectory(directory);
            var database=Path.Combine(directory,leaf);
            var platform=database+".simulated-platform.db";
            using(var main=new Store(database,pooling:false)){
                Test(Path.IsPathFullyQualified(database)&&database.Length==197&&
                    main.Control()==("stopped",0L)&&!File.Exists(platform),
                    "197 字符主库独立初始化，未预建平台库");
            }
            var initial=File.ReadAllBytes(database);
            var backend=new DurableOfflinePlatform(platform);
            OfflineReceipt receipt;
            try{
                receipt=await backend.Submit(account,attempt,CancellationToken.None);
            }finally{
                // Match Store.OpenStore's pool key; never clear other tests' pools.
                using var key=new SqliteConnection(new SqliteConnectionStringBuilder{
                    DataSource=platform,Mode=SqliteOpenMode.ReadWrite,Pooling=true,DefaultTimeout=5
                }.ToString());
                SqliteConnection.ClearPool(key);
            }
            Test(backend.SubmitCalls==1&&receipt.Code==0&&receipt.Aid==1000001&&
                receipt.Account==account&&receipt.Attempt==attempt&&new FileInfo(platform).Length>0,
                "首次模拟受理直接创建独立平台库并返回首条凭据");
            using(var reopened=new Store(platform,pooling:false)){
                Test(reopened.FindFixtureReceipt(account,attempt)==receipt,
                    "关闭后从非池化连接重开平台库，凭据完整一致");
            }
            Test(ProofPlatform.Read(database,account,attempt).SequenceEqual(new[]{receipt})&&
                ProofPlatform.Read(database,account,"not-submitted").Length==0,
                "从主库路径只读回查精确命中，未知尝试无结果");
            Test(initial.SequenceEqual(File.ReadAllBytes(database))&&
                !Directory.EnumerateFiles(directory,"*.partial*").Any(),
                "主库逐字节不变，无临时库或关联日志残留");
        }finally{
            root.Delete(recursive:true);
        }
    }
}
