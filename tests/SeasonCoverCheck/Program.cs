using System.IO;
using System.Text.Json;
using Xuji.Core;
using Xuji.Desktop;

static class Program {
    [STAThread] static void Main(string[] args){
        var path=Path.GetFullPath(args[0]);
        Directory.CreateDirectory(path);
        var copy=Path.Combine(path,"sandbox.db");
        File.Copy(args[1],copy,false);
        using var db=new Store(copy);
        using var doc=JsonDocument.Parse(File.ReadAllBytes(args[2]));
        var snapshot=doc.RootElement.GetProperty("Snapshot").Deserialize<CreatorDirectory>()!;
        var options=db.UnboundSeasons().ToArray();
        Console.WriteLine($"Unbound candidates: {options.Length}");
        foreach(var candidate in options){
            try{candidate.CheckDirectory(snapshot);}
            catch(InvalidDataException e){Console.WriteLine(e.Message);continue;}
            bool blocked=false;
            try{candidate.CheckDirectory(snapshot with {Seasons=[new DirectorySeason(1,candidate.Title,0,0,[],true)]});}
            catch(InvalidDataException){blocked=true;}
            if(!blocked)throw new Exception("duplicate season");
            blocked=false;
            try{candidate.CheckDirectory(snapshot with {Videos=[new DirectoryVideo(1,"sample",candidate.Title+" 第1话",-2,"")]});}
            catch(InvalidDataException){blocked=true;}
            if(!blocked)throw new Exception("duplicate archive");
            var bytes=BangumiCover.DownloadAsync(candidate.Subject).GetAwaiter().GetResult();
            var result=SeasonCreationWindow.Prepare(bytes);
            if(result.Preview.PixelWidth!=1146||result.Preview.PixelHeight!=717)throw new Exception();
            File.WriteAllBytes(Path.Combine(path,candidate.Subject+".jpg"),result.Bytes);
            var excluded=db.MigrationExcluded(candidate.Show);
            var show=db.Shows().Single(x=>x.Id==candidate.Show);
            db.BindNewSeason(candidate,123456789,1);
            if(db.MigrationExcluded(candidate.Show)!=excluded||db.Shows().Single(x=>x.Id==candidate.Show)!=(show with {Season="123456789"}))
                throw new Exception("permission drift");
            if(db.UnboundSeasons().Any(c=>c.Show==candidate.Show))throw new Exception("bind");
            Console.WriteLine($"PASS {candidate.Label}, {bytes.Length} -> {result.Bytes.Length}, duplicate protection, sandbox bind");
            return;
        }
        throw new Exception("no candidate");
    }
}
