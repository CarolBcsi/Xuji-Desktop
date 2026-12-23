using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record SweepInput(string Provider,string Search,string Detail,string Line,int Offset);

// Metadata only: the application resolves the provider against its own inventory
// and rechecks each local response when consuming it, not when saving this plan.
public sealed record SweepManifest(int Format,int Subject,int Season,SweepInput[] Inputs){
    static readonly JsonSerializerOptions Options=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,
        RespectNullableAnnotations=true,
        MaxDepth=4,WriteIndented=true
    };

    static string Label(string value,int max){
        if(string.IsNullOrWhiteSpace(value)||value.Length>max||value!=value.Trim()||
            Regex.IsMatch(value,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))
            throw new InvalidDataException("来源、文件名或线路为空、过长或包含不可见字符。");
        try{return value.Normalize(NormalizationForm.FormKC);}
        catch(ArgumentException ex){throw new InvalidDataException("字段含无效 Unicode。",ex);}
    }
    static string Leaf(string value,bool json=false){
        var key=Label(value,255);
        var ext=Path.GetExtension(value).ToLowerInvariant();
        if((json?ext!=".json":ext is not (".json" or ".html" or ".xml" or ".txt"))||
            string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(value))||
            value.IndexOfAny(Path.GetInvalidFileNameChars())>=0||key.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
            Regex.IsMatch(key,@"~[0-9]+(?:\.|\z)")||
            Regex.IsMatch(key.Split('.')[0].TrimEnd(),@"\A(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9])\z",
                RegexOptions.CultureInvariant|RegexOptions.IgnoreCase))
            throw new InvalidDataException(json?"联搜清单和详情须使用普通 JSON 文件名。":
                "响应须为同目录单层 JSON、HTML、XML 或 TXT 文件名，不接受链接地址、设备名或短名称。");
        return key;
    }
    SweepManifest Checked(string name,CancellationToken token){
        if(Format!=1||Subject<0||Season is <1 or >9999||Inputs is not {Length:>=1 and <=32})
            throw new InvalidDataException("请使用格式 1，核对 Bangumi 编号（未关联填 0）、季号和来源数量（1–32）。");
        var providers=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase){Leaf(name,true)};
        var copy=Inputs.ToArray();
        foreach(var item in copy){
            token.ThrowIfCancellationRequested();
            if(item==null||item.Offset is <-10000 or >10000)
                throw new InvalidDataException("来源不能为空，集号偏移须在 ±10000 以内。");
            if(!providers.Add(Label(item.Provider,128)))throw new InvalidDataException("来源重复，请为每个来源保留一项。");
            if(!files.Add(Leaf(item.Search))||item.Detail!=""&&!files.Add(Leaf(item.Detail,true)))
                throw new InvalidDataException("清单、搜索和详情文件不能重名或复用。");
            if(item.Line!="")Label(item.Line,64);
        }
        return this with{Inputs=copy};
    }
    public void Validate(string name)=>Checked(name,default);
    public static SweepManifest Read(string file,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        var name=Path.GetFileName(file);
        Leaf(name,true);
        var raw=ShelfFiles.ReadSnapshot(Path.GetDirectoryName(file)??"",name,token);
        try{
            var value=JsonSerializer.Deserialize<SweepManifest>(raw,Options)??throw new InvalidDataException("联搜清单为空。");
            return value.Checked(name,token);
        }catch(JsonException ex){
            throw new InvalidDataException("联搜清单格式不符，请核对字段大小写、重复项与缺失项。",ex);
        }
    }
    public void SaveNew(string file){
        var name=Path.GetFileName(file);
        var folder=ShelfFiles.Folder(Path.GetDirectoryName(file)??"");
        var data=JsonSerializer.SerializeToUtf8Bytes(Checked(name,default),Options);
        var stage=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        bool owned=false;
        try{
            using(var stream=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;
                stream.Write(data);
                stream.Flush(true);
            }
            ShelfFiles.Folder(folder);
            File.Move(stage,Path.Combine(folder,name),false);
            owned=false;
        }finally{
            if(owned){
                ShelfFiles.Folder(folder);
                File.Delete(stage);
            }
        }
    }
}
