using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

// Export a closed set of scalar values, never free-form diagnostics or serialized offers.
public static class BatchAudit {
    public const string Header="批次号,创建时间,番剧ID,季,集号,来源代号,范围,模拟投递授权,镜像号,镜像状态,本机接收号,首次发现,失败次数,下次重试,总字节,已传字节,复用字节,正片SHA256,尾段SHA256";
    static string Time(DateTimeOffset? value)=>value?.ToString("O",CultureInfo.InvariantCulture)??"";
    static string Number(long value)=>value.ToString(CultureInfo.InvariantCulture);
    static bool Digest(string value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);

    static string[] Rows(BatchHistory batch){
        if(batch?.Jobs is not {Length:>=1 and <=200}||batch.Id<=0||batch.Full&&batch.Bind)
            throw new InvalidDataException("批次为空、超过 200 集或授权有误。");
        var lines=new SortedDictionary<int,string>();
        var ids=new HashSet<long>();
        foreach(var job in batch.Jobs){
            if(job?.Offer is not {Route:{} route,Gap:{} gap} offer||job.Id<=0||!ids.Add(job.Id)||
               (route.Show,route.Season)!=(batch.Show,batch.Season)||(gap.Id,gap.Season,gap.Episode)!=(route.Show,route.Season,route.Episode)||
               job.Bind!=batch.Bind||job.State is not ("等待" or "传输中" or "退避" or "待复核" or "已撤销" or "已失效" or "已交接")||
               job.IntakeId<0||(job.State=="已交接")!=(job.IntakeId>0)||job.Failures<0||
               offer.Bytes is <=0 or >16L*1024*1024*1024||job.Received<0||job.Received>offer.Bytes||
               job.Resumed<0||job.Resumed>job.Received||!Digest(offer.Digest)||!Digest(offer.TailDigest))
                throw new InvalidDataException("镜像明细不完整或与批次不一致，请刷新后重试。");
            BatchManifest.ValidateIdentity(batch.Show,batch.Season,route.Source,route.Episode);
            // Identifiers are restricted to ASCII letters, digits, '_' and '-'.
            // A leading minus is the only admissible spreadsheet formula prefix.
            var source=route.Source.StartsWith('-')?"'"+route.Source:route.Source;
            var line=string.Join(',',Number(batch.Id),Time(batch.Created),batch.Show,Number(batch.Season),Number(route.Episode),
                source,batch.Full?"整部补全":"指定集",batch.Bind?"是":"否",Number(job.Id),job.State,
                job.IntakeId==0?"":Number(job.IntakeId),Time(gap.FirstSeen),Number(job.Failures),Time(job.Retry),
                Number(offer.Bytes),Number(job.Received),Number(job.Resumed),offer.Digest,offer.TailDigest);
            if(!lines.TryAdd(route.Episode,line))throw new InvalidDataException("批次含重复集号，未导出。");
        }
        return lines.Values.ToArray();
    }

    public static void SaveNew(string file,BatchHistory batch){
        var name=Path.GetFileName(file);
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name!=name.Trim()||
           !".csv".Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("请选择普通的 .csv 文件名。");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
        var lines=Rows(batch);
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                using(var writer=new StreamWriter(stream,new UTF8Encoding(true,true),65536,leaveOpen:true){NewLine="\r\n"}){
                    writer.WriteLine(Header);
                    foreach(var line in lines)writer.WriteLine(line);
                }
                stream.Flush(true);
            }
            ShelfFiles.Folder(folder);
            File.Move(temp,Path.Combine(folder,name),false);
            owned=false;
        }finally{
            if(owned){
                ShelfFiles.Folder(folder);
                File.Delete(temp);
            }
        }
    }
}
