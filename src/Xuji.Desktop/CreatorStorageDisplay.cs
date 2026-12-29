using Xuji.Core;

namespace Xuji.Desktop;

public sealed partial class CreatorWorkspace {
    static string StorageSize(long bytes)=>bytes switch{
        <1024=>$"{bytes:N0} B",<1048576=>$"{bytes/1024d:N1} KiB",_=>SpaceSize(bytes)
    };
    internal sealed record StorageLine(string Label,long Bytes,int Files,string Note,StorageLine[]? Details=null,bool Assigned=false){
        public string Size=>StorageSize(Bytes);
        public string FileCount=>Files.ToString("N0");
        public string Description=>$"{Label} · {FileCount} 个文件 · {Size}";
        public override string ToString()=>Description;
    }
    // Aggregate off the dispatcher. Searching and paging use only these values,
    // never a new filesystem traversal or an open database connection.
    internal sealed record StorageDisplay(long Bytes,int Files,int Titles,StorageLine[] Categories,StorageLine[] Works,
        int Skipped,int Duplicates,int Unresolved,string LastSweep){
        internal static StorageDisplay Build(StorageSummary summary,CancellationToken token){
            token.ThrowIfCancellationRequested();
            static StorageLine[] BySize(IEnumerable<StorageLine> items)=>items.OrderByDescending(x=>x.Bytes)
                .ThenBy(x=>x.Label,StringComparer.CurrentCultureIgnoreCase).ToArray();
            static StorageLine Category(string name,IEnumerable<StorageSlice> rows)=>
                new(name,rows.Sum(x=>x.Bytes),rows.Sum(x=>x.Files),"");
            var uses=summary.Slices.ToLookup(s=>s.Category,StringComparer.Ordinal);
            var categories=BySize(StorageSummary.Headings.Concat(uses.Select(g=>g.Key))
                .Distinct(StringComparer.Ordinal).Select(label=>Category(label,uses[label])));
            var works=new List<StorageLine>();
            var groups=summary.Slices.GroupBy(s=>(s.Id,Special:s.Id==""?s.Name:"")).ToArray();
            var names=groups.GroupBy(g=>g.First().Name,StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g=>g.Key,g=>g.Count(),StringComparer.OrdinalIgnoreCase);
            var labels=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            foreach(var group in groups){
                token.ThrowIfCancellationRequested();
                var name=group.First().Name;
                bool assigned=group.Key.Id!="";
                string note;
                StorageLine[] details;
                if(assigned){
                    if(names[name]>1){
                        int order=labels[name]=labels.GetValueOrDefault(name)+1;
                        name+=$" · 同名 {order}";
                    }
                    details=BySize(group.GroupBy(x=>x.Episode).Select(episode=>{
                        token.ThrowIfCancellationRequested();
                        var areas=BySize(episode.GroupBy(x=>x.Category).Select(area=>Category(area.Key,area)));
                        var parts=string.Join("  ·  ",areas.Select(a=>a.Label+" "+a.Size));
                        return new StorageLine(episode.Key>0?$"第 {episode.Key} 集":"集号待核",
                            areas.Sum(a=>a.Bytes),areas.Sum(a=>a.Files),parts);
                    }));
                    note="按集占用从大到小，选择一集查看各项用途。";
                }else{
                    details=BySize(group.GroupBy(x=>x.Category).Select(area=>Category(area.Key,area)));
                    note=name==StorageSummary.Shared?"同一文件有多个硬链接，只计一次。无法归给单部作品，以下按用途列出。":
                        "名称、集号或归档记录缺失或冲突，暂不归入作品。以下按用途列出。";
                }
                works.Add(new(name,details.Sum(x=>x.Bytes),details.Sum(x=>x.Files),note,details,assigned));
            }
            token.ThrowIfCancellationRequested();
            return new(summary.Bytes,summary.Files,summary.Titles,categories,BySize(works),summary.Skipped,
                summary.Duplicates,summary.Unresolved,summary.LastSweep);
        }
    }
}
