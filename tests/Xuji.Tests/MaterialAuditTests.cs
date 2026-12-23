using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using System.Text.Json;
using Xuji.Core;

public static class MaterialAuditTests {
    public static async Task Run(string temp,Action<bool,string> check){
        var home=Directory.CreateDirectory(Path.Combine(temp,"audit-"+Guid.NewGuid().ToString("N"))).FullName;
        var database=Path.Combine(home,"fixture.db");
        const string show="abc",other="xyz",url="https://media.example.invalid/one.mp4";
        using var db=new Store(database);
        using var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
        raw.Open();
        void Sql(string sql,params object[] values){
            using var cmd=raw.CreateCommand();cmd.CommandText=sql;
            for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]);
            cmd.ExecuteNonQuery();
        }
        long Read(string sql){
            using var cmd=raw.CreateCommand();cmd.CommandText=sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
        var files=new Dictionary<string,string>();
        string Make(string path,string content){
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,content);
            files.Add(path,content);
            return path;
        }
        static string Key(object value)=>Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)))[..32];
        static string Hash(string file)=>MediaEngine.Hash(file);
        foreach(string id in new[]{show,other}){
            db.UpsertLibraryShow(id,id,id,[],"");
            db.SetPermission(id,"tracking",true);db.SetPermission(id,"download",true);db.SetPermission(id,"upload",true);
        }
        var version=Read("PRAGMA schema_version");
        check((await db.AuditMaterials(show)).Lines.Length==0&&version==Read("PRAGMA schema_version"),
            "02-14 opening an empty material audit never initializes queues or changes schema");
        bool unknown=false;
        try{db.PauseMaterials("missing");}catch(InvalidOperationException){unknown=true;}
        check(unknown&&db.Shows().All(x=>x.Tracking&&x.Download&&x.Upload),"02-14 unknown show cannot pause the library");

        db.StartDrill();var control=db.Control();
        db.FeedObservations();db.Intakes();db.Inbox();db.Transfers();
        Sql("CREATE TABLE feed_receipt(episode_key TEXT PRIMARY KEY,request_key TEXT NOT NULL,digest TEXT NOT NULL,bytes INTEGER NOT NULL)");
        var key=Key(new{Show=show,Season=1,Episode=1});
        var attachment=Key(new{AbsoluteUri=url,Sha256=(string?)null,Length=(long?)null});
        string FeedFolder(string k)=>Path.Combine(home,"feed-downloads",k);
        var downloaded=Make(Path.Combine(FeedFolder(key),"source.mp4"),"synthetic feed");
        var part=Make(Path.Combine(FeedFolder(key),attachment+".part"),"partial");
        var stray=Make(Path.Combine(FeedFolder(Key(new{Show=show,Season=1,Episode=2})),"source.mp4"),"unproven");
        Sql("INSERT INTO feed_observation VALUES('rss',$0,1,1,'one',$1,1),('rss',$0,1,2,'two',$1,2),('rss',$2,1,9,'other',$1,3)",show,url,other);
        Sql("INSERT INTO feed_receipt VALUES($0,$1,$2,$3)",key,attachment,Hash(downloaded),files[downloaded].Length);
        var source=Make(Path.Combine(home,"inbox","abc-S01E03.mp4"),"original");
        var tail=Make(Path.Combine(home,"inbox","tail.mp4"),"tail");
        var folder=Path.Combine(home,"offline-intake",Guid.NewGuid().ToString("N"));
        var local=Make(Path.Combine(folder,"input","source.mp4"),"original");
        var output=Path.Combine(folder,"render","result.mp4");
        var renderId=db.EnqueueRender(show,local,tail,output,source,tail);
        var render=db.ClaimRender()!;
        Make(output,"rendered");
        db.FinishRender(render,new(output,Hash(local),Hash(tail),Hash(output),new(1,8,8,true,"fixture")),"");
        Sql("""
            INSERT INTO local_intake(id,site,show_id,season,episode,source,tail,local_file,output,encoder,
              digest,tail_hash,size,bind,state,first_seen,render_id)
            VALUES(1,'site',$0,1,3,$1,$2,$3,$4,$1,$5,$6,8,0,'ready',0,$7)
            """,show,source,tail,local,output,Hash(source),Hash(tail),renderId);
        Sql("""
            INSERT INTO local_inbox(id,site,show_id,season,episode,kind,first_seen,folder,tail,tail_hash,bind,generation,state,note,intake_id)
            VALUES(1,'site',$0,1,3,'gap',1,$1,$2,$3,0,$4,'已交接','',1)
            """,show,Path.GetDirectoryName(source)!,tail,Hash(tail),control.Generation);
        var original=Make(Path.Combine(home,"external","manual.mp4"),"manual");
        var queue=Path.Combine(home,"offline-intake",Guid.NewGuid().ToString("N"));
        var expected=Path.Combine(queue,"input","source.mp4");
        var partial=Make(expected+".part","prefix");
        Sql("""
            INSERT INTO local_intake(id,site,show_id,season,episode,source,tail,local_file,output,encoder,
              digest,tail_hash,size,bind,state,first_seen)
            VALUES(2,'site',$0,1,4,$1,$2,$3,$4,$1,$5,$6,6,0,'queued',0)
            """,show,original,tail,expected,Path.Combine(queue,"render","result.mp4"),Hash(original),Hash(tail));
        var submitted=db.BeginOfflineSubmission("local",show,1,3,"v",control.Generation);
        db.AcceptOfflineReceipt(submitted.Attempt,123,"BV0000000123",DateTimeOffset.UtcNow);
        var pending=db.BeginOfflineSubmission("local",show,1,4,"v",control.Generation);
        db.MarkSubmissionUnknown(pending.Attempt);
        version=Read("PRAGMA schema_version");
        var first=await db.AuditMaterials(show);
        MaterialLine At(string path)=>first.Lines.Single(x=>x.Path==path);
        check(first.Show==show&&first.Tracking&&first.Download&&first.Upload&&first.Lines.All(x=>x.Episode!=9)&&
            !JsonSerializer.Serialize(first).Contains(url)&&version==Read("PRAGMA schema_version"),
            "02-14 read-only by show; no foreign rows or attachment URLs disclosed");
        check(At(downloaded) is {Kind:"新下载",Added:true,Manual:false}&&At(downloaded).Digest==Hash(downloaded)&&
            At(downloaded).Bytes==files[downloaded].Length&&At(stray) is {Added:false,Manual:true},
            "02-14 only a source-bound matching receipt and actual bytes prove a new download");
        check(At(local) is {Kind:"受管副本",Added:true,Manual:false}&&At(output) is {Kind:"成片",Added:true,Manual:false}&&
            At(output).Digest==Hash(output)&&At(output).Episode==3,"02-14 linked managed copy and completed movie have independent proofs");
        check(At(source).Origin.Contains("批量收件")&&!At(source).Added&&At(original).Origin.Contains("手动接收")&&
            !At(original).Added&&first.Lines.Where(x=>x.Path==tail).Count(x=>!x.Added&&x.Kind=="尾段")==2,
            "02-14 original manual, bulk inputs and shared tail never promoted to new assets");
        check(At(part) is {Kind:"分片",Manual:true,Added:false}&&At(partial) is {Kind:"分片",Manual:true,Added:false}&&
            At(expected) is {Manual:true,Bytes:null}&&At(partial).Digest==Hash(partial),
            "02-14 interrupted feed and local copy remain protected and visibly incomplete");
        check(first.Lines.Any(x=>x.Status=="已有回执"&&x.Episode==3)&&first.Lines.Any(x=>x.Status=="投稿未决"&&x.Episode==4&&x.Manual)&&
            first.Advice.Contains("缺项"),"02-14 receipts and unresolved attempts are not permission to retry");
        db.PauseMaterials(show);db.PauseMaterials(show);
        using var reopened=new Store(database);
        var paused=await reopened.AuditMaterials(show);
        check(!paused.Tracking&&!paused.Download&&!paused.Upload&&paused.Lines.SequenceEqual(first.Lines)&&
            reopened.Shows().Single(x=>x.Id==other) is {Tracking:true,Download:true,Upload:true}&&db.Control()==control&&
            db.Events().Count(x=>x.Kind=="MATERIAL_PAUSED"&&x.Detail==show)==1,
            "02-14 per-show pause is atomic and idempotent; tracking remains available after restart");
        check(db.Intakes().Count==2&&db.Submissions().Count==2&&files.All(x=>File.ReadAllText(x.Key)==x.Value),
            "02-14 pause preserves original media, work items, fragments and receipts");
        File.WriteAllText(downloaded,"synthetic fake");File.WriteAllText(local,"changed size");
        var changed=await reopened.AuditMaterials(show);
        check(changed.Lines.Single(x=>x.Path==downloaded) is {Manual:true,Added:false,Status:"指纹不符"}&&
            changed.Lines.Single(x=>x.Path==local) is {Manual:true,Added:false,Status:"大小不符"},
            "02-14 same-size tamper and changed length are diagnosed separately");
        File.WriteAllText(downloaded,files[downloaded]);File.WriteAllText(local,files[local]);
        Sql("UPDATE feed_receipt SET request_key='different'");Sql("UPDATE render_jobs SET evidence='not-json'");
        Sql("UPDATE local_intake SET source='https://example.invalid/private.mp4' WHERE id=2");
        File.Move(tail,tail+".saved");
        var corrupt=await reopened.AuditMaterials(show);
        check(corrupt.Lines.Single(x=>x.Path==downloaded) is {Manual:true,Added:false}&&
            corrupt.Lines.Single(x=>x.Path==output) is {Manual:true,Added:false}&&
            corrupt.Lines.Any(x=>x.Kind=="尾段"&&x.Status=="文件缺失")&&
            corrupt.Lines.Any(x=>x.Status=="路径或访问异常"&&x.Path==""),
            "02-14 changed attachment, invalid evidence, missing tail and nonlocal input fail closed");
        bool cancelled=false;
        try{await reopened.AuditMaterials(show,new CancellationToken(true));}catch(OperationCanceledException){cancelled=true;}
        check(cancelled&&db.Control()==control&&db.Shows().Single(x=>x.Id==show) is {Tracking:false,Download:false,Upload:false},
            "02-14 canceled and repeated audits neither grant permissions nor switch global intent");
    }
}
