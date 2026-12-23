using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Xuji.Core;

public sealed record RestoreReceiptRow(string Code,long Count,string Advice,bool Review);

public static class RestoreReceipts {
    const string Media="xuji-offline-media";
    sealed record Local(string Attempt,string Account,string Show,int Season,int Episode,string Version,
        string State,long Aid,string Bvid,string At,string Day);
    sealed record Remote(string Attempt,string Account,long Id,string At);

    // No Store: even its read APIs may create tables. The pins verify the manifest,
    // prevent writes and disallow WAL before the first SQLite open.
    static List<T> ReadTable<T>(BackupCompare.Pinned pin,int side,string table,string columns,
        Func<SqliteDataReader,T> map,CancellationToken token,string filter=""){
        token.ThrowIfCancellationRequested();
        var rows=new List<T>();
        if(pin.Snapshot.Files.Length<=side)return rows;
        var file=pin.Snapshot.Files[side];
        if(!file.Tables.ContainsKey(table))return rows;
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=Path.Combine(pin.Folder,file.Name),Mode=SqliteOpenMode.ReadOnly,
            Pooling=false,Cache=SqliteCacheMode.Private,DefaultTimeout=2
        }.ToString());
        db.Open();
        using var interrupt=token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(db.Handle!));
        using var command=db.CreateCommand();
        command.CommandText="PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
        command.ExecuteNonQuery();
        // All identifiers and filters are constants owned by this class.
        command.CommandText=$"SELECT {columns} FROM main.{table} {filter}";
        using var r=command.ExecuteReader();
        while(r.Read()){token.ThrowIfCancellationRequested();rows.Add(map(r));}
        return rows;
    }

    static bool Stamp(string value,out DateTimeOffset date)=>DateTimeOffset.TryParseExact(value,"O",
        CultureInfo.InvariantCulture,DateTimeStyles.None,out date)&&date>=DateTimeOffset.UnixEpoch&&date.Year<9999;

    public static RestoreReceiptRow[] Read(string snapshot,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        try{
            using var pin=new BackupCompare.Pinned(snapshot,"回执核对",token);
            var rows=Compare(pin,token);
            pin.Check();token.ThrowIfCancellationRequested();
            return rows;
        }catch(SqliteException)when(token.IsCancellationRequested){throw new OperationCanceledException(token);}
        catch(Exception e)when(e is SqliteException or InvalidCastException or FormatException or OverflowException or InvalidOperationException){
            throw new InvalidDataException("回执或提交证据结构无效，无法核对。");
        }
    }

    static RestoreReceiptRow[] Compare(BackupCompare.Pinned pin,CancellationToken token){
        var captured=pin.Snapshot.Created;
        var submissions=ReadTable(pin,0,"offline_submissions",
            "attempt,account,show_id,season,episode,version,state,aid,bvid,accepted_at,accepted_day",
            r=>new Local(r.GetString(0),r.GetString(1),r.GetString(2),r.GetInt32(3),r.GetInt32(4),r.GetString(5),
                r.GetString(6),r.GetInt64(7),r.GetString(8),r.GetString(9),r.GetString(10)),token);
        var receipts=ReadTable(pin,1,"fixture_receipts","attempt,account,id,completed",
            r=>new Remote(r.GetString(0),r.GetString(1),r.GetInt64(2),r.GetString(3)),token);
        var events=ReadTable(pin,0,"events","detail,kind,at",
            r=>(Attempt:r.GetString(0),Kind:r.GetString(1),At:r.GetString(2)),token,
            "WHERE kind IN ('OFFLINE_SUBMISSION_INTENT','SUBMISSION_SEND_BOUNDARY')");
        // Only quota denials have a history row. All explicit refusals carry
        // the original attempt and response code in the transaction journal.
        var denials=ReadTable(pin,0,"events","detail,at",r=>{
            var parts=r.GetString(0).Split(" code=",2,StringSplitOptions.None);
            var code=parts.Length==2&&int.TryParse(parts[1],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var c)?c:0;
            return (Attempt:parts[0],Code:code,At:r.GetString(1));
        },token,"WHERE kind='OFFLINE_SUBMISSION_REFUSED'").ToLookup(x=>x.Attempt);
        var refused=ReadTable(pin,0,"refusal_history","attempt,account,show_id,season,episode,version,code,at",
            r=>(Attempt:r.GetString(0),Account:r.GetString(1),Show:r.GetString(2),Season:r.GetInt32(3),
                Episode:r.GetInt32(4),Version:r.GetString(5),Code:r.GetInt32(6),At:r.GetInt64(7)),token)
            .ToLookup(x=>x.Attempt);
        var holds=ReadTable(pin,0,"offline_hold","account",r=>r.GetString(0),token).ToHashSet();
        var deliveries=ReadTable(pin,0,"sample_delivery","show_id,season,episode,digest",
            r=>(Show:r.GetString(0),Season:r.GetInt32(1),Episode:r.GetInt32(2),Version:r.GetString(3)),token);
        var revisions=ReadTable(pin,0,"revision_queue","show_id,season,episode,version,predecessor,proof,attempt,bvid",
            r=>(Show:r.GetString(0),Season:r.GetInt32(1),Episode:r.GetInt32(2),Version:r.GetString(3),Parent:r.GetString(4),
                Proof:r.GetString(5),Attempt:r.GetString(6),Bvid:r.GetString(7)),token,"WHERE version IS NOT NULL AND proof IS NOT NULL")
            .ToLookup(x=>x.Version);
        var payloads=ReadTable(pin,1,"fixture_revisions","attempt,payload",
            r=>(Attempt:r.GetString(0),Payload:r.GetString(1)),token).ToLookup(x=>x.Attempt,x=>x.Payload);
        var local=submissions.ToLookup(x=>x.Attempt);
        var remote=receipts.ToLookup(x=>x.Attempt);
        var traces=events.ToLookup(x=>x.Attempt);
        var byId=receipts.ToLookup(x=>x.Id);
        var byAid=submissions.Where(x=>x.Aid!=0).ToLookup(x=>x.Aid);
        var byBvid=submissions.Where(x=>x.Bvid!="").ToLookup(x=>x.Bvid);
        var versions=submissions.ToLookup(x=>(x.Account,x.Show,x.Season,x.Episode,x.Version));
        var bound=deliveries.ToLookup(x=>(x.Show,x.Season,x.Episode));
        var digests=deliveries.ToLookup(x=>x.Version);
        var counts=new Dictionary<string,long>();
        void Add(string code)=>counts[code]=counts.GetValueOrDefault(code)+1;

        // Ordinary platform receipts do not contain media metadata. Content
        // identity comes from the local attempt and (for media) its binding.
        bool Content(Local s,bool hasReceipt){
            if(versions[(s.Account,s.Show,s.Season,s.Episode,s.Version)].Count()!=1)return false;
            var payload=payloads[s.Attempt];
            if(!s.Version.StartsWith("rev1-",StringComparison.Ordinal)){
                if(payload.Any())return false;
                if(s.Account!=Media)return true;
                var group=bound[(s.Show,s.Season,s.Episode)];
                return group.Count()==1&&group.First().Version==s.Version&&digests[s.Version].Count()==1&&
                    s.Version.Length==64&&s.Version.All(Uri.IsHexDigit);
            }
            var matches=revisions[s.Version];
            if(s.Account!=Media||matches.Count()!=1||payload.Count()>1)return false;
            var item=matches.First();
            if((item.Show,item.Season,item.Episode)!=(s.Show,s.Season,s.Episode)||
                item.Attempt!=""&&item.Attempt!=s.Attempt||item.Bvid!=""&&item.Bvid!=s.Bvid)return false;
            try{
                var proof=JsonSerializer.Deserialize<RevisionProof>(item.Proof);
                if(proof?.Target?.Entry?.Evidence?.Receipt is not {} old||old.Attempt!=item.Parent||
                   proof.Version!=s.Version||Store.RevisionVersion(proof.Target,proof.Value,proof.Digest,proof.CoverDigest)!=s.Version||
                   old.Account!=s.Account||old.Show!=s.Show||old.Season!=s.Season||
                   old.Episode!=s.Episode||!local[item.Parent].Any(x=>x.State=="accepted"&&x.Account==old.Account&&
                    x.Show==old.Show&&x.Season==old.Season&&x.Episode==old.Episode&&x.Version==old.Version&&
                    x.Aid==old.Aid&&x.Bvid==old.Bvid))return false;
                return payload.Any()?JsonSerializer.Deserialize<RevisionPayload>(payload.First())==Store.Payload(proof):!hasReceipt;
            }catch(JsonException){return false;}
        }

        string Classify(Local s){
            var found=remote[s.Attempt];
            var intents=traces[s.Attempt].Where(x=>x.Kind=="OFFLINE_SUBMISSION_INTENT").ToArray();
            var sends=traces[s.Attempt].Where(x=>x.Kind=="SUBMISSION_SEND_BOUNDARY").ToArray();
            if(local[s.Attempt].Count()!=1||found.Count()>1||sends.Length>1||intents.Length!=1||
                string.IsNullOrWhiteSpace(s.Account)||string.IsNullOrWhiteSpace(s.Attempt)||string.IsNullOrWhiteSpace(s.Show)||
                string.IsNullOrWhiteSpace(s.Version)||s.Season<1||s.Episode<1||!Stamp(intents[0].At,out var start)||start>captured||
                !Content(s,found.Any()))return "证据矛盾";
            var sent=start;
            if(sends.Length==1&&(!Stamp(sends[0].At,out sent)||sent<start||sent>captured))return "证据矛盾";
            var accepted=s.State=="accepted";
            if(accepted){
                if(s.Aid<=1000000||s.Aid>9999999999||s.Bvid!="BV"+s.Aid.ToString("D10",CultureInfo.InvariantCulture)||
                    byAid[s.Aid].Count()!=1||byBvid[s.Bvid].Count()!=1||!Stamp(s.At,out var at)||at<sent||at>captured||
                    at.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)!=s.Day||
                    byId[s.Aid-1000000].Any(x=>x.Attempt!=s.Attempt))return "证据矛盾";
            }else if(s.Aid!=0||s.Bvid!=""||s.At!=""||s.Day!="")return "证据矛盾";
            if(s.State is "throttled" or "rejected" or "retry_ready"){
                var journal=denials[s.Attempt];
                if(found.Any()||journal.Count()!=1)return "证据矛盾";
                var denial=journal.First();
                if(denial.Code==0||!Stamp(denial.At,out var at)||at<sent||at>captured)return "证据矛盾";
                var history=refused[s.Attempt];
                if(denial.Code is not (-702 or 137022))
                    return s.State=="rejected"&&!history.Any()?"已拒绝":"证据矛盾";
                if(history.Count()!=1)return "证据矛盾";
                var h=history.First();
                if((h.Account,h.Show,h.Season,h.Episode,h.Version,h.Code)!=(s.Account,s.Show,s.Season,s.Episode,s.Version,denial.Code)||
                    h.At<sent.ToUnixTimeMilliseconds()||h.At>at.ToUnixTimeMilliseconds())return "证据矛盾";
                return s.State switch{
                    "throttled" when holds.Contains(s.Account)=>"限额暂缓",
                    "retry_ready"=>"已解除限额待核",
                    "rejected"=>"已拒绝", // Retired after a proven quota refusal.
                    _=>"证据矛盾"
                };
            }
            if(!accepted&&s.State is not ("unknown" or "intent")||refused.Contains(s.Attempt)||denials.Contains(s.Attempt))return "证据矛盾";
            if(!found.Any())return accepted?"已受理缺回执":sends.Length==0?"未提交待核":"已发送待核";
            var r=found.First();
            if(r.Account!=s.Account||r.Id is <=0 or >9998999999||byId[r.Id].Count()!=1||
                !Stamp(r.At,out var completed)||completed<sent||completed>captured||
                byAid[1000000+r.Id].Any(x=>x.Attempt!=s.Attempt))return "证据矛盾";
            if(!accepted)return "未决有回执";
            if(s.Aid!=1000000+r.Id||s.At!=completed.ToUniversalTime().ToString("O"))return "证据矛盾";
            return sends.Length==0?"受理缺发送证据":"双库一致";
        }

        foreach(var s in submissions){token.ThrowIfCancellationRequested();Add(Classify(s));}
        foreach(var r in receipts){
            token.ThrowIfCancellationRequested();
            if(!local.Contains(r.Attempt))Add(refused.Contains(r.Attempt)?"证据矛盾":"孤立回执");
        }
        foreach(var revision in payloads){
            token.ThrowIfCancellationRequested();
            if(!local.Contains(revision.Key)&&!remote.Contains(revision.Key)&&!refused.Contains(revision.Key))
                Add("孤立修订");
        }
        foreach(var trace in traces){
            token.ThrowIfCancellationRequested();
            if(!local.Contains(trace.Key)&&!refused.Contains(trace.Key)&&!remote.Contains(trace.Key)&&!payloads.Contains(trace.Key))Add("孤立尝试");
        }
        foreach(var d in deliveries){
            token.ThrowIfCancellationRequested();
            if(!versions.Contains((Media,d.Show,d.Season,d.Episode,d.Version)))Add("成片未提交");
        }
        if(counts.Count==0)Add("无记录");
        return counts.Select(pair=>{
            var (code,n)=pair;
            var advice=code switch{
                "双库一致"=>"本机版本、发送与模拟回执相符；不代表线上通过。",
                "已受理缺回执"=>"本机已受理，未找到模拟回执。核对配套库，禁止补发。",
                "未决有回执"=>"模拟平台已有回执，只查原尝试，不得重发。",
                "未提交待核"=>"有意图但无发送标记，不能断定未发送。",
                "已发送待核"=>"已到发送边界但无回执，只查原尝试。",
                "已拒绝"=>"保留拒绝记录，核查原状态和退役原因。",
                "限额暂缓"=>"原尝试有限额依据且账号仍暂缓。勿自动解除或重投。",
                "已解除限额待核"=>"原尝试已解除暂缓，仍须复核当前账号限额和权限，未自动重投。",
                "孤立修订"=>"模拟平台存在修订资料，缺少对应尝试及限额历史。",
                "孤立回执"=>"模拟平台有回执，缺少对应本机尝试。",
                "孤立尝试"=>"有意图或发送记录但无对应本机尝试。",
                "受理缺发送证据"=>"受理与回执相符但缺发送标记，核对历史记录。",
                "成片未提交"=>"已绑定成片未找到同版本提交，请核对季集和版本。",
                "无记录"=>"快照中无提交或回执记录。",
                _=>"账号、季集版本、尝试、回执标识或时间不一致，需人工核实。"
            };
            return new RestoreReceiptRow(code,code=="无记录"?0:n,advice,code is not ("无记录" or "双库一致"));
        }).OrderByDescending(x=>x.Review).ThenBy(x=>x.Code,StringComparer.Ordinal).ToArray();
    }
}
