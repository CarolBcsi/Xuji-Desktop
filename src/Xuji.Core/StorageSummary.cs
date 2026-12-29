using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace Xuji.Core;

// The desktop sees only aggregates. In particular, these are not candidates
// for a sweep and contain neither a path nor a database write capability.
internal sealed record StorageSlice(string Id,string Name,int Episode,string Category,long Bytes,int Files);
internal sealed record StorageSummary(StorageSlice[] Slices,int Skipped,int Duplicates,int Unresolved,string LastSweep){
    internal const string Unknown="未确认归属",Shared="共享文件";
    internal static readonly string[] Headings=["下载原片","普通出片","正式修订与整组分 P","已通过的修订成片","下载工作区"];
    internal long Bytes=>Slices.Sum(s=>s.Bytes);
    internal int Files=>Slices.Sum(s=>s.Files);
    internal int Titles=>Slices.Where(s=>s.Id.Length!=0).Select(s=>s.Id).Distinct().Count();

    static string Area(StorageFileRow file){
        switch(file.Area){
            case StorageArea.Download:return Headings[0];
            case StorageArea.Output:return Headings[1];
            case StorageArea.Revision:return Headings[2];
            case StorageArea.Approved:return Headings[3];
            case StorageArea.DownloadWork:return Headings[4];
        }
        var pieces=file.RelativePath.Split(Path.DirectorySeparatorChar,3);
        if(pieces.Length!=3)return "工作区散件";
        return pieces[1] switch{
            "审核修订" or "历史限流" or "单集打码" or "模拟缓存"=>pieces[1],
            "offline-intake"=>"本地导入缓存",
            "watch-downloads"=>"下载中间文件",
            _=>"其他工作文件"
        };
    }
    internal static StorageSummary Measure(string database,long uid,MediaFolders paths,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        StorageAttribution index;
        try{
            index=Store.ReadStorageAttribution(database,uid,ct);
        }catch(Exception e)when(e is SqliteException or IOException or UnauthorizedAccessException or
            InvalidDataException or JsonException or InvalidOperationException or InvalidCastException or
            ArgumentException or FormatException or OverflowException or System.Security.SecurityException){
            ct.ThrowIfCancellationRequested();
            index=new(uid,[]);
            index.Incomplete();
        }
        var inventory=StorageInventory.Read(new(paths.Download,paths.Output),ct);
        return Summarize(inventory,index,ct);
    }
    internal static StorageSummary Summarize(StorageInventory inventory,StorageAttribution index,CancellationToken ct){
        // Side-by-side copies in different formats or aliases have no single
        // canonical source. Don't count one of them as the chosen episode.
        var unique=new Dictionary<(string,int,StorageArea),int>();
        var owners=new StorageOwner?[inventory.Files.Length];
        int bad=index.Unresolved;
        for(int i=0;i<owners.Length;i++){
            ct.ThrowIfCancellationRequested();
            var file=inventory.Files[i];
            try{
                var owner=owners[i]=index.Resolve(file);
                if(owner==null||file.Area is not (StorageArea.Download or StorageArea.Output))continue;
                var key=(owner.Id,owner.Episode,file.Area);
                if(!unique.TryAdd(key,i))owners[unique[key]]=owners[i]=null;
            }catch(Exception ex)when(ex is FormatException or ArgumentException or InvalidDataException or OverflowException){
                bad++;
            }
        }
        var buckets=new Dictionary<(string Id,string Name,int Ep,string Category),(long Bytes,int Files)>();
        for(int i=0;i<owners.Length;i++){
            ct.ThrowIfCancellationRequested();
            var file=inventory.Files[i];
            var owner=owners[i];
            var key=(owner?.Id??"",owner?.Name??(file.Shared?Shared:Unknown),owner?.Episode??0,Area(file));
            var old=buckets.GetValueOrDefault(key);
            buckets[key]=(checked(old.Bytes+file.Bytes),old.Files+1);
        }
        ct.ThrowIfCancellationRequested();
        return new(buckets.Select(x=>new StorageSlice(x.Key.Id,x.Key.Name,x.Key.Ep,x.Key.Category,x.Value.Bytes,x.Value.Files))
            .OrderByDescending(s=>s.Bytes).ThenBy(s=>s.Name,StringComparer.Ordinal).ThenBy(s=>s.Episode)
            .ThenBy(s=>s.Category,StringComparer.Ordinal).ToArray(),inventory.Skipped,inventory.Duplicates,bad,index.LastSweep);
    }
}
