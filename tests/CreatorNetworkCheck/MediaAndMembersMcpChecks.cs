using Microsoft.Data.Sqlite;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static partial class Program {
    static async Task MediaAndMembersMcpChecks(){
        string? previous=RuntimePaths.TestDirectory;
        // Keep media fixtures off C: and outside the project's legacy-marked ancestry.
        string tempRoot=System.IO.Path.GetFullPath(@"E:\Snow Output\.tmp-xuji-tests");
        string tempPath=System.IO.Path.GetFullPath(System.IO.Path.Combine(tempRoot,"CreatorNetwork-Media-"+Guid.NewGuid().ToString("N")));
        RuntimePaths.TestDirectory=System.IO.Directory.CreateDirectory(tempPath).FullName;
        var pane=new CreatorWorkspace();
        using var remote=new DirectoryFixture();
        using var creator=new NativeCreator(remote,remote);
        static JsonElement Snapshot(CreatorReply reply)=>JsonSerializer.SerializeToElement(reply.Snapshot,JsonSerializerOptions.Web);
        async Task<CreatorReply> Call(string operation,object arguments){
            var args=JsonSerializer.SerializeToElement(arguments);
            return await pane.HandleCommandAsync(CreatorControlProtocol.Encode(operation,args));
        }
        async Task<CreatorReply> Raw(string operation,string arguments){
            using var json=JsonDocument.Parse(arguments);
            return await pane.HandleCommandAsync(CreatorControlProtocol.Encode(operation,json.RootElement));
        }
        try{
            using(var db=new Store(RuntimePaths.Database))db.Stop();
            var initial=await Call("get_media_paths",new{});
            string version=Snapshot(initial).GetProperty("expected_version").GetString()!;
            Check(initial.Ok&&version.Length==64&&Snapshot(initial).GetProperty("download").GetString()!.StartsWith(RuntimePaths.TestDirectory),
                "media path command reaches the native getter with isolated settings and a version");
            string download=System.IO.Path.Combine(RuntimePaths.TestDirectory!,"raw");
            string output=System.IO.Path.Combine(RuntimePaths.TestDirectory!,"rendered");
            var saved=await Call("set_media_paths",new{expected_version=version,download,output});
            var readback=Snapshot(await Call("get_media_paths",new{}));
            string updated=readback.GetProperty("expected_version").GetString()!;
            Check(saved.Ok&&updated!=version&&readback.GetProperty("download").GetString()==download&&
                readback.GetProperty("output").GetString()==output&&System.IO.Directory.Exists(download)&&System.IO.Directory.Exists(output),
                "native path write is persisted and its exact values are read back");
            Check(!(await Call("set_media_paths",new{expected_version=version,download,output})).Ok&&
                (await Call("set_media_paths",new{expected_version=version,download,output})).State=="stale",
                "stale path version is rejected before changing saved folders");
            foreach(var bad in new[]{new{download=@"C:\temp\raw",output},new{download,output=download},
                new{download,output=System.IO.Path.Combine(download,"nested")}}){
                var invalid=await Call("set_media_paths",new{expected_version=updated,bad.download,bad.output});
                Check(!invalid.Ok&&invalid.State=="invalid","C drive and overlapping media folders are rejected");
            }
            foreach(string flag in new[]{"startRequested","waitingForFlow","controlling"}){
                Set(pane,flag,true);
                try{var blocked=await Call("set_media_paths",new{expected_version=updated,download,output});
                    Check(!blocked.Ok&&blocked.State=="blocked","pending or active workflow blocks path mutation: "+flag);}
                finally{Set(pane,flag,false);}
            }
            using(var db=new Store(RuntimePaths.Database))db.StartDrill();
            Check((await Call("set_media_paths",new{expected_version=updated,download,output})).State=="blocked",
                "durable active worker intent independently blocks path mutation");
            using(var db=new Store(RuntimePaths.Database))db.Stop();
            Check((await Raw("get_media_paths","{\"extra\":true}")).State=="invalid"&&
                (await Raw("set_media_paths","{}")).State=="invalid"&&
                (await Raw("get_media_paths","{\"extra\":1,\"extra\":2}")).State=="invalid",
                "path commands reject missing, extra and duplicate arguments through real command dispatch");
            Check((await Call("list_creator_collection_members",new{collection_id=72,offset=0,limit=20})).State=="loginRequired",
                "collection members require the current desktop account");
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Account))!.SetValue(creator,new NativeIdentity(99,"fixture"));
            Set(pane,"client",creator);
            Check((await Call("list_creator_collection_members",new{collection_id=72,offset=0,limit=20})).State=="notSynced",
                "missing directory is not reported as an empty collection");
            DirectoryVideo Video(long aid,int episode)=>new(aid,$"BV1xx411{aid:D4}","作品 第"+episode+"话",0,"");
            var group=new DirectorySeason(72,"作品",0,4,[301,310,302,312],true);
            var directory=new CreatorDirectory(DateTimeOffset.UtcNow,[Video(301,3),Video(310,10),Video(302,2),Video(312,2)],[group],1);
            typeof(NativeCreator).GetProperty(nameof(NativeCreator.Directory))!.SetValue(creator,directory);
            var page=Snapshot(await Call("list_creator_collection_members",new{collection_id=72,offset=1,limit=2}));
            var rows=page.GetProperty("items").EnumerateArray().ToArray();
            Check(page.GetProperty("total").GetInt32()==4&&page.GetProperty("has_more").GetBoolean()&&
                rows.Select(x=>x.GetProperty("aid").GetInt64()).SequenceEqual([310L,302L])&&
                rows.Select(x=>x.GetProperty("observedPosition").GetInt32()).SequenceEqual([2,3]),
                "member pagination preserves the observed platform order instead of sorting the evidence");
            Check(page.GetProperty("orderState").GetString()=="duplicate_episodes"&&
                page.GetProperty("duplicateEpisodeCount").GetInt32()==1&&rows[1].GetProperty("duplicateEpisode").GetBoolean(),
                "duplicate episode detection includes members outside the returned page");
            JsonElement Read(CreatorDirectory data,NativePost[]? posts=null)=>JsonSerializer.SerializeToElement(
                CreatorWorkspace.CollectionMembersSnapshot(99,data,data.Seasons[0],posts??[],0,50),JsonSerializerOptions.Web);
            var unique=directory with{Videos=[Video(301,3),Video(310,10),Video(302,2),Video(312,12)]};
            Check(Read(unique).GetProperty("orderState").GetString()=="out_of_order",
                "numeric member order distinguishes episode ten from episode two");
            var ascending=unique with{Seasons=[group with{Members=[302,301,310,312]}]};
            Check(Read(ascending).GetProperty("orderState").GetString()=="ascending",
                "numeric ascending order is recognized without a platform write");
            var stale=ascending with{Captured=DateTimeOffset.UtcNow.AddHours(-1)};
            Check(Read(stale).GetProperty("orderState").GetString()=="unverified"&&
                Read(stale).GetProperty("directory").GetProperty("state").GetString()=="stale",
                "old order observations are labeled stale and cannot establish current correctness");
            var conflict=new NativePost(99,72,8,Video(302,2).Title,"hash",302,Video(302,2).Bvid,"已受理",DateTimeOffset.UtcNow);
            Check(Read(ascending,[conflict]).GetProperty("unknownIdentityCount").GetInt32()==1&&
                Read(ascending,[conflict]).GetProperty("orderState").GetString()=="unverified",
                "receipt and title episode conflicts remain ambiguous");
            var missing=ascending with{Videos=ascending.Videos.Where(x=>x.Aid!=302).ToArray()};
            Check(Read(missing).GetProperty("items")[0].GetProperty("identityState").GetString()=="missing_video",
                "missing archive identity is visible instead of inferred from position");
            foreach(string args in new[]{"{\"collection_id\":72,\"offset\":0,\"limit\":51}",
                "{\"collection_id\":72,\"offset\":-1,\"limit\":20}","{\"collection_id\":\"72\",\"offset\":0,\"limit\":20}",
                "{\"collection_id\":72,\"offset\":0,\"limit\":20,\"extra\":1}"}){
                Check((await Raw("list_creator_collection_members",args)).State=="invalid",
                    "member command rejects invalid bounds, primitive types and extra fields");
            }
            Check((await Call("list_creator_collection_members",new{collection_id=999,offset=0,limit=20})).State=="unverified"&&
                Snapshot(await Call("list_creator_collection_members",new{collection_id=72,offset=int.MaxValue,limit=20})).GetProperty("items").GetArrayLength()==0,
                "unknown collections and past-end pages have distinct bounded results");
            Check(remote.Requests==0&&remote.Writes==0,
                "all path and member commands complete without remote requests or account writes");
        }finally{
            pane.EndSession();
            RuntimePaths.TestDirectory=previous;
            SqliteConnection.ClearAllPools();
            if(!string.Equals(System.IO.Path.GetDirectoryName(tempPath),tempRoot,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Media fixture cleanup must remain inside its isolated test root.");
            if(System.IO.Directory.Exists(tempPath))System.IO.Directory.Delete(tempPath,recursive:true);
        }
    }
}
