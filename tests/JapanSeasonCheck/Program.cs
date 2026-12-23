using Xuji.Core;

static partial class Program {
    static void Check(bool ok,string label){
        if(!ok)throw new Exception(label);
        Console.WriteLine("PASS "+label);
    }
    static async Task Main(string[] args){
        if(args is ["--regression"]){
            var root=Directory.CreateTempSubdirectory("Xuji-Calendar-").FullName;
            RuntimePaths.TestDirectory=root;
            await BangumiCalendarTests.Run(root,Check);
            await MovieDates();
            return;
        }
        if(args is ["--media"]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var ct=timeout.Token;
            foreach(int id in new[]{639278,626870,696348}){
                var one=(await SubjectSearch.FindAsync("#"+id,0,0,0,ct)).Items.Single();
                Check(one.Entry.Id==id,$"#{id} {one.Format} {one.Entry.Chinese}");
                var cover=await BangumiCover.DownloadAsync(id,ct);
                Check(cover.Length>1000,$"#{id} JPEG {cover.Length} bytes");
                var season=await BangumiSynopsis.SeasonAsync(id,ct);
                var episode=await BangumiSynopsis.EpisodeAsync(id,1,ct);
                Check(season.Length>0&&episode!=season,$"#{id} 作品 {season.Length} 字，单集 {episode.Length} 字");
                var list=await TrackingCalendar.FetchAsync(id,ct);
                Check(list[0].Airdate==one.Date&&(id==696348?list.Length>1:list.Length==1),$"#{id} {list.Length} 集 日期 {list[0].Airdate}");
            }
            return;
        }
        if(args is ["--public"] or ["--public",_]){
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var ct=timeout.Token;
            var known=new Dictionary<int,JapanSeasonCandidate>();
            foreach(var id in new[]{632061,638081,630160,593863,639278,696348}){
                var item=await JapanSeason.VerifyAsync(id,ct);
                Check(item.Id==id&&item.Origin==(id==593863?JapanOrigin.Other:JapanOrigin.Japan),
                    $"{item.Title} {item.Format} {item.Date} {item.Status} {item.Evidence}");
                known.Add(id,item);
            }
            var data=await JapanSeason.DiscoverAsync(2026,4,new Progress<string>(Console.WriteLine),ct);
            Check(known.All(x=>data.Count(y=>y.Id==x.Key&&y.Type==x.Value.Type&&y.Origin==x.Value.Origin&&y.Date==x.Value.Date)==1),"六个条目的独立详情和季度发现一致");
            if(args.Length==2){
                using var file=new FileStream(args[1],FileMode.CreateNew,FileAccess.Write,FileShare.None);
                using var csv=new StreamWriter(file,new System.Text.UTF8Encoding(true));
                csv.WriteLine("编号,中文名,原名,首播日期,形式,产地,核实依据,作品页");
                static string Escape(string s)=>"\""+("=+-@".Contains(s.TrimStart().FirstOrDefault())?"'":"")+s.Replace("\"","\"\"")+"\"";
                foreach(var row in data.Where(x=>x.Type==2&&x.IsJapan))
                    csv.WriteLine(string.Join(",",new[]{row.Id.ToString(),row.Entry.Chinese,row.Entry.Name,row.Date,row.Format,row.Country,row.Evidence,row.Url}.Select(Escape)));
            }
            foreach(var group in data.GroupBy(x=>x.Type))
                Console.WriteLine($"type {group.Key} 总数 {group.Count()} 日本 {group.Count(x=>x.IsJapan)} 非日本 {group.Count(x=>x.Origin==JapanOrigin.Other)} 待核 {group.Count(x=>x.Origin==JapanOrigin.Unknown)}");
            foreach(var group in data.Where(x=>x.IsJapan).GroupBy(x=>x.Format))
                Console.WriteLine($"{group.Key} {group.Count()} 例 #{group.First().Id} {group.First().Title}");
            foreach(var example in data.Where(x=>x.Origin==JapanOrigin.Unknown).Take(8))Console.WriteLine($"待核 {example.Evidence}");
            return;
        }
        await Offline();
    }
}
