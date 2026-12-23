using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record BatchFile(string Source,int Episode,string Name,string Sha256,long Bytes);

// A local manifest is not a grant of rights. Match the chosen route, then use
// ShelfFiles.Sample and recheck the media digest and length when consuming it.
public sealed record BatchManifest(string Show,int Season,BatchFile[] Files){
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive=true,
        AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,
        RespectNullableAnnotations=true,
        MaxDepth=4,WriteIndented=true
    };

    public static void ValidateIdentity(string show,int season,string source,int episode){
        if(!Regex.IsMatch(show??"",@"\A[A-Za-z0-9]{1,64}\z")||season is <1 or >9999||
           !Regex.IsMatch(source??"",@"\A[A-Za-z0-9_-]{1,64}\z")||episode is <1 or >99999)
            throw new InvalidDataException("清单中的番剧 ID、来源代号或季集号无效。");
    }
    static readonly UTF8Encoding Utf8=new(false,true);
    static void CheckName(string name,string extension){
        if(string.IsNullOrWhiteSpace(name)||name.Length>255||name!=name.Trim()||
           name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
           !extension.Equals(Path.GetExtension(name),StringComparison.OrdinalIgnoreCase)||
           string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(name))||
           Regex.IsMatch(name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]|~[0-9]+(?:\.|\z)")||
           Regex.IsMatch(name.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])\z",
               RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new InvalidDataException("仅支持普通单层 "+extension+" 文件名，不支持路径、设备名或短名称。");
        try{Utf8.GetByteCount(name);}
        catch(EncoderFallbackException ex){throw new InvalidDataException("文件名包含无效字符。",ex);}
    }
    static BatchManifest Validated(BatchManifest value,CancellationToken token){
        if(value?.Files is not {Length:>=1 and <=2000})throw new InvalidDataException("清单须有 1 至 2000 条附件记录。");
        var rows=value.Files.ToArray();
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var episodes=new HashSet<(string,int)>();
        for(int i=0;i<rows.Length;i++){
            token.ThrowIfCancellationRequested();
            var row=rows[i]??throw new InvalidDataException("清单含空记录。");
            ValidateIdentity(value.Show,value.Season,row.Source,row.Episode);
            CheckName(row.Name,".mp4");
            if(!names.Add(row.Name.Normalize())||!episodes.Add((row.Source.ToUpperInvariant(),row.Episode)))
                throw new InvalidDataException("文件名或同一来源的集号重复。");
            if(row.Bytes is <=0 or >16L*1024*1024*1024||row.Sha256 is not {Length:64}||!row.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("附件大小或 SHA-256 无效。");
            rows[i]=row with{Sha256=row.Sha256.ToUpperInvariant()};
        }
        return value with{Files=rows};
    }
    public static BatchManifest Read(string file,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var raw=ShelfFiles.ReadSnapshot(Path.GetDirectoryName(file)??"",Path.GetFileName(file),token);
        try{
            var parsed=JsonSerializer.Deserialize<BatchManifest>(raw,Options)??throw new InvalidDataException("清单为空。");
            return Validated(parsed,token);
        }catch(JsonException ex){
            throw new InvalidDataException("清单 JSON 损坏，字段缺失、重复或格式不符。",ex);
        }
    }
    public static void SaveNew(string file,BatchManifest manifest){
        var name=Path.GetFileName(file);
        CheckName(name,".json");
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
        var data=JsonSerializer.SerializeToUtf8Bytes(Validated(manifest,default),Options);
        if(data.Length>4*1024*1024)throw new InvalidDataException("清单不能超过 4 MiB。");
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                stream.Write(data);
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
