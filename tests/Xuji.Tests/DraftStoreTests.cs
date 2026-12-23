using Microsoft.Data.Sqlite;
using Xuji.Core;

public static class DraftStoreTests {
    public static void Run(string temp,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"draft-"+Guid.NewGuid().ToString("N"))).FullName;
        var inputs=Directory.CreateDirectory(Path.Combine(root,"inputs")).FullName;
        var source=Path.Combine(inputs,"fixture.bin");
        File.WriteAllText(source,"synthetic input");
        var database=Path.Combine(root,"offline.db");
        bool Blocked(Action action){
            try{action();return false;}
            catch(InvalidOperationException){return true;}
        }
        PostDraft draft;
        long other;
        var file=Path.Combine(root,"first.fixture");
        var second=Path.Combine(root,"second.fixture");
        using(var store=new Store(database)){
            var show=store.EnsureMediaFixture();
            store.StartDrill();
            long Render(string output){
                var id=store.EnqueueRender(show,source,source,output,source,source);
                var job=store.ClaimRender()!;
                File.WriteAllText(output,Path.GetFileName(output));
                store.FinishRender(job,new(output,job.SourceHash,job.TailHash,MediaEngine.Hash(output),new(1,2,2,true,"synthetic")),"");
                return id;
            }
            var first=Render(file);other=Render(second);
            store.Stop();
            store.BindDelivery(first,1,3);
            draft=new(first,1,3,"第 3 集","42","简介\n换行","标签","自制",Path.Combine(root,"cover.jpg"),"12","345",true);
            check(store.LoadDraft(first)==null&&store.LoadDraft(404)==null,"06-33 absent local draft returns null");
            check(Blocked(()=>store.SaveDraft(draft with{Episode=7}))&&Blocked(()=>store.SaveDraft(draft with{RenderId=404})),
                "06-33 missing render and conflicting episode rejected");
            store.SaveDraft(draft);
            store.SaveDraft(new(other,0,0,"未完成","","","","","","","",false));
            check(store.LoadDraft(first,draft.Account)==(draft with{Rights=false})&&store.LoadDraft(other)?.Title=="未完成",
                "06-33 drafts isolated by render; incomplete fields allowed; permission reset");
            draft=draft with{Title="更新 ' 标题",Declaration="转载"};
            store.SaveDraft(draft);
        }
        using var reopened=new Store(database);
        check(reopened.LoadDraft(draft.RenderId,draft.Account)==(draft with{Rights=false}),"06-33 reopen restores edited draft without rights");
        using var raw=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=database,Pooling=false}.ToString());
        raw.Open();
        using(var cmd=raw.CreateCommand()){
            cmd.CommandText="SELECT COUNT(*) FROM post_drafts";
            check(Convert.ToInt32(cmd.ExecuteScalar())==2,"06-33 update never duplicates render");
            cmd.CommandText="SELECT COUNT(*) FROM pragma_table_info('post_drafts') WHERE name IN ('rights','cookies','token','password')";
            check(Convert.ToInt32(cmd.ExecuteScalar())==0,"06-33 schema excludes rights and login fields");
        }
        check(Store.IsSafeDraft(draft)&&Store.IsSafeDraft(draft with{Account=""})&&
            !Store.IsSafeDraft(draft with{Title="Bearer synthetic-not-real"})&&
            !Store.IsSafeDraft(draft with{Description="Cookie: synthetic fixture"})&&
            !Store.IsSafeDraft(draft with{Account="345 "})&&!Store.IsSafeDraft(draft with{Tags="password=not-real"}),
            "06-33 browser and persistence share safe-field validation");
        var a=draft with{Rights=false};
        var b=draft with{Account="789",Title="账号乙",Rights=false};
        var anonymous=draft with{Account="",Title="匿名",Rights=false};
        long row=a.RenderId;
        void Sql(string sql){
            using var cmd=raw.CreateCommand();cmd.CommandText=sql;cmd.ExecuteNonQuery();
        }
        int Count(string sql){
            using var cmd=raw.CreateCommand();cmd.CommandText=sql;return Convert.ToInt32(cmd.ExecuteScalar());
        }
        // Rebuild the original, single-render primary key shape in this fixture only.
        Sql("""
            ALTER TABLE post_drafts RENAME TO fixture_initial;
            CREATE TABLE post_drafts(
              render_id INTEGER PRIMARY KEY, fingerprint TEXT NOT NULL,
              season INTEGER NOT NULL, episode INTEGER NOT NULL, title TEXT NOT NULL,
              category TEXT NOT NULL, description TEXT NOT NULL, tags TEXT NOT NULL,
              declaration TEXT NOT NULL, cover TEXT NOT NULL, collection_id TEXT NOT NULL,
              public_uid TEXT NOT NULL);
            INSERT INTO post_drafts SELECT * FROM fixture_initial;
            """);
        int schema=Count("PRAGMA schema_version");
        Sql("BEGIN IMMEDIATE");
        try{
            check(reopened.LoadDraft(row,a.Account)==a&&reopened.LoadDraft(row)==null&&
                reopened.LoadDraft(row,b.Account)==null&&reopened.LoadDraft(other)?.Account==""&&reopened.LoadDraft(other,a.Account)==null,
                "06-33 legacy lookup is account-exact and works alongside WAL writer");
        }finally{Sql("ROLLBACK");}
        reopened.DeleteDraft(row);
        reopened.DeleteDraft(row,b.Account);
        check(Count("PRAGMA schema_version")==schema&&Count("SELECT count(*) FROM post_drafts")==2,
            "06-33 legacy reads and wrong-account deletes do not migrate");
        check(Blocked(()=>reopened.LoadDraft(row,"0345"))&&Blocked(()=>reopened.DeleteDraft(row," "))&&
            Blocked(()=>reopened.LoadDraft(row,null!))&&reopened.LoadDraft(row,a.Account)==a,
            "06-33 noncanonical UIDs cannot fall back to anonymous");
        var deleteDb=Path.Combine(root,"delete-first.db");
        using(var dest=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=deleteDb,Pooling=false}.ToString())){
            dest.Open();raw.BackupDatabase(dest);
        }
        using(var deleting=new Store(deleteDb)){
            deleting.DeleteDraft(row,a.Account);
            check(deleting.LoadDraft(row,a.Account)==null&&deleting.LoadDraft(other)?.Account=="",
                "06-33 legacy first delete migrates then removes only the requested account");
        }
        using(var afterDelete=new Store(deleteDb)){
            afterDelete.SaveDraft(b);
            check(afterDelete.LoadDraft(row,a.Account)==null&&afterDelete.LoadDraft(row,b.Account)==b,
                "06-33 later writes do not replay a deleted archive entry");
        }
        Sql("UPDATE post_drafts SET fingerprint='stale-fixture' WHERE public_uid='345'");
        check(Blocked(()=>reopened.SaveDraft(a with{Title="duplicate"}))&&
            Count("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='post_drafts_v1_archive'")==0&&
            Count("PRAGMA schema_version")==schema&&Count("SELECT count(*) FROM post_drafts WHERE fingerprint='stale-fixture'")==1,
            "06-33 failed upsert rolls back table rename, copy and new primary key together");
        Sql("UPDATE post_drafts SET fingerprint=(SELECT fingerprint FROM fixture_initial WHERE public_uid='345') WHERE public_uid='345'");
        reopened.SaveDraft(b with{Rights=true});
        check(Count("SELECT count(*) FROM post_drafts_v1_archive")==2&&Count("SELECT count(*) FROM post_drafts")==3&&
            Count("SELECT count(*) FROM pragma_table_info('post_drafts') WHERE pk>0")==2&&
            reopened.LoadDraft(row,a.Account)==a&&reopened.LoadDraft(row,b.Account)==b&&reopened.LoadDraft(row)==null,
            "06-33 successful migration retains original data and separates two public UIDs");
        reopened.SaveDraft(anonymous with{Rights=true});
        using(var secondWindow=new Store(database)){
            var edited=b with{Title="乙的修改"};
            secondWindow.SaveDraft(edited);
            check(reopened.LoadDraft(row)==anonymous&&reopened.LoadDraft(row,"")==anonymous&&
                reopened.LoadDraft(row,a.Account)==a&&reopened.LoadDraft(row,b.Account)==edited,
                "06-33 editing a named draft does not overwrite anonymous or another account");
            reopened.DeleteDraft(row);
            check(secondWindow.LoadDraft(row)==null&&secondWindow.LoadDraft(row,a.Account)==a&&
                secondWindow.LoadDraft(row,b.Account)==edited,"06-33 default delete targets anonymous only");
            secondWindow.DeleteDraft(row,b.Account);
            check(reopened.LoadDraft(row,b.Account)==null&&reopened.LoadDraft(row,a.Account)==a&&
                reopened.LoadDraft(other)!=null,"06-33 explicit UID deletion does not cross accounts or renders");
        }
        check(Blocked(()=>reopened.SaveDraft(draft with{Account="not-a-public-uid"}))&&
            Blocked(()=>reopened.SaveDraft(draft with{Description="Cookie: synthetic placeholder"}))&&
            Blocked(()=>reopened.SaveDraft(draft with{Tags="password=not-real"}))&&
            Blocked(()=>reopened.SaveDraft(draft with{Title="Bearer not-a-real-token"}))&&
            reopened.LoadDraft(draft.RenderId,draft.Account)==(draft with{Rights=false}),"06-33 credential-shaped fields rejected before persistence");
        check(Blocked(()=>reopened.SaveDraft(draft with{Cover="https://example.invalid/demo.jpg"}))&&
            Blocked(()=>reopened.SaveDraft(draft with{Description=new string('x',5001)})),"06-33 remote cover or unbounded draft rejected");
        var original=File.ReadAllBytes(file);
        File.WriteAllBytes(file,new byte[original.Length]);
        check(Blocked(()=>reopened.LoadDraft(draft.RenderId,draft.Account))&&Blocked(()=>reopened.SaveDraft(draft with{Title="不应替换"})),
            "06-33 same-size output mutation prevents restore and update");
        File.WriteAllBytes(file,original);
        check(reopened.LoadDraft(draft.RenderId,draft.Account)==(draft with{Rights=false}),"06-33 failed edit preserves saved version");
        var duplicate=Path.Combine(root,"different.fixture");
        File.Copy(second,duplicate);
        using(var cmd=raw.CreateCommand()){
            cmd.CommandText="UPDATE render_jobs SET output=$0,evidence=$2 WHERE id=$1";
            var evidence=System.Text.Json.JsonSerializer.Deserialize<RenderEvidence>(reopened.RenderJobs().Single(x=>x.Id==other).Evidence)!;
            cmd.Parameters.AddWithValue("$2",System.Text.Json.JsonSerializer.Serialize(evidence with{Output=duplicate}));
            cmd.Parameters.AddWithValue("$0",duplicate);cmd.Parameters.AddWithValue("$1",other);cmd.ExecuteNonQuery();
        }
        check(Blocked(()=>reopened.LoadDraft(other))&&Blocked(()=>reopened.SaveDraft(draft with{RenderId=other,Account=""})),
            "06-33 different output path with matching digest cannot inherit draft");
        reopened.DeleteDraft(other);reopened.DeleteDraft(other);
        check(reopened.LoadDraft(other)==null&&File.Exists(duplicate)&&reopened.LoadDraft(draft.RenderId,draft.Account)!=null,
            "06-33 deleting stale draft leaves media and other drafts intact");
        File.Move(file,file+".archived");
        check(Blocked(()=>reopened.LoadDraft(draft.RenderId,draft.Account)),"06-33 missing movie cannot silently restore draft");
        reopened.DeleteDraft(draft.RenderId,draft.Account);
        check(reopened.LoadDraft(draft.RenderId,draft.Account)==null&&reopened.Control().Intent=="stopped"&&
            !reopened.Shows().Single().Upload&&reopened.Submissions().Count==0&&reopened.Transfers().Count==0,
            "06-33 local drafts never authorize, submit, transfer or start queues");
    }
}
