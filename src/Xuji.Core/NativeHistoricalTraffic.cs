namespace Xuji.Core;

// Only an owner read supplies the historical CID, category and duration. The
// public directory and title are never sufficient to construct this record.
internal sealed record HistoricalTrafficProof(long Uid,long Aid,long BeforeCid,int Category,long OriginalSeconds,string Identity){
    internal bool Matches(NativeRepairItem item)=>item.Original.State==0&&NativeTrafficEdit.Allowed(item.Original)&&
        Uid==item.Uid&&Aid==item.Original.Aid&&BeforeCid>0&&Category>0&&OriginalSeconds is >0 and <=86400&&
        Identity==HistoricalRepairEvidence.Key(item);
    internal string Folder(string root){
        if(Uid<=0||Aid<=0||BeforeCid<=0||Identity.Length!=64||!Identity.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("历史原稿的独立出片目录未经核实。");
        return Path.Combine(root,".序集工作区","历史限流",Uid.ToString(),Aid+"-"+BeforeCid);
    }
    internal string OutputPath(string root,string show,int episode){
        var old=MediaLibraryPaths.EpisodePath(Folder(root),show,episode);
        // Preserve existing receipts and in-flight replacements on their
        // original paths. New renders use a CID-specific, non-library slot.
        if(File.Exists(old))return old;
        var parent=NativeReviewMedia.ManagedFolder(Uid,show);
        if(root!=MediaLibraryPaths.Read().Output)throw new InvalidDataException("出片目录已变化，请重新核对。");
        var file=Path.Combine(parent,"历史限流",Aid+"-"+BeforeCid,Path.GetFileName(old));
        MediaEngine.RejectLinks(file);
        return file;
    }
    internal static long Seconds(RenderEvidence render)=>checked((long)Math.Round(render.Media.Duration));
    internal NativeTrafficEdit Reservation(NativeRepairItem item,string digest,long seconds,DateTimeOffset started){
        var row=new NativeTrafficEdit(Uid,Aid,item.Original.Bvid,item.Collection,item.Episode,digest,BeforeCid,
            OriginalSeconds,seconds,NativeTrafficEdit.Editing,started);
        if(!Matches(item)||!row.Matches(item.InspectionKeys().Review))throw new InvalidDataException("历史限流原稿与第一档修订不符。");
        return row;
    }
}

public sealed partial class Store {
    void SaveHistoricalTraffic(NativeRepairItem item,HistoricalRepairEvidence check,NativeCreator.EditInspection result){
        if(result.ConfirmedEditCategory is not >0||result.ConfirmedTrafficSeconds is not (>0 and <=86400))
            throw new InvalidDataException("历史稿件的原视频时长或分区未核实。");
        Exec("""
            CREATE TABLE IF NOT EXISTS native_traffic_probe(
                uid INTEGER,aid INTEGER,identity TEXT,cid INTEGER,observed INTEGER,category INTEGER,seconds INTEGER,
                PRIMARY KEY(uid,aid))
            """);
        Exec("""
            INSERT INTO native_traffic_probe(uid,aid,identity,cid,observed,category,seconds)
            VALUES($0,$1,$2,$3,$4,$5,$6)
            ON CONFLICT(uid,aid) DO UPDATE SET identity=excluded.identity,cid=excluded.cid,observed=excluded.observed,
                category=excluded.category,seconds=excluded.seconds
            """,item.Uid,item.Original.Aid,check.Identity,check.Cid,check.Observed.UtcTicks,
                result.ConfirmedEditCategory.Value,result.ConfirmedTrafficSeconds.Value);
    }
    HistoricalTrafficProof? ReadHistoricalTraffic(NativeRepairItem item,HistoricalRepairEvidence check){
        if(!MigrationTable("native_traffic_probe"))return null;
        using var cmd=Cmd("""
            SELECT category,seconds FROM native_traffic_probe
            WHERE uid=$0 AND aid=$1 AND identity=$2 AND cid=$3 AND observed=$4
            """,item.Uid,item.Original.Aid,check.Identity,check.Cid,check.Observed.UtcTicks);
        using var read=cmd.ExecuteReader();
        if(!read.Read())return null;
        var proof=new HistoricalTrafficProof(item.Uid,item.Original.Aid,check.Cid,read.GetInt32(0),read.GetInt64(1),check.Identity);
        return proof.Matches(item)?proof:null;
    }

    // Ordinary edits keep the prior local digest. There is no such digest
    // for a historic platform original. Bind to the independent CID proof and
    // the actual first local replacement instead of manufacturing a prior hash.
    ConfirmedTrafficPart? HistoricalTrafficReceipt(NativeReview row,NativePost post,DateTimeOffset now){
        if(row.Edit is not {Phase:NativeTrafficEdit.Waiting,Accepted:{} sent} edit||row.PendingEdit!=null||
            post.Sha256!=edit.FirstDigest||!EditIdentity(row,post)||
            HistoricalEdits(row.Uid,true,row.Aid).SingleOrDefault() is not
                {Target.Traffic:{} proof,ConfirmedAt:{} verified} old||
            verified>now||old.Receipt.Sent!=sent||old.Receipt.Cid==edit.BeforeCid||old.Receipt.BeforeCid!=edit.BeforeCid||
            old.Digest!=row.Digest||old.Category!=proof.Category||!proof.Matches(old.Target)||
            old.Review.Edit is not {} original||original with{Phase=NativeTrafficEdit.Waiting,Accepted=sent}!=edit||
            old.Review with{Reason=row.Reason,Edit=edit,PendingEdit=null}!=row)return null;
        return new(post,old.Receipt.Cid,edit.ExpectedSeconds,verified){WebOrigin=old.WebOrigin};
    }
}
