using System.Globalization;

namespace Xuji.Core;

// User-supplied visible columns only. The page declaration and observation time
// are supplied once by the caller; neither an account nor a position is inferred.
public static class CreatorRows {
    public const string PageHeader="AID\tBVID\t站点ID\t季\t集\t合集ID\t状态";
    public const string MembersHeader="位置\tAID";

    static IEnumerable<string[]> Rows(string text,string header,int width,int limit){
        if(text==null||text.Length>32_000_000)
            throw new InvalidDataException("请分批粘贴，每次不超过 3200 万个字符。");
        using var reader=new StringReader(text);
        int number=0,count=0;
        while(reader.ReadLine() is {} line){
            number++;
            if(number==1){
                if(line.StartsWith('\uFEFF'))line=line[1..];
                if(line.Equals(header,StringComparison.OrdinalIgnoreCase))continue;
            }
            if(++count>limit)throw new InvalidDataException("明细条数与声明的总数或页数矛盾。");
            if(line.Length is 0 or >512)
                throw new InvalidDataException($"第 {number} 行为空或超长，请仅粘贴业务列。");
            var fields=line.Split('\t');
            if(fields.Length!=width||fields.Any(x=>x.Length>64||x.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c))))
                throw new InvalidDataException($"第 {number} 行须为 {width} 列制表符分隔的明细，不可附加其他资料。");
            yield return fields;
        }
    }

    static void Identity(string uid,DateTimeOffset captured){
        // CaptureStore applies the shared freshness window when saving.
        if(!ArchiveCapture.Id(uid)||captured<DateTimeOffset.UnixEpoch)
            throw new InvalidDataException("请核对公开 UID 和采集时间。");
    }

    static long Aid(string value)=>ArchiveCapture.Id(value)?long.Parse(value,CultureInfo.InvariantCulture):
        throw new InvalidDataException("AID 须为有效的正整数。");

    static int Number(string value,int max){
        if(!ArchiveCapture.Id(value)||!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n>max)
            throw new InvalidDataException("季、集或成员位置超出范围，请使用无前导零的正整数。");
        return n;
    }

    public static CapturePage Page(string uid,DateTimeOffset captured,int page,int pages,int total,string text){
        Identity(uid,captured);
        if(total is <1 or >ArchiveCapture.MaxRows||pages<1||pages>total||page<1||page>pages)
            throw new InvalidDataException("页码、总页数或稿件总数不符，不能凭空白页认定无稿。");
        var videos=new List<CaptureVideo>();
        var aids=new HashSet<long>();
        var bvids=new HashSet<string>(StringComparer.Ordinal);
        var episodes=new HashSet<(string,int,int)>();
        var series=new Dictionary<(string,int),string>();
        var owners=new Dictionary<string,(string,int)>();
        foreach(var row in Rows(text,PageHeader,7,total-pages+1)){
            var aid=Aid(row[0]);
            var bv=row[1];
            if(bv.Length!=12||!bv.StartsWith("BV",StringComparison.Ordinal)||!bv.All(char.IsAsciiLetterOrDigit)||
                !aids.Add(aid)||!bvids.Add(bv))
                throw new InvalidDataException("本页 AID 或 BVID 无效或重复。");
            var site=row[2];
            if(!ArchiveCapture.Site(site)||site[0]=='-')throw new InvalidDataException("站点 ID 格式异常。");
            int season=Number(row[3],9999),episode=Number(row[4],99999);
            if(!episodes.Add((site,season,episode)))
                throw new InvalidDataException("同一番季集有多份稿件，请单独核实。");
            // Never invent a collection for an unassigned video. The full
            // archive assessment will still require a confirmed association.
            var collection=row[5]=="—"?"":row[5];
            if(collection!=""){
                if(!ArchiveCapture.Id(collection)||
                    series.TryGetValue((site,season),out var previous)&&previous!=collection||
                    owners.TryGetValue(collection,out var owner)&&owner!=(site,season))
                    throw new InvalidDataException("合集 ID 无效或与番季不能唯一对应。");
                series[(site,season)]=collection;
                owners[collection]=(site,season);
            }
            var state=ArchiveCapture.State(row[6])??throw new InvalidDataException("稿件状态无法识别，请核对原始状态。");
            videos.Add(new(aid,bv,site,season,episode,collection,state));
        }
        if(videos.Count==0||pages==1&&videos.Count!=total)
            throw new InvalidDataException("稿件页缺少明细，或本页条数与声明的总数不一致。");
        return new(uid,captured,page,pages,total,videos.ToArray());
    }

    public static CaptureCollection Members(string uid,DateTimeOffset captured,string collection,string site,
        int season,int total,string text){
        Identity(uid,captured);
        if(!ArchiveCapture.Id(collection)||!ArchiveCapture.Site(site)||site[0]=='-'||season is <1 or >9999||
            total is <0 or >ArchiveCapture.MaxRows)
            throw new InvalidDataException("请核对合集 ID、站点 ID、季号及明确的成员总数。");
        var members=new long[total];
        var aids=new HashSet<long>();
        foreach(var row in Rows(text,MembersHeader,2,total)){
            int index=Number(row[0],total)-1;
            long aid=Aid(row[1]);
            if(members[index]!=0||!aids.Add(aid))throw new InvalidDataException("成员位置或 AID 重复。");
            members[index]=aid;
        }
        if(aids.Count!=total)
            throw new InvalidDataException("位置不全，请粘贴逐条成员明细，不能用合集摘要代替。");
        return new(uid,captured,collection,site,season,total,members);
    }
}
