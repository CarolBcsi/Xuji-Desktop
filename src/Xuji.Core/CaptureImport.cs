using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public static class CaptureImport {
    public const string PageHeader="账号,采集时间,页码,总页数,档案总数,AID,BVID,站点ID,季,集,合集ID,状态";
    public const string CollectionHeader="账号,采集时间,合集ID,站点ID,季,成员总数,位置,AID";

    // These two schemas contain only short identity tokens; no fields may contain
    // separators, embedded quotes, newlines, spreadsheets expressions or free text.
    static string[] Split(string line,char separator,int width,int number){
        if(line.Length is 0 or >1024)throw new InvalidDataException($"第 {number} 行为空或超长。");
        var fields=line.Split(separator);
        if(fields.Length!=width)throw new InvalidDataException($"第 {number} 行列数错误，请勿增加或隐藏列。");
        for(var i=0;i<fields.Length;i++){
            var value=fields[i];
            if(value.Length>=2&&value[0]=='"'&&value[^1]=='"')value=value[1..^1];
            if(value.Length>64||value.Contains('"')||value.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c)||c=='\uFEFF'))
                throw new InvalidDataException($"第 {number} 行第 {i+1} 列含非法引号、空白或超长字段。");
            if(value.Length>0&&(value[0] is '=' or '+' or '@' or '\''||
               value[0]=='-'&&!(width==12&&i==11&&ArchiveCapture.State(value)!=null)))
                throw new InvalidDataException($"第 {number} 行第 {i+1} 列存在公式或非法前缀。");
            fields[i]=value;
        }
        return fields;
    }

    static T Read<T>(string path,string header,Func<IEnumerable<string[]>,T> parse){
        try{
            if(string.IsNullOrEmpty(path)||!Path.IsPathFullyQualified(path)||path.StartsWith('\\')||path.StartsWith('/')||
                path.AsSpan(2).Contains(':')||path.Length!=path.Trim().Length)
                throw new InvalidDataException("请选择本机 CSV 或 TSV 文件。");
            var full=Path.GetFullPath(path);
            var delimiter=Path.GetExtension(full).ToLowerInvariant() switch{
                ".csv"=>',',".tsv"=>'\t',_=>throw new InvalidDataException("文件扩展名须为 .csv 或 .tsv。")
            };
            if(new DriveInfo(Path.GetPathRoot(full)!).DriveType is not (DriveType.Fixed or DriveType.Removable))
                throw new InvalidDataException("不能从网络位置读取文件。");
            var chain=new Stack<string>();
            for(string? p=full;p!=null;p=Path.GetDirectoryName(p))chain.Push(p);
            foreach(var p in chain)
                if(File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("文件和上级目录不能包含链接。");
            using var file=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(file.Length is <=0 or >64*1024*1024)throw new InvalidDataException("文件为空或超过 64 MiB。");
            // Strip an optional UTF-8 BOM but do not auto-detect UTF-16/32 or a legacy code page.
            using var reader=new StreamReader(file,new UTF8Encoding(true,true),detectEncodingFromByteOrderMarks:false);
            var columns=header.Split(',');
            if(!Split(reader.ReadLine()??"",delimiter,columns.Length,1).SequenceEqual(columns))
                throw new InvalidDataException("表头或列顺序与模板不一致，只允许指定业务字段。");
            IEnumerable<string[]> Rows(){
                int row=1;
                while(reader.ReadLine() is string line){
                    if(row>ArchiveCapture.MaxRows)throw new InvalidDataException("记录超过 20 万条。");
                    yield return Split(line,delimiter,columns.Length,++row);
                }
                if(row==1)throw new InvalidDataException("缺少数据行，空合集也需提供声明。");
            }
            return parse(Rows());
        }catch(DecoderFallbackException){throw new InvalidDataException("编码错误，请在 Excel 中保存为 UTF-8 CSV 或 UTF-8 TSV。");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException){
            throw new InvalidDataException("本机清单不可读，请核对文件位置和读取权限。");
        }
    }

    static int Number(string value,int max,bool zero=false){
        if(zero&&value=="0")return 0;
        if(!ArchiveCapture.Id(value)||!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out var n)||n>max)
            throw new InvalidDataException("数字字段超出范围或格式异常，请使用无前导零的十进制整数。");
        return n;
    }
    static string Id(string value)=>ArchiveCapture.Id(value)?value:throw new InvalidDataException("账号、AID 或合集 ID 非有效正整数。");
    static string Site(string value)=>ArchiveCapture.Site(value)?value:throw new InvalidDataException("站点 ID 格式异常。");
    static DateTimeOffset Captured(string value){
        if(!Regex.IsMatch(value,@"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]{1,7})?(?:Z|[+-][0-9]{2}:[0-9]{2})\z")||
            !DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)||time<DateTimeOffset.UnixEpoch)
            throw new InvalidDataException("采集时间必须是带时区的 ISO 8601 时间。");
        // The combined batch checks freshness with one shared clock in ArchiveCapture.Evaluate.
        return time;
    }

    public static CapturePage ReadPage(string path)=>Read(path,PageHeader,rows=>{
        using var stream=rows.GetEnumerator();
        if(!stream.MoveNext())throw new InvalidDataException("档案缺少数据行。");
        var first=stream.Current;
        var account=Id(first[0]);var captured=Captured(first[1]);
        int total=Number(first[4],ArchiveCapture.MaxRows),pages=Number(first[3],total),page=Number(first[2],pages);
        var list=new List<CaptureVideo>();
        var aids=new HashSet<long>();var bvids=new HashSet<string>();
        var episodes=new HashSet<(string,int,int)>();
        var series=new Dictionary<(string,int),string>();
        var owners=new Dictionary<string,(string,int)>();
        do{
            var row=stream.Current;
            if(!row.AsSpan(0,5).SequenceEqual(first.AsSpan(0,5)))throw new InvalidDataException("同一文件中的账号、时间或分页声明不一致。");
            if(list.Count>=total-pages+1)throw new InvalidDataException("当前页明细与总页数或档案总数矛盾。");
            var aid=long.Parse(Id(row[5]),CultureInfo.InvariantCulture);var bv=row[6];
            if(!Regex.IsMatch(bv,@"\ABV[0-9A-Za-z]{10}\z")||!aids.Add(aid)||!bvids.Add(bv))
                throw new InvalidDataException("AID 或 BVID 格式异常或重复。");
            var site=Site(row[7]);int season=Number(row[8],9999),episode=Number(row[9],99999);
            var collection=Id(row[10]);
            var state=ArchiveCapture.State(row[11])??throw new InvalidDataException("稿件状态不在支持列表内。");
            if(!episodes.Add((site,season,episode)))throw new InvalidDataException("同番季集存在多个版本，需单独核实。");
            if(series.TryGetValue((site,season),out var old)&&old!=collection||
               owners.TryGetValue(collection,out var owner)&&owner!=(site,season))
                throw new InvalidDataException("合集与番季不能唯一对应。");
            series[(site,season)]=collection;owners[collection]=(site,season);
            list.Add(new(aid,bv,site,season,episode,collection,state));
        }while(stream.MoveNext());
        if(pages==1&&list.Count!=total)throw new InvalidDataException("单页档案条数与声明总数不一致。");
        return new CapturePage(account,captured,page,pages,total,list.ToArray());
    });

    public static CaptureCollection ReadCollection(string path)=>Read(path,CollectionHeader,rows=>{
        using var stream=rows.GetEnumerator();
        if(!stream.MoveNext())throw new InvalidDataException("合集缺少数据行。");
        var first=stream.Current;
        var account=Id(first[0]);var captured=Captured(first[1]);
        var collection=Id(first[2]);var site=Site(first[3]);var season=Number(first[4],9999);
        var count=Number(first[5],ArchiveCapture.MaxRows,true);
        var members=new long[count];
        if(count==0){
            if(first[6]!=""||first[7]!=""||stream.MoveNext())throw new InvalidDataException("空合集仅允许一条声明，位置及 AID 须留空。");
        }else{
            var distinct=new HashSet<long>();
            do{
                var row=stream.Current;
                if(!row.AsSpan(0,6).SequenceEqual(first.AsSpan(0,6)))throw new InvalidDataException("同一合集内身份、采集时间或总数不一致。");
                var index=Number(row[6],count)-1;
                var aid=long.Parse(Id(row[7]),CultureInfo.InvariantCulture);
                if(members[index]!=0||!distinct.Add(aid))throw new InvalidDataException("成员位置或 AID 重复。");
                members[index]=aid;
            }while(stream.MoveNext());
            if(distinct.Count!=count)throw new InvalidDataException("成员明细缺项，必须明确给出所有位置。");
        }
        return new CaptureCollection(account,captured,collection,site,season,count,members);
    });
}
