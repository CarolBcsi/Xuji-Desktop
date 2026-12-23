namespace Xuji.Core;

public sealed record BatchLine(MirrorOffer Offer,string Reason){
    public string FileName=>Path.GetFileName(Offer.File);
}
public sealed record MirrorBatch(string Manifest,string Digest,bool Full,BatchLine[] Lines,EpisodePick? Pick,string Stamp);
public sealed record BatchHistory(long Id,string Show,int Season,bool Full,bool Bind,DateTimeOffset Created,MirrorJob[] Jobs);

public sealed partial class Store {
    void InitBatches(){
        InitMirrors();
        Exec("""
            CREATE TABLE IF NOT EXISTS mirror_batch(
                id INTEGER PRIMARY KEY,show_id TEXT NOT NULL,season INTEGER NOT NULL,full INTEGER NOT NULL,
                bind INTEGER NOT NULL,created INTEGER NOT NULL,digest TEXT NOT NULL,stamp TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS mirror_member(
                job INTEGER PRIMARY KEY REFERENCES mirror_queue(id),
                batch INTEGER NOT NULL REFERENCES mirror_batch(id),episode INTEGER NOT NULL,
                reason TEXT NOT NULL, UNIQUE(batch,episode));
            """);
    }
    // Attach the exact approved order to a batch choice. No change of source after approval.
    string BatchPolicy(string show,int season)=>FeedKey(new{
        show,season,pin=PinnedSource(show,season),
        order=SeasonProviders(show,season).Where(x=>x.Enabled).Select(x=>x.Id).ToArray()
    });
    EpisodePick FullBatchPick(string show,int season){
        var candidates=Discoveries(DateTimeOffset.UtcNow).Where(x=>x.Id==show&&x.Season==season&&x.Bound&&x.Status=="可信").ToArray();
        if(candidates.Length!=1)throw new InvalidOperationException("整部补全需要唯一、已核准的可信番季。");
        var work=ReadEpisodeWork(new(candidates[0].Site,show,season,ArrivalAccount(show,season)));
        return PrepareFullIntake(work.Stamp);
    }

    sealed record Choice(SourceRoute Route,BatchFile Item,string File,string Why);
    Choice[] ChooseAttachments(string path,BatchManifest manifest,int[] episodes,CancellationToken token){
        var show=manifest.Show;int season=manifest.Season;
        var dir=ShelfFiles.Folder(Path.GetDirectoryName(path)??"");
        var policy=BatchPolicy(show,season);
        var pin=PinnedSource(show,season);
        var options=SourceOptions(show,season).ToLookup(x=>x.Episode);
        var entries=manifest.Files.ToDictionary(x=>(x.Source,x.Episode));
        var choices=new List<Choice>();
        var used=new HashSet<string>(StringComparer.Ordinal);
        foreach(int n in episodes.Order()){
            token.ThrowIfCancellationRequested();
            Choice? selected=null;
            var reasons=new List<string>();
            foreach(var route in options[n]){
                if(!route.Attachment){reasons.Add(route.Provider+"仅观察");continue;}
                if(!entries.TryGetValue((route.Source,n),out var item)){reasons.Add(route.Provider+"无清单项");continue;}
                if(BatchAuthor.Episode(item.Name,show,season,route.Source)!=n)
                    throw new InvalidDataException($"第 {n} 集与文件名中的集号不符。");
                var sample=ShelfFiles.Sample(dir,item.Name);
                long size;
                try{size=new FileInfo(sample).Length;}
                catch(FileNotFoundException){reasons.Add(route.Provider+"缺文件");continue;}
                if(size!=item.Bytes)throw new InvalidDataException($"第 {n} 集的文件长度与清单不一致，不能自动换源。");
                if(!used.Add(item.Sha256))throw new InvalidDataException($"第 {n} 集与另一集指纹相同，请检查集号。");
                string why=reasons.Count!=0?string.Join("、",reasons)+"，改选 "+route.Provider:
                    pin!=""?"固定来源":"按当前优先顺序";
                selected=new(route with{BatchPolicy=policy},item,sample,why);
                break;
            }
            if(selected==null)throw new InvalidOperationException($"第 {n} 集没有匹配的已核准附件及本机副本。"+
                (pin!=""?"已固定来源，未改选。":"")+string.Join("、",reasons));
            choices.Add(selected);
        }
        return choices.ToArray();
    }
    static string BatchStamp(MirrorBatch batch)=>FeedKey(batch with{Stamp=""});

    public async Task<MirrorBatch> PreviewBatch(string show,int season,int[] episodes,bool full,string manifest,string tail,
        CancellationToken token=default,IProgress<int>? progress=null){
        token.ThrowIfCancellationRequested();
        if(episodes==null||full&&episodes.Length!=0||!full&&(episodes.Length is <1 or >200||episodes.Distinct().Count()!=episodes.Length))
            throw new InvalidOperationException("请选择 1 至 200 个不同集号；整部补全请先取消手动选集。");
        var list=BatchManifest.Read(manifest,token);
        if(list.Show!=show||list.Season!=season)throw new InvalidDataException("清单的番剧或季度与当前选择不同。");
        var pick=full?FullBatchPick(show,season):null;
        var chosen=ChooseAttachments(manifest,list,pick?.Episodes??episodes.ToArray(),token);
        tail=CheckedShelfFile(tail);
        using var ending=File.OpenRead(tail);
            if(!AutoTailSettings.AllowedSize(ending))throw new InvalidDataException("片尾须非空，普通片尾不超过 1 GiB，自动拼接片尾不超过 16 GiB。");
        var digest=await MirrorHash(ending,token);
        var lines=new List<BatchLine>();
        foreach(var choice in chosen){
            token.ThrowIfCancellationRequested();
            var offer=await PreviewMirrorCore(choice.Route,choice.File,tail,token,digest);
            if(offer.Digest!=choice.Item.Sha256||offer.Bytes!=choice.Item.Bytes||offer.Digest==digest)
                throw new InvalidDataException($"第 {choice.Route.Episode} 集指纹与清单不符或与片尾相同，请复核。");
            if(pick!=null&&pick.Stamp.Target.Site!=offer.Gap.Site)
                throw new InvalidOperationException("补全缺集依据不一致。");
            lines.Add(new(offer with{FullRevision=pick?.Stamp.FullRevision},choice.Why));
            progress?.Report(lines.Count);
        }
        token.ThrowIfCancellationRequested();
        var batch=new MirrorBatch(Path.GetFullPath(manifest),FeedKey(list),full,lines.ToArray(),pick,"");
        return batch with{Stamp=BatchStamp(batch)};
    }

    // Hold a read-only handle for every approved input until the registration commits.
    // Hash outside the SQLite transaction so long videos never stall the stop command.
    sealed class BatchLocks:IDisposable {
        readonly List<FileStream> held=[];
        readonly byte[] buffer=new byte[262144];
        public void Verify(string path,string expected,long? size,CancellationToken token){
            token.ThrowIfCancellationRequested();
            var stream=File.OpenRead(CheckedShelfFile(path));
            held.Add(stream);
            if(size.HasValue?stream.Length!=size.Value:!AutoTailSettings.AllowedSize(stream))
                throw new InvalidDataException("正片或片尾长度已变化，整批未登记。");
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            int read;
            while((read=stream.Read(buffer))>0){
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer,0,read);
            }
            if(Convert.ToHexString(hash.GetHashAndReset())!=expected)
                throw new InvalidDataException("正片或片尾指纹已变化，整批未登记。");
        }
        public void Dispose(){foreach(var stream in held)stream.Dispose();}
    }
    public long QueueBatch(MirrorBatch preview,bool bind,CancellationToken token=default,IProgress<int>? progress=null){
        token.ThrowIfCancellationRequested();
        var lines=preview.Lines.ToArray();
        if(lines.Length is <1 or >200||preview.Full&&bind||preview.Full!=(preview.Pick!=null)||
            preview.Stamp!=BatchStamp(preview with{Lines=lines}))
            throw new InvalidOperationException("预检内容已变化或整部补全试图绑定投稿，请重新核准。");
        var first=lines[0].Offer;
        var show=first.Route.Show;var season=first.Route.Season;
        var episodes=lines.Select(x=>x.Offer.Route.Episode).ToArray();
        var dir=ShelfFiles.Folder(Path.GetDirectoryName(preview.Manifest)??"");
        var file=Path.Combine(dir,Path.GetFileName(preview.Manifest));
        using var held=File.OpenRead(ShelfFiles.Manifest(dir,Path.GetFileName(file)));
        var list=BatchManifest.Read(file,token);
        if(FeedKey(list)!=preview.Digest||list.Show!=show||list.Season!=season)
            throw new InvalidOperationException("本机对照清单已变化。");
        using var locked=new BatchLocks();
        locked.Verify(first.Tail,first.TailDigest,null,token);
        for(int i=0;i<lines.Length;i++){
            var o=lines[i].Offer;
            if(Control()!=("simulation",o.Generation))throw new InvalidOperationException("运行代次已变化。");
            locked.Verify(o.File,o.Digest,o.Bytes,token);
            progress?.Report(i+1);
        }
        token.ThrowIfCancellationRequested();
        InitBatches();
        return Atomic(()=>{
            if(preview.Full){
                var current=FullBatchPick(show,season);
                if(current.Stamp!=preview.Pick!.Stamp||!current.Episodes.SequenceEqual(episodes))
                    throw new InvalidOperationException("整部补全范围已变化，请重新预检。");
            }
            var fresh=ChooseAttachments(file,list,episodes,token);
            Exec("INSERT INTO mirror_batch(show_id,season,full,bind,created,digest,stamp) VALUES($0,$1,$2,$3,$4,$5,$6)",
                show,season,preview.Full,bind,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),preview.Digest,preview.Stamp);
            using var q=Cmd("SELECT last_insert_rowid()");var batch=(long)q.ExecuteScalar()!;
            for(int i=0;i<lines.Length;i++){
                token.ThrowIfCancellationRequested();
                var row=lines[i];var o=row.Offer;var choice=fresh[i];
                if(o.Route!=choice.Route||o.File!=choice.File||o.Tail!=first.Tail||o.TailDigest!=first.TailDigest||
                   o.FullRevision!=preview.Pick?.Stamp.FullRevision||o.Digest!=choice.Item.Sha256||row.Reason!=choice.Why)
                    throw new InvalidOperationException("来源优先级、所选文件或缺集已变更，整批未登记。");
                var id=InsertMirror(o,bind);
                Exec("INSERT INTO mirror_member(job,batch,episode,reason) VALUES($0,$1,$2,$3)",id,batch,o.Route.Episode,row.Reason);
            }
            token.ThrowIfCancellationRequested();
            Event("MIRROR_BATCH",$"#{batch} · {show} S{season} · {lines.Length} 集 · 整部={preview.Full} · 模拟绑定={bind}");
            return batch;
        });
    }

    public BatchHistory[] BatchHistoryRows(){
        if(!MigrationTable("mirror_batch"))return [];
        var result=new List<BatchHistory>();
        Exec("SAVEPOINT mirror_history");
        try{
            var jobs=MirrorJobs().ToDictionary(x=>x.Id);
            var members=new Dictionary<long,List<MirrorJob>>();
            using(var q=Cmd("SELECT batch,job FROM mirror_member ORDER BY batch,episode"))
            using(var r=q.ExecuteReader()){
                while(r.Read()){
                    long key=r.GetInt64(0);
                    if(!members.TryGetValue(key,out var rows))members[key]=rows=[];
                    rows.Add(jobs[r.GetInt64(1)]);
                }
            }
            using var query=Cmd("SELECT id,show_id,season,full,bind,created FROM mirror_batch ORDER BY id DESC");
            using var reader=query.ExecuteReader();
            while(reader.Read()){
                long id=reader.GetInt64(0);
                result.Add(new(id,reader.GetString(1),reader.GetInt32(2),reader.GetBoolean(3),reader.GetBoolean(4),
                    DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),members[id].ToArray()));
            }
            return result.ToArray();
        }finally{Exec("RELEASE mirror_history");}
    }
    public int CancelBatch(long id){
        if(!MigrationTable("mirror_batch"))return 0;
        return Atomic(()=>{
            using var q=Cmd("""
                UPDATE mirror_queue SET state='已撤销',owner='',note='整批撤销，保留断点和原件。',due=0
                WHERE generation=$0 AND state IN ('等待','传输中','退避')
                    AND id IN (SELECT job FROM mirror_member WHERE batch=$1)
                """,Control().Generation,id);
            int n=q.ExecuteNonQuery();
            if(n>0)Event("MIRROR_BATCH_CANCEL",$"#{id} · 撤销 {n} 集");
            return n;
        });
    }
    void RetireFullBatches(string show){
        if(!MigrationTable("mirror_batch"))return;
        Exec("""
            UPDATE mirror_queue SET state='已失效',owner='',note='整部补全已移除，保留原件。',due=0
            WHERE show_id=$0 AND state IN ('等待','传输中','退避') AND id IN
                (SELECT m.job FROM mirror_member m JOIN mirror_batch b ON m.batch=b.id WHERE b.full=1 AND b.show_id=$0)
            """,show);
    }
}
