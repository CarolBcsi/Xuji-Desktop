namespace Xuji.Core;

public enum PostingCoverMode { Detail, Early, Middle, Late }

// Preferences are library-wide. No account, consent, selected file or deletion
// permission may survive a session through this record.
public sealed record PostingPreferences(PriorityMode Priority=PriorityMode.Normal,bool Ascending=false,
    PostingCoverMode Cover=PostingCoverMode.Detail){
    public string Description=>new DispatchSettings(WorkMode.Auto,Priority).PriorityLabel+" · "+
        (Ascending?"同番按集号升序":"同番最新集优先")+" · 视频封面"+(Cover switch{
            PostingCoverMode.Early=>"选靠前帧",PostingCoverMode.Middle=>"选中间帧",
            PostingCoverMode.Late=>"选靠后帧",_=>"优先画面细节"});

    // Sampling already discards invalid and duplicate frames. Choose only
    // from those candidates, irrespective of their compressed-size ordering.
    public static VideoCoverFrame SelectFrame(VideoCoverFrame[] frames,PostingCoverMode mode){
        if(frames.Length==0)throw new InvalidDataException("没有可用的视频封面。");
        return mode switch {
            PostingCoverMode.Detail=>frames.MaxBy(x=>x.Jpeg.Length)!,
            PostingCoverMode.Early=>frames.MinBy(x=>x.Seconds)!,
            PostingCoverMode.Late=>frames.MaxBy(x=>x.Seconds)!,
            PostingCoverMode.Middle=>Middle(frames),
            _=>throw new ArgumentOutOfRangeException(nameof(mode))
        };
        static VideoCoverFrame Middle(VideoCoverFrame[] candidates){
            double middle=(candidates.Min(f=>f.Seconds)+candidates.Max(f=>f.Seconds))/2;
            return candidates.MinBy(f=>Math.Abs(f.Seconds-middle))!;
        }
    }
}

public sealed partial class Store {
    public PostingPreferences GetPostingPreferences(){
        var priority=Dispatch().Priority;
        if(!MigrationTable("posting_preferences"))return new(priority);
        using var command=Cmd("SELECT ascending_order,cover FROM posting_preferences WHERE id=1");
        using var reader=command.ExecuteReader();
        if(!reader.Read())return new(priority);
        var ascending=reader.GetInt32(0);
        var cover=(PostingCoverMode)reader.GetInt32(1);
        if(ascending is not (0 or 1)||!Enum.IsDefined(cover))throw new InvalidDataException("投稿偏好异常，请重新设置。");
        return new(priority,ascending==1,cover);
    }

    public DispatchSettings SetPostingPreferences(PostingPreferences value){
        ArgumentNullException.ThrowIfNull(value);
        if(!Enum.IsDefined(value.Priority)||!Enum.IsDefined(value.Cover))throw new ArgumentException("未知投稿偏好。");
        return Atomic(()=>{
            if(Control().Intent!="stopped")throw new InvalidOperationException("请先全部停止，再保存投稿偏好。");
            var dispatch=Dispatch() with{Priority=value.Priority};
            if(GetPostingPreferences()==value)return dispatch;
            WriteDispatch(dispatch);
            Exec("""
                CREATE TABLE IF NOT EXISTS posting_preferences(
                    id INTEGER PRIMARY KEY CHECK(id=1),
                    ascending_order INTEGER NOT NULL CHECK(ascending_order IN (0,1)),
                    cover INTEGER NOT NULL CHECK(cover BETWEEN 0 AND 3));
                """);
            Exec("INSERT OR REPLACE INTO posting_preferences VALUES(1,$0,$1)",value.Ascending,(int)value.Cover);
            Event("POSTING_PREFERENCES",value.Description);
            return dispatch;
        });
    }
}
