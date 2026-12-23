using System.Text;
using System.Text.RegularExpressions;

namespace Xuji.Core;

public sealed record CreatorCandidate(string Path,string Title,string Show,string Collection,int Episode,string Status,bool CanChoose);

public static class CreatorInventory {
    static readonly Regex InvalidChars=new(@"[<>:""/\\|?*]");
    static readonly Regex Replacement=new(@"__补档[0-9]*\z");
    static readonly Regex Number=new(@"第\s*([0-9]+)\s*[话話集]");
    static string Stem(string title)=>InvalidChars.Replace(title.Trim(),"_");

    // A configured library stores one subfolder per show. Resolve it through the
    // same unambiguous names and receipts as the queue. An arbitrary user-picked
    // folder still gets a flat scan only, never a recursive drive search.
    internal static CreatorCandidate[] ScanMedia(string folder,CancellationToken token){
        token.ThrowIfCancellationRequested();
        folder=ShelfFiles.Folder(folder);
        MediaFolders? paths=null;
        if(MediaLibraryPaths.Enabled&&File.Exists(RuntimePaths.Database)){
            try{paths=MediaLibraryPaths.Read();}
            catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException){}
        }
        const StringComparison ignore=StringComparison.OrdinalIgnoreCase;
        if(paths==null||!folder.Equals(paths.Output,ignore)&&!string.Equals(Path.GetDirectoryName(folder),paths.Output,ignore))
            return Scan(folder,CreatorTitleCatalog.Load(),token);
        var rows=Scan(folder,new([],[]),token).ToDictionary(x=>x.Path,StringComparer.OrdinalIgnoreCase);
        ShowRow[] owners=[];
        Dictionary<string,(bool Removed,bool Full)> flags=[];
        using(var db=new Store(RuntimePaths.Database))db.ReadHome(()=>{
            owners=db.Shows().ToArray();
            flags=db.LibraryFlags();
        });
        var shows=owners.ToDictionary(x=>x.Id);
        var cuts=LocalEpisodeIndex.Read(paths.Output,owners,token);
        LocalEpisodeFile[] originals=[];
        try{originals=LocalEpisodeIndex.Read(paths.Download,owners,token);}
        catch(Exception e)when(e is IOException or InvalidDataException or UnauthorizedAccessException){}
        var sources=originals.ToDictionary(x=>(x.Show,x.Episode));
        foreach(var file in cuts){
            token.ThrowIfCancellationRequested();
            if(!file.Path.EndsWith(".mp4",ignore)||!folder.Equals(paths.Output,ignore)&&
                !string.Equals(Path.GetDirectoryName(file.Path),folder,ignore))continue;
            if(rows.Count>=2048&&!rows.ContainsKey(file.Path))throw new InvalidDataException("单次最多核对 2048 个 MP4，请选择番剧子目录。");
            var owner=shows[file.Show];
            var raw=sources.GetValueOrDefault((file.Show,file.Episode));
            var receipt=raw==null?null:LocalEpisodeRender.Read(raw.Path,file.Path);
            bool archived=flags.GetValueOrDefault(owner.Id).Removed;
            var status=archived?"已移出名单":receipt==null?"有文件，回执待核":$"{receipt.Media.Height}p · 有出片回执";
            rows[file.Path]=new(file.Path,Path.GetFileNameWithoutExtension(file.Path),owner.Site,owner.Season,
                file.Episode,status,!archived&&receipt!=null);
        }
        return rows.Values.OrderBy(x=>x.Show).ThenBy(x=>x.Episode).ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
    }

    public static CreatorCandidate[] Scan(string folder,CreatorTitleCatalog catalog,CancellationToken token=default){
        token.ThrowIfCancellationRequested();
        folder=ShelfFiles.Folder(folder);
        var files=new List<(string Path,string Stem,int Episode,bool Replacement,string? Error)>();
        foreach(var path in Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly)){
            token.ThrowIfCancellationRequested();
            if(!Path.GetExtension(path).Equals(".mp4",StringComparison.OrdinalIgnoreCase))continue;
            if(files.Count>=2048)throw new InvalidDataException("单次最多核对 2048 个 MP4，请选择较小的目录。");
            var original=Path.GetFileNameWithoutExtension(path);
            var stem=Replacement.Replace(original,"");
            string? error=null;
            try{
                var file=new FileInfo(ShelfFiles.Sample(folder,Path.GetFileName(path)));
                if(!file.Exists||file.Length<=0)error="缺失或空文件";
            }catch(Exception e)when(e is InvalidDataException or IOException or UnauthorizedAccessException){
                error="文件不可用";
            }
            var hit=Number.Match(stem.Normalize(NormalizationForm.FormKC));
            if(!int.TryParse(hit.Groups[1].Value,out int ep)||ep is <1 or >99999)ep=0;
            files.Add((path,stem,ep,stem!=original,error));
        }

        // Generate a title once per collection/episode, never infer ownership from a partial show name.
        var plans=catalog.Plans.ToLookup(p=>p.Collection);
        var history=catalog.History.ToLookup(h=>h.Collection);
        var titles=catalog.History.Where(h=>!string.IsNullOrWhiteSpace(h.Title)).ToLookup(h=>Stem(h.Title));
        var bindings=plans.Select(g=>g.Key).Union(history.Select(g=>g.Key)).Select(id=>{
            var p=plans[id].ToArray();
            var h=history[id].ToArray();
            var shows=(p.Length>0?p.Select(x=>x.Show):h.Select(x=>x.Show)).Distinct().ToArray();
            return (Id:id,Plans:p,History:h,Shows:shows);
        }).ToArray();
        var result=new List<CreatorCandidate>();
        foreach(var group in files.GroupBy(f=>f.Episode)){
            token.ThrowIfCancellationRequested();
            var episode=group.Key;
            var stems=group.Select(f=>f.Stem).ToHashSet();
            var matches=new Dictionary<string,List<(string Id,string Show,TitleSuggestion Suggestion)>>();
            if(episode>0)foreach(var binding in bindings){
                token.ThrowIfCancellationRequested();
                if(binding.Shows.Length==0)continue;
                try{
                    var show=binding.Shows[0];
                    var suggestion=CreatorTitles.Suggest(binding.Id,show,episode,binding.Plans,binding.History);
                    var stem=Stem(suggestion.Title);
                    if(!stems.Contains(stem))continue;
                    if(!matches.TryGetValue(stem,out var list))matches[stem]=list=[];
                    list.Add((binding.Id,binding.Shows.Length==1?show:"",suggestion));
                }catch(InvalidDataException){ /* A conflicting or invalid template cannot identify a file. */ }
            }
            var counts=group.GroupBy(f=>f.Stem).ToDictionary(g=>g.Key,g=>g.Count());
            foreach(var file in group){
                token.ThrowIfCancellationRequested();
                var prior=titles[file.Stem].ToArray();
                var choices=matches.GetValueOrDefault(file.Stem)??[];
                var ids=choices.Select(x=>x.Id).Union(prior.Select(x=>x.Collection)).ToArray();
                var id=ids.Length==1?ids[0]:"";
                var show=choices.Count==1?choices[0].Show:prior.FirstOrDefault()?.Show??"";
                var title=choices.Count==1?choices[0].Suggestion.Title:prior.FirstOrDefault()?.Title??file.Stem;
                var status=file.Error??(file.Replacement?"补档待核":
                    ids.Length>1?"合集歧义":
                    counts[file.Stem]>1?"本地多份成片":
                    prior.Length>0?"本地同名":
                    episode==0?"集号待核":
                    choices.Count!=1?"未匹配":
                    show.Length==0?"番名歧义":
                    choices[0].Suggestion.Duplicate?"本地同集已占用":null);
                result.Add(new(file.Path,title,id==""?"":show,id,episode,status??"可选择",status==null));
            }
        }
        return result.OrderByDescending(x=>x.CanChoose).ThenBy(x=>x.Show).ThenBy(x=>x.Episode)
            .ThenBy(x=>x.Path,StringComparer.Ordinal).ToArray();
    }
}
