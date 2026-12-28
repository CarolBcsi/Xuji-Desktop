using System.Text.Json;

namespace Xuji.Core;

public sealed partial class Store {
    // A display hint only. Publishing still requires the matching original and
    // render evidence. No network address from an old receipt is ever opened.
    internal EditionMark LibraryCaption(LocalEpisodeFile raw,ShowRow owner,int season,int subject,string? sourceDigest=null){
        var tag=EditionTags.Classify("",Path.GetFileNameWithoutExtension(raw.Path));
        if(raw.Show!=owner.Id)return new("冲突",false,"原片归属变化");
        if(tag.Extra)return tag;
        if(ReadWatch(raw.Show,season,raw.Episode) is {} saved){
            // Receipts are stored as JSON. Missing members can deserialize to
            // null despite the non-nullable declarations on these records.
            if(saved.Subject!=subject||saved.Gap is not {Kind:WatchKind} gap||saved.Route is not {Attachment:false} route||
               gap.Id!=raw.Show||gap.Season!=season||gap.Episode!=raw.Episode||gap.Site!=route.Source||
               route.Show!=raw.Show||route.Episode!=raw.Episode||route.Season!=season||
               string.IsNullOrWhiteSpace(route.Source)||string.IsNullOrWhiteSpace(route.Title)||
               string.IsNullOrWhiteSpace(saved.Line)||saved.Size!=raw.Bytes||
               !string.Equals(saved.Source,raw.Path,StringComparison.OrdinalIgnoreCase)||
               saved.Digest is not {Length:64}||!saved.Digest.All(char.IsAsciiHexDigit)||
               sourceDigest!=null&&sourceDigest!=saved.Digest)
                return new("冲突",false,"接收记录变化");
            if(ReceiptLineBlocked(saved))throw new InvalidDataException(PlaybackLineBlocklist.Rejected);
            var verified=VerifiedCaption(saved);
            if(tag.Language=="冲突"||verified.Language=="冲突"||verified.Extra)return tag.Language=="冲突"?tag:verified;
            return verified.Reason=="实片字幕"||tag.Language=="未知"?verified:tag;
        }
        if(tag.Language!="冲突"&&ProgrammeAdGuard.ScreenCaption(sourceDigest) is {} actual)
            return ProgrammeAdGuard.NoSubtitles(actual)?new("冲突",false,ProgrammeAdGuard.SubtitleProblem(actual)):
                new(actual,false,"实片字幕");
        if(tag.Language!="未知")return tag;
        string path=raw.Path+".download.json";
        try{
            if(!File.Exists(path))return tag;
            MediaEngine.RejectLinks(path);
            using var input=File.OpenRead(path);
            if(input.Length is <10 or >16384)return tag;
            using var doc=JsonDocument.Parse(input,new(){AllowDuplicateProperties=false,MaxDepth=8});
            var row=doc.RootElement;
            string Read(string key)=>row.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()!:"";
            if(!row.TryGetProperty("ok",out var ok)||ok.ValueKind!=JsonValueKind.True||Read("status")!="downloaded-validated"||
                Read("title")!=owner.Site||!Read("output").Equals(raw.Path,StringComparison.OrdinalIgnoreCase)||
                !Uri.TryCreate(Read("playUrl"),UriKind.Absolute,out var address)||address.Scheme!="https"||!address.IsDefaultPort||
                address.UserInfo!=""||address.IdnHost!=FsdmHost||address.Fragment!=""||address.Query!=""||
                !row.TryGetProperty("media",out var media)||!media.TryGetProperty("duration",out var len)||
                !len.TryGetDouble(out var seconds)||!EpisodeDurationConsensus.Valid(seconds))return tag;
            string prefix="/vodplay/"+owner.Id+"-",suffix="-"+raw.Episode+".html";
            var route=address.AbsolutePath;
            if(!Read("playUrl").Equals(FsdmOrigin+route,StringComparison.OrdinalIgnoreCase)||
                !route.StartsWith(prefix,StringComparison.Ordinal)||!route.EndsWith(suffix,StringComparison.Ordinal)||
                route.Length<=prefix.Length+suffix.Length||
                !int.TryParse(route.AsSpan(prefix.Length,route.Length-prefix.Length-suffix.Length),
                    System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int line)||line is <1 or >999)
                return tag;
            PlaybackLineBlocklist.Check("FSDM","线路"+line);
            PlaybackLineBlocklist.Check(address);
            return AutomaticEdition("FSDM",tag);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException){
            return tag;
        }
    }
}
