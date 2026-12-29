using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A combined upload is registered under the *first* episode. Inspect
    // membership as well as the actual paths of all P files and custom tails.
    bool TrackingReferenced(long collection,int ep,HashSet<string> paths){
        bool Refers(JsonElement obj){
            switch(obj.ValueKind){
                case JsonValueKind.Object:
                    return obj.EnumerateObject().Any(p=>Refers(p.Value));
                case JsonValueKind.Array:
                    return obj.EnumerateArray().Any(Refers);
                case JsonValueKind.String:
                    string text=obj.GetString()!;
                    if(Path.IsPathFullyQualified(text))return paths.Contains(Path.GetFullPath(text));
                    // PartList/Parts are themselves serialized JSON arrays.
                    if(text.StartsWith("[{")&&text.Contains("File")&&text.Contains(':')){
                        using var nested=JsonDocument.Parse(text);
                        return Refers(nested.RootElement);
                    }
                    break;
            }
            return false;
        }
        bool Linked(string json){
            if(!json.Contains(@":\")&&!json.Contains(":/"))return false;
            using var body=JsonDocument.Parse(json);
            return Refers(body.RootElement);
        }
        if(MigrationTable("native_part_manifest")){
            using var q=Cmd("""
                SELECT m.season,m.head,m.episodes,m.parts FROM native_part_manifest m
                JOIN native_posts p ON p.uid=m.uid AND p.season=m.season AND p.ep=m.head AND p.digest=m.digest
                """);
            using var r=q.ExecuteReader();
            while(r.Read()){
                if(r.GetInt64(0)==collection){
                    if(r.GetInt32(1)==ep)continue;
                    if((JsonSerializer.Deserialize<int[]>(r.GetString(2))??throw new InvalidDataException()).Contains(ep))
                        return true;
                }
                if(Linked(r.GetString(3)))return true;
            }
        }
        if(MigrationTable("native_reviews")){
            using var q=Cmd("SELECT season,ep,record FROM native_reviews");
            using var r=q.ExecuteReader();
            while(r.Read()){
                var body=r.GetString(2);
                if(!Linked(body))continue;
                if(r.GetInt64(0)!=collection||r.GetInt32(1)!=ep)return true;
                var row=JsonSerializer.Deserialize<NativeReview>(body,WatchJson)??throw new InvalidDataException();
                if(row.Collection!=collection||row.Episode!=ep||row.PendingEdit!=null||row.Edit!=null||
                   row.ManualSource!=null||row.Action is not (NativeReview.Public or NativeReview.Stop))return true;
            }
        }
        if(MigrationTable("native_part_library")){
            using var q=Cmd("SELECT registration FROM native_part_library WHERE season<>$0 OR ep<>$1",collection,ep);
            using var r=q.ExecuteReader();
            while(r.Read())if(Linked(r.GetString(0)))return true;
        }
        foreach(var table in new[]{"native_historical_edit","native_historical_repost","native_public_series_edit",
                "native_held_episode_split","native_series_split_policy","native_episode_posting_mode","native_pending_series_split","native_series_split_backlog"}){
            if(!MigrationTable(table))continue;
            string sql=table switch{
                "native_held_episode_split"=>"SELECT record FROM native_held_episode_split",
                "native_series_split_policy" or "native_episode_posting_mode" or "native_pending_series_split"=>"SELECT recipe FROM "+table+" WHERE enabled=1",
                "native_series_split_backlog"=>"SELECT review FROM native_series_split_backlog",
                _=>"SELECT record FROM "+table+" WHERE confirmed=0"
            };
            using var q=Cmd(sql);
            using var r=q.ExecuteReader();
            while(r.Read())if(Linked(r.GetString(0)))return true;
        }
        return false;
    }
}
