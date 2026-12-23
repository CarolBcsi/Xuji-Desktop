using System.Text.Json;

namespace Xuji.Core;

// The portable catalog never retains account, media path, submission receipt or upload fields.
public sealed record CreatorTitleCatalog(TitlePlan[] Plans,TitlePrior[] History){
    static string FileName=>Path.Combine(AppContext.BaseDirectory,"creator-titles.json");
    static FileStream Open(string path){
        if(!Path.IsPathFullyQualified(path)||Path.GetFullPath(path).StartsWith(@"\\")||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType!=DriveType.Fixed)
            throw new InvalidDataException("仅支持本地固定磁盘上的资料。");
        MediaEngine.RejectLinks(path);
        var stream=File.OpenRead(path);
        if(stream.Length<=32*1024*1024)return stream;
        stream.Dispose();
        throw new InvalidDataException("标题目录过大。");
    }
    static bool TextOk(string? s)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=512&&!s.Any(char.IsControl)&&
        !s.Contains("://")&&!s.Contains('\\');
    static bool ValidId(string? id)=>id is {Length:>0 and <=16}&&id[0]!='0'&&id.All(char.IsAsciiDigit);
    static CreatorTitleCatalog Validate(CreatorTitleCatalog? data){
        if(data?.Plans==null||data.History==null||
           data.Plans.Any(p=>p==null||!ValidId(p.Collection)||!TextOk(p.Show)||!TextOk(p.Template))||
           data.History.Any(h=>h==null||!ValidId(h.Collection)||!TextOk(h.Show)||h.Episode is <1 or >99999||
               (h.Title!=""&&!TextOk(h.Title))))
            throw new InvalidDataException("标题资料不完整或含非标题内容。");
        return data;
    }
    public static CreatorTitleCatalog Load(){
        if(!File.Exists(FileName))return new([],[]);
        using var file=Open(FileName);
        try{return Validate(JsonSerializer.Deserialize<CreatorTitleCatalog>(file));}
        catch(JsonException e){throw new InvalidDataException("标题资料格式不正确。",e);}
    }
    // Import only the two explicitly selected-folder snapshots, never execute a script or scan subfolders.
    public static CreatorTitleCatalog FromSnapshots(string folder){
        using var a=Open(Path.Combine(folder,"plan.json"));
        using var b=Open(Path.Combine(folder,"pipeline_state.json"));
        using var plan=JsonDocument.Parse(a);
        using var queue=JsonDocument.Parse(b);
        var plans=new List<TitlePlan>();
        var history=new List<TitlePrior>();
        static string Field(JsonElement row,string key)=>row.GetProperty(key).ToString().Trim();
        foreach(var row in queue.RootElement.GetProperty("items").EnumerateArray())
            history.Add(new(Field(row,"seasonId"),Field(row,"anime"),row.GetProperty("ep").GetInt32(),Field(row,"title")));
        var occupied=history.Select(h=>(h.Collection,h.Episode)).ToHashSet();
        foreach(var row in plan.RootElement.GetProperty("rows").EnumerateArray()){
            var id=Field(row,"seasonId");var name=Field(row,"anime");
            plans.Add(new(id,name,Field(row,"tpl")));
            foreach(var value in row.GetProperty("collEps").EnumerateArray()){
                var ep=value.GetInt32();
                if(occupied.Add((id,ep)))history.Add(new(id,name,ep,""));
            }
        }
        if(plans.Count+history.Count==0)throw new InvalidDataException("未找到标题资料。");
        return Validate(new(plans.ToArray(),history.ToArray()));
    }
    public void Save(){
        Validate(this);
        string temp=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        MediaEngine.RejectLinks(FileName);
        MediaEngine.RejectLinks(FileName+".bak");
        try{
            using(var stream=File.Open(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                JsonSerializer.Serialize(stream,this);
            if(File.Exists(FileName))File.Replace(temp,FileName,FileName+".bak");
            else File.Move(temp,FileName);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
