using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed partial class Store {
    // Explicit columns deliberately omit Rights, transport state, credentials
    // and any form/session payload. The only account field is a public numeric UID.
    const string DraftColumns="render_id,fingerprint,season,episode,title,category,description,tags,declaration,cover,collection_id,public_uid";
    // Called only from a write transaction. Keep v1 intact for operator rollback,
    // but never consult its archive for lookup, even after the last draft is deleted.
    void InitDrafts(){
        bool legacy=HasDraftTable("post_drafts");
        if(legacy){
            var columns=new HashSet<string>(StringComparer.Ordinal);
            var primary=new SortedDictionary<int,string>();
            using(var info=Cmd("PRAGMA table_info(post_drafts)"))
            using(var reader=info.ExecuteReader()){
                while(reader.Read()){
                    string field=reader.GetString(1);
                    columns.Add(field);
                    int order=reader.GetInt32(5);
                    if(order>0)primary.Add(order,field);
                }
            }
            if(!columns.SetEquals(DraftColumns.Split(',')))throw new InvalidOperationException("草稿表字段异常，请保留数据库并核查。");
            if(primary.Values.SequenceEqual(["render_id","public_uid"]))return;
            if(!primary.Values.SequenceEqual(["render_id"]))
                throw new InvalidOperationException("草稿表主键异常，未进行转换。");
        }
        if(HasDraftTable("post_drafts_v1_archive"))
            throw new InvalidOperationException("检测到旧版草稿归档与当前结构不一致，未重新导入。");
        if(legacy)Exec("ALTER TABLE post_drafts RENAME TO post_drafts_v1_archive");
        Exec("""
            CREATE TABLE post_drafts(
              render_id INTEGER NOT NULL, fingerprint TEXT NOT NULL,
              season INTEGER NOT NULL, episode INTEGER NOT NULL, title TEXT NOT NULL,
              category TEXT NOT NULL, description TEXT NOT NULL, tags TEXT NOT NULL,
              declaration TEXT NOT NULL, cover TEXT NOT NULL, collection_id TEXT NOT NULL,
              public_uid TEXT NOT NULL, PRIMARY KEY(render_id,public_uid))
            """);
        if(legacy){
            Exec($"INSERT INTO post_drafts({DraftColumns}) SELECT {DraftColumns} FROM post_drafts_v1_archive");
            using var counts=Cmd("SELECT (SELECT COUNT(*) FROM post_drafts)=(SELECT COUNT(*) FROM post_drafts_v1_archive)");
            if(Convert.ToInt64(counts.ExecuteScalar())!=1)throw new InvalidOperationException("草稿转换数量不符，已取消写入。");
        }
    }
    static readonly Regex DraftCredential=new(
        @"(?:cookie|authorization|sessdata|bili_jct|session(?:_?id)?|access[_-]?key|api[_-]?key|token|password|passwd|密码|验证码)[""'\s]*[:=：]|(?:bearer|basic)\s+[a-z0-9+/._=-]{8,}|eyJ[a-z0-9_-]+\.[a-z0-9_-]+\.[a-z0-9_-]+|https?://[^/\s]+@",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);

    static bool DraftId(string? value,int limit)=>value==""||value is {Length:>0}&&value.Length<=limit&&
        value[0]!='0'&&value.All(char.IsAsciiDigit)&&long.TryParse(value,out _);
    static void CheckDraftKey(long id,string account){
        if(id<=0)throw new ArgumentOutOfRangeException(nameof(id));
        if(!DraftId(account,20))throw new InvalidOperationException("账号只允许留空或填写公开数字 UID。");
    }
    public static bool IsSafeDraft(PostDraft draft){
        if(draft==null)return false;
        try{ValidateDraft(draft);return true;}
        catch(Exception ex) when(ex is InvalidOperationException or IOException or ArgumentException or
            UnauthorizedAccessException or NotSupportedException){return false;}
    }
    static void ValidateDraft(PostDraft draft){
        static bool Text(string? value,int limit)=>value!=null&&value.Length<=limit&&
            !value.Any(ch=>char.IsControl(ch)&&ch is not ('\r' or '\n' or '\t'))&&!DraftCredential.IsMatch(value);
        if(draft.RenderId<=0||draft.Season is <0 or >99999||draft.Episode is <0 or >99999||
           !DraftId(draft.Account,20)||!DraftId(draft.Collection,20)||!DraftId(draft.Category,12)||
           draft.Declaration is not ("" or "自制" or "转载"))
            throw new InvalidOperationException("请核对草稿季集、作品声明和数字 ID。账号只允许留空或填写公开 UID。");
        if(!Text(draft.Title,500)||!Text(draft.Description,5000)||!Text(draft.Tags,500)||!Text(draft.Cover,32767))
            throw new InvalidOperationException("草稿包含疑似登录信息、控制字符或超长文本，请检查后重试。");
        var path=draft.Cover;
        if(path=="")return;
        if(!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||path.AsSpan(2).Contains(':')||
            Path.GetFullPath(path)!=path||Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new InvalidOperationException("草稿只允许记录本机 JPG 或 PNG 封面路径。");
        MediaEngine.RejectLinks(path);
    }

    bool HasDraftTable(string table){
        using var query=Cmd("SELECT 1 FROM sqlite_master WHERE type='table' AND name=$0",table);
        return query.ExecuteScalar()!=null;
    }
    void CheckDraftBinding(PostDraft d,RenderJob job,string digest){
        if(HasDraftTable("local_intake")){
            using var cmd=Cmd("SELECT show_id,season,episode,local_file,tail,output,digest,tail_hash,state FROM local_intake WHERE render_id=$0",job.Id);
            using var r=cmd.ExecuteReader();
            if(r.Read()&&(r.GetString(0)!=job.Show||r.GetInt32(1)!=d.Season||r.GetInt32(2)!=d.Episode||
               r.GetString(3)!=job.Source||r.GetString(4)!=job.Tail||r.GetString(5)!=job.Output||
               r.GetString(6)!=job.SourceHash||r.GetString(7)!=job.TailHash||r.GetString(8)!="ready"||r.Read()))
                throw new InvalidOperationException("草稿与接收任务的来源或季集不符。");
        }
        if(HasDraftTable("sample_delivery")){
            using var cmd=Cmd("SELECT show_id,season,episode,digest FROM sample_delivery WHERE render_id=$0",job.Id);
            using var r=cmd.ExecuteReader();
            if(r.Read()&&(r.GetString(0)!=job.Show||r.GetInt32(1)!=d.Season||r.GetInt32(2)!=d.Episode||r.GetString(3)!=digest))
                throw new InvalidOperationException("草稿与已绑定成片的番剧、季集或指纹不符。");
        }
    }
    T WithDraftProof<T>(long renderId,bool write,Func<RenderJob,string,string,T> action){
        if(!HasDraftTable("render_jobs"))throw new InvalidOperationException("草稿对应的渲染记录不存在。");
        var job=RenderJobs().SingleOrDefault(x=>x.Id==renderId)??throw new InvalidOperationException("草稿对应的渲染任务不存在。");
        try{
            var evidence=EvidenceFor(job);
            using var stream=OpenDelivery(job);
            if(stream.Length==0||Convert.ToHexString(SHA256.HashData(stream))!=evidence.OutputHash)
                throw new InvalidOperationException("成片内容已变化，不能沿用草稿。");
            var key=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new{
                job.Id,job.Show,job.Source,job.SourceHash,job.Tail,job.TailHash,job.Output,evidence.OutputHash
            })));
            // Keep the read handle until commit but do not block writers while hashing.
            T Verify(){
                if(!RenderJobs().Contains(job))throw new InvalidOperationException("核验期间成片任务发生变化。");
                return action(job,key,evidence.OutputHash);
            }
            if(write)return Atomic(Verify);
            // A savepoint takes a read snapshot, not the BEGIN IMMEDIATE writer lock.
            Exec("SAVEPOINT draft_read");
            try{return Verify();}
            finally{Exec("RELEASE draft_read");}
        }catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException){
            throw new InvalidOperationException("本机成片或封面路径不可用，未沿用草稿。",e);
        }
    }
    public void SaveDraft(PostDraft d){
        ArgumentNullException.ThrowIfNull(d);
        ValidateDraft(d);
        WithDraftProof(d.RenderId,true,(job,key,digest)=>{
            CheckDraftBinding(d,job,digest);
            InitDrafts();
            using var cmd=Cmd("""
                INSERT INTO post_drafts(render_id,fingerprint,season,episode,title,category,description,tags,declaration,cover,collection_id,public_uid)
                VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
                ON CONFLICT(render_id,public_uid) DO UPDATE SET
                  season=excluded.season,episode=excluded.episode,title=excluded.title,category=excluded.category,
                  description=excluded.description,tags=excluded.tags,declaration=excluded.declaration,cover=excluded.cover,
                  collection_id=excluded.collection_id
                WHERE post_drafts.fingerprint=excluded.fingerprint
                """,d.RenderId,key,d.Season,d.Episode,d.Title,d.Category,d.Description,d.Tags,d.Declaration,d.Cover,d.Collection,d.Account);
            if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("成片身份已变化，请核实并单独删除旧草稿，未覆盖原件。");
            return true;
        });
    }
    bool DraftExists(long id,string account){
        if(!HasDraftTable("post_drafts"))return false;
        using var exists=Cmd("SELECT 1 FROM post_drafts WHERE render_id=$0 AND public_uid=$1 COLLATE BINARY",id,account);
        return exists.ExecuteScalar()!=null;
    }
    public PostDraft? LoadDraft(long renderId,string account=""){
        CheckDraftKey(renderId,account);
        if(!DraftExists(renderId,account))return null;
        return WithDraftProof<PostDraft?>(renderId,false,(job,key,digest)=>{
            PostDraft d;
            using(var cmd=Cmd("""
                SELECT fingerprint,season,episode,title,category,description,tags,declaration,cover,collection_id,public_uid
                FROM post_drafts WHERE render_id=$0 AND public_uid=$1 COLLATE BINARY
                """,renderId,account))
            using(var r=cmd.ExecuteReader()){
                if(!r.Read())return null;
                if(r.GetString(0)!=key)throw new InvalidOperationException("成片身份已变化，不能恢复旧草稿。");
                d=new(renderId,r.GetInt32(1),r.GetInt32(2),r.GetString(3),r.GetString(4),r.GetString(5),
                    r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetString(10),false);
            }
            ValidateDraft(d);
            CheckDraftBinding(d,job,digest);
            return d;
        });
    }
    public void DeleteDraft(long renderId,string account=""){
        CheckDraftKey(renderId,account);
        if(!DraftExists(renderId,account))return;
        Atomic(()=>{
            if(!DraftExists(renderId,account))return false;
            InitDrafts();
            Exec("DELETE FROM post_drafts WHERE render_id=$0 AND public_uid=$1 COLLATE BINARY",renderId,account);
            return true;
        });
    }
}
