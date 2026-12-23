#:project ../src/Xuji.Core/Xuji.Core.csproj
#:property PublishAot=false
#:property AssemblyName=Xuji.Tests
using Xuji.Core;
using System.Text.Json;
void Test(bool value,string label){if(!value)throw new Exception(label);Console.WriteLine("PASS "+label);}
var a=SourceMatching.Parse("夜樱家的大作战 第二季 第2部分");
Test(a.Season==2&&a.Part==2&&!a.Invalid,"季号与分部并存");
Test(SourceMatching.Parse("夜樱家的大作战 S02 Part2")==a,"Part2 和中文分部一致");
Test(SourceMatching.Parse("夜桜さんちの大作戦 第2期 第2クール") is {Season:2,Part:2},"日文期数和分部");
Test(SourceMatching.Parse("钻石王牌 act2 第二季 第2部分（2026）") is {Season:2,Part:2,Year:2026},"分部后保留年份");
Test(SourceMatching.Parse("作品 第二季 第三季 Part 2").Invalid,"矛盾季号");
Test(SourceMatching.Parse("作品 第二季 Part 1 Part 2").Invalid,"冲突分部");
Test(SourceMatching.Parse("作品 Part 2") is {Season:0,Part:2},"分部不冒充季号");
Test(SourceMatching.Parse("ダイヤのA actⅡ Second Season 第2クール") is {Season:2,Part:2},"英文序数季号");
Test(SourceMatching.Parse("APART2") is {Season:0,Part:0},"普通单词结尾不当作分部");
Test(SourceMatching.Parse("作品 Second Season 第三季 Part 2").Invalid,"跨语言冲突季号");
var aliases=new[]{"作品 第二季 第2部分","作品 第二季"};
Test(SourceMatching.Classify("作品 S2 COUR 2",aliases,2,2026)=="精确","同季同分部");
foreach(var name in new[]{"作品 S1 Part 2","作品 S3 Part 2","作品 S2 Part1","作品 S2","作品 Part 2","作品 S2 Part2 (2025)"})
    Test(SourceMatching.Classify(name,aliases,2,2026)!="精确","排除 "+name);
var temp=Directory.CreateTempSubdirectory("xuji-cour-").FullName;
using var db=new Store(Path.Combine(temp,"fixture.db"));
var file=Path.Combine(temp,"shows.json");
void Import(string id,string site,string alias){
    File.WriteAllText(file,JsonSerializer.Serialize(new{items=new[]{new{id,site,local=site,aliases=new[]{alias},enabled=true,downloadEnabled=true,uploadEnabled=true}}}));
    db.Import(file);
}
Import("a","夜樱家的大作战 第二季 第2部分","夜樱家的大作战 第二季");
Import("b","钻石王牌 act2 第二季 第2部分","钻石王牌 act2 第二季");
Import("c","虚构 第二季 第2部分","虚构 第二季 第1部分");
db.SaveBangumiCalendar([
    new(664389,"夜桜さんちの大作戦 第2期 第2クール","夜樱家的大作战 第二季 第2部分",7,2026),
    new(664395,"ダイヤのA actⅡ Second Season 第2クール","钻石王牌 act2 第二季 第2部分",7,2026),
    new(901,"","夜樱家的大作战 第二季 第1部分",7,2026),
    new(902,"","夜樱家的大作战 第一季 第2部分",7,2026),
    new(903,"","夜樱家的大作战 第二季",7,2026),
    new(904,"","虚构 第二季 第2部分",7,2026)]);
var dry=db.BangumiWatchlist();
Test(db.BangumiFor("a")==null&&dry.Count(x=>x.Status=="唯一精确候选")==2,"只读预览仅两个精确候选");
db.BangumiWatchlist(true);
Test(db.BangumiFor("a")==664389&&db.BangumiFor("b")==664395,"临时库同名续季精确关联");
Test(db.BangumiFor("c")==null,"冲突别名阻断");
Test(db.BangumiWatchlist(true).Count(x=>x.Status=="本次关联")==0,"重复同步不重复绑定");
