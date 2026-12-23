using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

// The explicit simulation uses raw frames. Verified local candidates keep their original one-frame JPEG.
public sealed record SeasonRepairMedia(string Show,int Season,int Episode,int Width,int Height,byte[] Frames,string Hash) {
    internal (string Show,int Season,int Episode,string Digest)? VerifiedJpeg{get;init;}
    public bool Valid => VerifiedJpeg is {} proof
        ?proof==(Show,Season,Episode,Hash)&&Width==1280&&Height==720&&Frames is [0xff,0xd8,..,0xff,0xd9]&&
            Convert.ToHexString(SHA256.HashData(Frames))==Hash
        :Width is >=8 and <=1920 && Height is >=8 and <=1080 &&
        Width%4==0 && Frames.Length>=Width*Height*3 && Frames.Length%(Width*Height*3)==0 &&
        Hash==Convert.ToHexString(SHA256.HashData(Frames));
    internal byte[] Cover(){
        if(!Valid)throw new InvalidDataException("本番帧校验失败");
        if(VerifiedJpeg!=null)return Frames.ToArray();
        var length=Width*Height*3;
        using var stream=new MemoryStream();
        using var writer=new BinaryWriter(stream);
        writer.Write((ushort)0x4d42);writer.Write(54+length);writer.Write(0);writer.Write(54);
        writer.Write(40);writer.Write(Width);writer.Write(-Height);
        writer.Write((ushort)1);writer.Write((ushort)24);
        writer.Write(0);writer.Write(length);writer.Write(new byte[16]);
        writer.Write(Frames,0,length);
        return stream.ToArray();
    }
}

public sealed record SeasonMatch(string Id,string Site,string Show,int Season,string Title);
public sealed record SeasonRepairInput(CollectionSnapshot Snapshot,string Site,string[] Aliases,Permissions Permission,
    string OldId,bool OfflineVerified,int PageCount,int[] Pages,int Total,SeasonMatch[] Directory,
    bool Executable,bool QuotaHold,SeasonRepairMedia? Media,int Episode,string Subtitle,int? TrustedWeekday);
public sealed record SeasonRepairDecision(bool Allowed,string Reason,string Target,string Title,bool Create,long[] PublicOrder);
public sealed record SeasonRepairResult(string Id,string Title,byte[] Cover,long[] Members,bool Changed);

public static class SeasonRepair {
    static string Norm(string value)=>string.Concat(value.Normalize(NormalizationForm.FormKC).Where(c=>!char.IsWhiteSpace(c))).ToLowerInvariant();
    static bool Numeric(string value)=>value.Length>0&&value[0]!='0'&&value.All(char.IsAsciiDigit)&&long.TryParse(value,out _);

    public static SeasonRepairDecision Evaluate(SeasonRepairInput x,DateTimeOffset now){
        static SeasonRepairDecision Stop(string reason)=>new(false,reason,"","",false,[]);
        var s=x.Snapshot;
        if(!x.Permission.CanUpload)return Stop("缺少三开权限或已剔除");
        if(string.IsNullOrWhiteSpace(x.Site)||x.Site.Any(char.IsControl))return Stop("站名缺失或异常");
        if(x.PageCount<1||x.Pages.Length!=x.PageCount||!x.Pages.Order().SequenceEqual(Enumerable.Range(1,x.PageCount))||
            x.Total!=x.Directory.Length||x.Directory.DistinctBy(d=>d.Id).Count()!=x.Total||
            x.Directory.Any(d=>!Numeric(d.Id)||string.IsNullOrWhiteSpace(d.Site)||string.IsNullOrWhiteSpace(d.Show)||d.Season<=0))
            return Stop("合集目录缺页、重复或身份不完整");
        if(x.OldId!=""&&(!Numeric(x.OldId)||!x.OfflineVerified||x.Directory.Any(d=>d.Id==x.OldId)))
            return Stop("旧合集未核实离线");
        var names=x.Aliases.Append(x.Site).Select(Norm).ToHashSet();
        var matches=x.Directory.Where(d=>names.Contains(Norm(d.Site))||(d.Show==s.Show&&d.Season==s.Season)).ToArray();
        if(matches.Length>1||matches.Any(d=>d.Show!=s.Show||d.Season!=s.Season))return Stop("别名冲突或候选不唯一");
        var target=matches.SingleOrDefault();
        if(target==null&&s.Members.Length>0||target!=null&&target.Id!=s.Collection)return Stop("当前成员与候选合集身份不符");
        var plan=CollectionReview.Analyze(s,now);
        if(!plan.Verified)return Stop(plan.Reason);
        if(plan.Order.Length==0)return Stop("没有可回填的公开稿");
        if(target!=null)return new(true,"重绑唯一匹配，不修改封面",target.Id,target.Title,false,plan.Order);
        if(!x.Executable||x.QuotaHold)return Stop("没有可执行投稿或限额未解除");
        if(x.Media is not {} m||m.Show!=s.Show||m.Season!=s.Season||m.Episode!=x.Episode||!m.Valid||
            !s.Archives.Any(a=>a.Episode==x.Episode&&a.State=="public"))return Stop("缺少本番本集媒体或稿件证据");
        if(x.Subtitle is not ("简中字幕" or "中文字幕" or "繁中字幕"))return Stop("字幕模板未经确认");
        if(x.TrustedWeekday is <1 or >7)return Stop("更新日无效");
        var suffix=x.TrustedWeekday is int day?"周"+"一二三四五日"[day-1]+"更新":"";
        return new(true,x.OldId==""?"新建":"重建并重绑","",$"【{x.Site}】【{x.Subtitle}】"+suffix,true,plan.Order);
    }

    public static SeasonRepairInput DreamFixture(DateTimeOffset now){
        var frames=new byte[96*54*3*2];
        for(int i=0;i<frames.Length;i+=3){
            frames[i]=(byte)(130+(i/3)%96);frames[i+1]=(byte)(75+(i/288)%54*2);frames[i+2]=(byte)(25+i/3%96);
        }
        var media=new SeasonRepairMedia("dream",1,4,96,54,frames,Convert.ToHexString(SHA256.HashData(frames)));
        var old=Enumerable.Range(1,4).Select(ep=>new ArchiveItem(7000+ep,"BV"+ep.ToString("D10"),ep,"public")).ToArray();
        var snap=new CollectionSnapshot("sample-dream","dream",1,"9001",now,2,[1,2],4,true,0,old,[]);
        return new(snap,"梦幻之境",["梦境"],new(true,true,true),"9001",true,1,[1],0,[],true,false,media,4,"简中字幕",5);
    }
}

public sealed partial class Store {
    // Serialise the second directory read and binding write under BEGIN IMMEDIATE.
    // This table is deliberately separate from actual show bindings and from the upload queue.
    public SeasonRepairResult ApplySeasonRepair(SeasonRepairInput preview,Func<SeasonRepairInput> reread){
        var first=SeasonRepair.Evaluate(preview,DateTimeOffset.UtcNow);
        if(!first.Allowed)throw new InvalidOperationException(first.Reason);
        var proof=JsonSerializer.Serialize(preview);
        return Atomic(()=>{
            var x=reread();
            var s=x.Snapshot;
            var plan=SeasonRepair.Evaluate(x,DateTimeOffset.UtcNow);
            if(!plan.Allowed)throw new InvalidOperationException(plan.Reason);
            if(s.Captured<preview.Snapshot.Captured||proof!=JsonSerializer.Serialize(x with{Snapshot=s with{Captured=preview.Snapshot.Captured}}))
                throw new InvalidOperationException("锁内证据变化，请重新预览");
            Exec("""
                CREATE TABLE IF NOT EXISTS season_repair_sample(
                    account TEXT,show_id TEXT,season INTEGER,collection TEXT,title TEXT,cover BLOB,members TEXT,
                    PRIMARY KEY(account,show_id,season),UNIQUE(account,collection));
                """);
            SeasonRepairResult? Read(){
                using var c=Cmd("SELECT collection,title,cover,members FROM season_repair_sample WHERE account=$0 AND show_id=$1 AND season=$2",s.Account,s.Show,s.Season);
                using var r=c.ExecuteReader();
                return r.Read()?new(r.GetString(0),r.GetString(1),(byte[])r[2],JsonSerializer.Deserialize<long[]>(r.GetString(3))!,false):null;
            }
            var previous=Read();
            if(previous!=null&&previous.Id!=x.OldId){
                if(!plan.Create&&previous.Id!=plan.Target)throw new InvalidOperationException("已有不同绑定，需重新核实旧 ID");
                if(previous.Members.SequenceEqual(plan.PublicOrder))return previous;
                if(plan.Create||!previous.Members.SequenceEqual(s.Members))throw new InvalidOperationException("绑定或成员已变化，请重新读取真实成员");
            }
            var id=plan.Target;
            if(plan.Create){
                using var count=Cmd("SELECT COALESCE(MAX(CAST(collection AS INTEGER)),8000000)+1 FROM season_repair_sample WHERE account=$0",s.Account);
                var next=Convert.ToInt64(count.ExecuteScalar());
                do{id=next++.ToString(System.Globalization.CultureInfo.InvariantCulture);}while(id==x.OldId||x.Directory.Any(d=>d.Id==id));
            }
            var cover=plan.Create?x.Media!.Cover():previous?.Id==id?previous.Cover:Array.Empty<byte>();
            var title=previous?.Id==id?previous.Title:plan.Title;
            Exec("""
                INSERT INTO season_repair_sample VALUES($0,$1,$2,$3,$4,$5,$6)
                ON CONFLICT(account,show_id,season) DO UPDATE SET collection=excluded.collection,
                title=excluded.title,cover=excluded.cover,members=excluded.members
                """,s.Account,s.Show,s.Season,id,title,cover,JsonSerializer.Serialize(plan.PublicOrder));
            var after=Read()??throw new InvalidOperationException("模拟绑定回读失败");
            if(after.Id!=id||!after.Members.SequenceEqual(plan.PublicOrder)||!after.Cover.SequenceEqual(cover))
                throw new InvalidOperationException("模拟绑定回读不一致");
            Event("SEASON_REPAIR_SAMPLE",$"{s.Show} S{s.Season} {x.OldId} → {id} {plan.Reason} 公开稿 {after.Members.Length}");
            return after with{Changed=true};
        });
    }
}
