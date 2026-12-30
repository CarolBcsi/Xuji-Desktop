using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // Old inspection rows identify the original by a hash, not a collection.
    // Reports supply candidates only. Reconstruct the full key before using one.
    static readonly object LegacyReportGate=new();
    static (string Root,long Uid,string Evidence,DirectoryVideo[] Videos)? legacyVideos;
    static DirectoryVideo[] LegacyRestrictedVideos(long uid,Dictionary<long,HistoricalRepairEvidence> proofs){
        var root=Path.Combine(RuntimePaths.TestDirectory??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji"),"CreatorReports");
        if(!Directory.Exists(root))return [];
        var key=string.Join("|",proofs.OrderBy(p=>p.Key).Select(p=>p.Key+":"+p.Value.Identity));
        lock(LegacyReportGate){
            if(legacyVideos is {} old&&old.Root==root&&old.Uid==uid&&old.Evidence==key)return old.Videos;
            var folder=ShelfFiles.Folder(root);
            var prefix=uid.ToString(CultureInfo.InvariantCulture)+"-";
            var videos=new HashSet<DirectoryVideo>();
            foreach(var file in Directory.EnumerateFiles(folder,prefix+"*.json")){
                var name=Path.GetFileName(file);
                if(name.Length!=prefix.Length+37||!Guid.TryParseExact(name.AsSpan(prefix.Length,32),"N",out _))continue;
                try{
                    using var input=File.OpenRead(ShelfFiles.Manifest(folder,name));
                    var report=NativeArchiveHistory.Read(input,uid);
                    foreach(var v in report.View.Videos)
                        if(v.Aid is long aid&&proofs.ContainsKey(aid)&&v.State is int state)
                            videos.Add(new(aid,v.Bvid,v.Title,state,v.Reason));
                }catch(Exception e)when(e is InvalidDataException or JsonException or ArgumentException or IOException or UnauthorizedAccessException){
                    continue;
                }
            }
            var rows=videos.ToArray();
            legacyVideos=(root,uid,key,rows);
            return rows;
        }
    }
    List<(long Collection,int Episode,long Aid,string ShowId,int Subject,int Season,HistoricalRepairEvidence Proof)>
        LegacyHistoricalProhibitions(long uid){
        if(!MigrationTable("native_repair_evidence"))return [];
        var proofs=new Dictionary<long,HistoricalRepairEvidence>();
        var filter=MigrationTable("native_history_prohibitions")?
            " AND NOT EXISTS(SELECT 1 FROM native_history_prohibitions h WHERE h.uid=e.uid AND h.aid=e.aid AND h.identity=e.identity)":"";
        using(var cmd=Cmd("SELECT aid,identity,code,cid,observed FROM native_repair_evidence e WHERE uid=$0"+filter,uid))
        using(var rows=cmd.ExecuteReader()){
            while(rows.Read()){
                long ticks=rows.GetInt64(4);
                if(ticks<=0||ticks>DateTimeOffset.MaxValue.UtcTicks)continue;
                var proof=new HistoricalRepairEvidence(rows.GetString(1),rows.GetString(2),rows.GetInt64(3),new DateTimeOffset(ticks,TimeSpan.Zero));
                if(proof.Prohibited)proofs.Add(rows.GetInt64(0),proof);
            }
        }
        if(proofs.Count==0)return [];
        var candidates=LegacyRestrictedVideos(uid,proofs);
        if(candidates.Length==0)return [];
        var candidatesByEpisode=candidates.Select(v=>{
            var labels=NativeOrder.Labels.Matches(v.Title.Normalize(NormalizationForm.FormKC));
            return (v,ep:labels.Count==1&&NativeOrder.TryNumber(labels[0],out int episode)?episode:0);
        }).Where(x=>x.ep>0).ToArray();
        var links=RepairBindings(uid);
        var subjects=BoundSubjects();
        var calendar=BangumiEntries().ToDictionary(e=>e.Id);
        var result=new List<(long,int,long,string,int,int,HistoricalRepairEvidence)>();
        foreach(var show in Shows()){
            if(!long.TryParse(show.Season,out var collection)||collection<=0||
               !subjects.TryGetValue(show.Id,out var subject)||!calendar.TryGetValue(subject,out var entry))continue;
            int season=WatchSeasonForReturn(show,entry);
            if(season<=0)continue;
            foreach(var source in NativeRepairPlan.ProtectionSources(links,show.Id,subject,collection))
            foreach(var (v,ep) in candidatesByEpisode){
                var item=new NativeRepairItem(uid,show.Id,subject,season,source,ep,v,source,"","","");
                var proof=proofs[v.Aid];
                if(HistoricalRepairEvidence.Key(item)==proof.Identity)
                    result.Add((source,ep,v.Aid,show.Id,subject,season,proof));
            }
        }
        return result;
    }
}
