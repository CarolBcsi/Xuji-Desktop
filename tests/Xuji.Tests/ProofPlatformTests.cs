using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class ProofPlatformTests {
    public static async Task Run(ProofSandbox box,Action<bool,string> check){
        // Never open the Worker's actual ledger or sidecar in this suite.
        var directory=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(box.Database)!,
            "只读 平台-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(directory,"unit.db");
        var platform=database+".simulated-platform.db";
        const string account="fixture-local",attempt="demo-id",digest="CC11";
        void Test(bool ok,string text)=>check(ok,"交付平台 · "+text);
        static bool Throws<T>(Action action) where T:Exception{
            try{action();return false;}catch(T){return true;}
        }
        OfflineReceipt[] Read()=>ProofPlatform.Read(database,account,attempt);
        ProofBlock[] Blocks()=>ProofPlatform.Blocks(database,digest);
        string[] Files()=>Directory.GetFileSystemEntries(directory).Order().ToArray();
        Test(Throws<FileNotFoundException>(()=>Read())&&Throws<FileNotFoundException>(()=>Blocks())&&
            Files().Length==0,"缺少独立凭据库时两类核对均停止，不创建主库、平台库或旁文件");
        var cancelled=new CancellationToken(true);
        Test(Throws<OperationCanceledException>(()=>ProofPlatform.Read(database,account,attempt,cancelled))&&
            Throws<OperationCanceledException>(()=>ProofPlatform.Blocks(database,digest,cancelled))&&
            Files().Length==0,"取消优先于打开凭据库，未启动任何读写");
        var invalid=new[]{"unit.db",Path.Combine(directory,".","unit.db"),database+":alias"};
        Test(invalid.All(path=>Throws<InvalidDataException>(()=>ProofPlatform.Read(path,account,attempt))&&
            Throws<InvalidDataException>(()=>ProofPlatform.Blocks(path,digest)))&&Files().Length==0,
            "相对路径、未规范路径和附加流不能代替本机主库路径");

        var hash=new string('B',64);
        using(var writer=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=platform,Pooling=false,Cache=SqliteCacheMode.Private
        }.ToString())){
            await writer.OpenAsync();
            void Exec(string sql){
                using var c=writer.CreateCommand();
                c.CommandText=sql;c.ExecuteNonQuery();
            }
            Exec("""
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                CREATE VIEW fixture_receipts AS SELECT 1 AS id;
                CREATE TABLE fixture_blocks(digest TEXT);
                """);
            var walFiles=Files();
            Test(Throws<InvalidDataException>(()=>Read())&&Throws<InvalidDataException>(()=>Blocks())&&
                walFiles.SequenceEqual(Files()),"拒绝视图冒充回执表和缺列分块表，不修复或补写错误结构");
            Exec($"""
                DROP VIEW fixture_receipts;
                DROP TABLE fixture_blocks;
                CREATE TABLE fixture_receipts(id INTEGER PRIMARY KEY,account TEXT COLLATE NOCASE,
                    attempt TEXT COLLATE NOCASE,completed TEXT);
                CREATE TABLE fixture_blocks(digest TEXT COLLATE NOCASE,offset_bytes INTEGER,length INTEGER,sha TEXT);
                INSERT INTO fixture_receipts VALUES(1,'{account}','{attempt}','2026-01-01T16:05:00.0000000+00:00');
                INSERT INTO fixture_blocks VALUES('{digest}',5,2,'{hash}'),('{digest}',0,5,'{hash}');
                """);
            var log=new FileInfo(platform+"-wal");
            Test(log.Exists&&log.Length>0&&Read() is [{Aid:1000001,Bvid:"BV0001000001"}]&&
                Blocks().SequenceEqual([new ProofBlock(0,5,hash),new ProofBlock(5,2,hash)])&&
                walFiles.SequenceEqual(Files()),"写连接未关闭时读取已提交的 WAL 回执，分块按偏移排序且文件清单不变");
            Test(ProofPlatform.Read(database,account.ToUpperInvariant(),attempt).Length==0&&
                ProofPlatform.Read(database,account,attempt.ToUpperInvariant()).Length==0&&
                ProofPlatform.Blocks(database,digest.ToLowerInvariant()).Length==0,
                "即使源列忽略大小写，账号、尝试与摘要仍须逐字相符");
            Exec("""
                BEGIN IMMEDIATE;
                INSERT INTO fixture_receipts SELECT 2,account,attempt,completed FROM fixture_receipts WHERE id=1;
                INSERT INTO fixture_blocks SELECT * FROM fixture_blocks WHERE offset_bytes=0;
                """);
            Test(Read().Length==1&&Blocks().Length==2,"隔离写连接尚未提交的回执和分块，不将草稿当作受理");
            Exec("COMMIT");
            Test(Read().Select(x=>x.Aid).Order().SequenceEqual([1000001L,1000002L])&&
                Blocks().Count(b=>b.Offset==0)==2,"提交后保留多条命中及重叠分块，交上层拒绝歧义");
            Exec("UPDATE fixture_receipts SET completed='bad' WHERE id=2; UPDATE fixture_blocks SET length=-1 WHERE offset_bytes=5;");
            Test(Throws<InvalidDataException>(()=>Read())&&Throws<InvalidDataException>(()=>Blocks()),
                "一条时间损坏或分块长度异常即拒绝整组，不返回部分有效记录");
            Exec("DELETE FROM fixture_receipts WHERE id=2; UPDATE fixture_blocks SET length=2 WHERE offset_bytes=5;");
        }
        var before=Files();
        var bytes=await File.ReadAllBytesAsync(platform);
        Test(before.SequenceEqual([platform])&&Read().Single().Aid==1000001&&Blocks().Length==3&&
            Files().SequenceEqual(before)&&Enumerable.SequenceEqual(bytes,await File.ReadAllBytesAsync(platform)),
            "关闭写连接后只读检查点，原有字节一致，不创建 WAL、共享内存或主库");
    }
}
