using System.Globalization;

namespace Xuji.Core;

public sealed partial class NativeCreator {
    // A single user-selected row. A successful response acknowledges the request only.
    // The caller must refresh the account directory and check membership before reporting success.
    internal async Task DeleteOwnAsync(ArchiveRemoval target,CreatorDirectory snapshot,Action guard,CancellationToken ct,
        NativeCleanupItem? replacement=null){
        if(Account is not {} owner||owner.Uid<=0||target.Uid!=owner.Uid||
           target.Row.Aid is not >0||target.Row.State is null)
            throw new InvalidDataException("未确认所选稿件属于当前账号，未提交删除。");
        var row=target.Row;
        void Verify(){
            ct.ThrowIfCancellationRequested();
            guard();
            var age=DateTimeOffset.UtcNow-snapshot.Captured;
            if(!ReferenceEquals(Account,owner)||!ReferenceEquals(Directory,snapshot)||
               age<TimeSpan.Zero||age>TimeSpan.FromMinutes(40)||!ArchiveRemoval.MatchesBatch([target],owner.Uid,snapshot))
                throw new InvalidDataException("账号、所选稿件或目录已变化，请重新同步并确认。未提交删除。");
        }
        Verify();
        var identity=await Identity(ct);
        if(identity.Uid!=owner.Uid)throw Expired();
        Verify();
        var detail=await Get(Member+"/x/vupre/web/archive/view?bvid="+Escape(row.Bvid),ct);
        var archive=Field(detail,"archive");
        if(N(archive,"mid")!=owner.Uid||N(archive,"aid")!=row.Aid||S(archive,"bvid")!=row.Bvid||
           S(archive,"title")!=row.Title||N(archive,"state")!=row.State)
            throw new InvalidDataException("单稿归属、AV、BV、标题或状态无法与所选稿件核对，未提交删除。");
        if(replacement!=null&&(replacement.Target!=target||!NativeReplacementCleanup.ConfirmOriginal(replacement,
            ParseOwnArchive(detail,owner.Uid,replacement.Original))))
            throw new InvalidDataException("原稿审核、分 P 或权利状态未获单稿确认，未提交删除。");
        var endpoint=new Uri("https://api.bilibili.com/x/vu/web/archive/del");
        var csrf=jar.GetCookies(endpoint)["bili_jct"]?.Value;
        if(string.IsNullOrWhiteSpace(csrf))throw new InvalidDataException("当前登录未取得稿件管理写入授权，未提交删除。");
        using var request=new HttpRequestMessage(HttpMethod.Post,endpoint){
            Content=new FormUrlEncodedContent(new Dictionary<string,string>{
                ["aid"]=row.Aid.Value.ToString(CultureInfo.InvariantCulture),["csrf"]=csrf
            })
        };
        Verify();
        var response=await Send(site,request,ct);
        var code=N(response,"code");
        if(code is -403 or -111 or -400 or -404){
            var denied=new InvalidDataException($"平台未允许删除（{code}），请核对稿件管理权限、稿件状态和平台限制。请先回查，不自动重试。");
            denied.Data["ArchiveRemovalDenied"]=code.Value;
            throw denied;
        }
        _=Data(response);
    }
}
