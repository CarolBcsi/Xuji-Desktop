namespace Xuji.Core;

public sealed partial class Store {
    // The caller reads both counters in one ReadHome snapshot. Missing optional
    // tables should never make a dashboard refresh initialize a legacy store.
    public (int Bound,int Download,int Upload,int Missing) HomeTrackingCounts(){
        bool linked=MigrationTable("bangumi_binding")&&MigrationTable("bangumi_calendar");
        using var cmd=Cmd(linked?"""
            SELECT s.id,s.site,s.local,s.season,s.download,s.upload,c.subject
            FROM shows s LEFT JOIN bangumi_binding b ON b.show_id=s.id
            LEFT JOIN bangumi_calendar c ON c.subject=b.subject
            WHERE s.tracking<>0
            """:"SELECT id,site,local,season,download,upload,NULL FROM shows WHERE tracking<>0");
        using var rows=cmd.ExecuteReader();
        int bound=0,download=0,upload=0,missing=0;
        while(rows.Read()){
            var show=new ShowRow(rows.GetString(0),rows.GetString(1),rows.GetString(2),true,
                rows.GetBoolean(4),rows.GetBoolean(5),"",rows.GetString(3));
            if(IsOfflineSample(show))continue;
            if(rows.IsDBNull(6)){missing++;continue;}
            bound++;
            if(!show.Download)continue;
            download++;
            if(show.Upload)upload++;
        }
        return (bound,download,upload,missing);
    }

    public (int Done,int Pending,int Other,int Unresolved) HomePostCounts(long uid){
        if(uid<=0||!MigrationTable("native_posts"))return default;
        using var cmd=Cmd("""
            SELECT COUNT(*),
                COUNT(CASE WHEN aid>0 AND bvid<>'' THEN 1 END),
                COUNT(CASE WHEN aid>0 AND bvid<>'' AND stage='已公开入集并核序' THEN 1 END),
                COUNT(CASE WHEN aid>0 AND bvid<>'' AND stage IN ('已受理','等待排序','入集待核','排序待核') THEN 1 END)
            FROM native_posts WHERE uid=$0
            """,uid);
        using var rows=cmd.ExecuteReader();
        rows.Read();
        int total=rows.GetInt32(0),resolved=rows.GetInt32(1),done=rows.GetInt32(2),pending=rows.GetInt32(3);
        return (done,pending,resolved-done-pending,total-resolved);
    }
}
