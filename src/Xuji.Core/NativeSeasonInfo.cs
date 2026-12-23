using System.Text.Json;

namespace Xuji.Core;

internal sealed record NativeSeasonInfo(long Id,string Title,long? State,string Description,string Cover,
    long? Created,long? Modified,long? Count,long? Section,int? MemberCount);

public sealed partial class NativeCreator {
    internal async Task<JsonElement> ReadSeasonDocumentAsync(long id,CancellationToken ct){
        if(Account is not {} user||id<=0)throw new InvalidDataException("请核实登录与合集编号。");
        var data=await Get(Member+"/x2/creative/web/season?id="+id,ct);
        var season=Field(data,"season");
        if(Account!=user||N(season,"id")!=id||N(season,"mid") is long owner&&owner!=user.Uid)
            throw new InvalidDataException("当前账号或合集编号不符。");
        return data;
    }
    internal async Task<NativeSeasonInfo> ReadSeasonInfoAsync(long id,CancellationToken ct){
        var user=Account??throw new InvalidDataException("请核实登录与合集编号。");
        var data=await ReadSeasonDocumentAsync(id,ct);
        var season=Field(data,"season");
        NativeMembers? members=null;
        if(N(season,"state") is not <0)
            members=await NativeMembers.ReadAsync(id,user.Uid,data,Section,ct);
        var cover=S(season,"cover");
        if(cover.StartsWith("//",StringComparison.Ordinal))cover="https:"+cover;
        return new(id,S(season,"title"),N(season,"state"),S(season,"desc"),cover,N(season,"ctime"),
            N(season,"mtime"),Count(season),members?.OnlySection,members?.Members?.Length);
    }
}
