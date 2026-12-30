using System.Net;
using System.Text.Json;
using Xuji.Core;

// In-memory service. Only the three permitted collection operations are modelled.
sealed class Fixture:HttpMessageHandler {
    public const long Uid=99,Collection=71,Section=8,Old=202,New=222;
    public const string Show="测试星港",Limited="稿件流量受影响",Open="开放浏览";
    public static string Bv(long aid)=>$"BV{aid:D10}";
    public static int Episode(long aid)=>aid is Old or New?2:(int)aid;
    public static string Name(long aid)=>aid>=1000?$"另一个系列第{aid-1000}话":$"第{Episode(aid)}话【{Show}】【简中字幕】";
    public long[] Members=[1,Old,3,10];
    public static long[] All=>[1,Old,New,3,10];
    public bool Lose,ChangeDetail,ChangeOriginalReason,TwoPages,AddedCopy,RenamedCopy;
    public bool HideNew,NewFirst,OpenOriginal;
    public bool Split,Deleted,WrongPage,WrongOld,WrongNew;
    public long WrongSectionCid;
    public bool RemovedByUser=>Deleted||Split&&!Members.Contains(Old)&&Removes==0;
    public const string Correctable="请修改后重新投稿";
    public static long[] PartIds(long aid)=>[Cid(aid),Cid(aid)+1000];
    object SplitArchive(long aid)=>new{aid,bvid=Bv(aid),title=Name(aid),mid=Uid,
        state=aid==Old?-2:0,state_desc=aid==Old?"退回仅自见":Open,reject_reason=aid==Old?Correctable:"",
        ptime=DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds(),tid=27,videos=2,copyright=1};
    object ActiveArchive(long aid)=>Split&&aid is Old or New?SplitArchive(aid):Archive(aid);
    object SplitDetail(long aid){
        Require(aid!=Old||!Deleted);
        var cids=PartIds(aid);
        if(aid==Old?WrongOld:WrongNew)cids[1]++;
        return new{archive=SplitArchive(aid),videos=cids.Select((cid,i)=>new{cid,page=i+1,mid=Uid,aid})};
    }
    object SplitView()=>new{aid=New,bvid=Bv(New),title=Name(New),owner=new{mid=Uid},state=0,
        cid=Cid(New),videos=2,season_id=Members.Contains(New)?Collection:0,
        pages=PartIds(New).Select((cid,i)=>new{cid=i==1&&WrongPage?cid+1:cid,page=i+1,part=$"第 {i+1} 部分",duration=120})};
    public readonly List<int> ArchivePages=[];
    public readonly List<long> ArchiveDetails=[];
    public int SeasonLists;
    public int Adds,Removes,Orders;
    public int MutateSectionAt;
    public int Writes=>Adds+Removes+Orders;
    public static int State(long aid)=>aid switch{3=>-4,10=>-2,_=>0};
    public static string Status(long aid)=>aid switch{3=>"已锁定",10=>"审核退回",Old=>Limited,_=>Open};
    public static DirectoryVideo Video(long aid)=>new(aid,Bv(aid),Name(aid),State(aid),Status(aid));
    public static long Id(long aid)=>3000+aid;
    static long Cid(long aid)=>5000+aid;
    static void Require(bool valid){if(!valid)throw new Exception("合成平台收到了错误的成员、顺序或重复写入");}
    static object Archive(long aid)=>new{aid,bvid=Bv(aid),title=Name(aid),mid=Uid,state=State(aid),state_desc=Status(aid),
        ptime=DateTimeOffset.UtcNow.AddHours(-2).ToUnixTimeSeconds(),videos=1,copyright=1};
    public static object SectionData(long[] members)=>new{id=Section,type=1,seasonId=Collection,mid=Uid,state=0,
        title="正片",epCount=members.Length};
    public static object[] Episodes(long[] members)=>members.Select(aid=>(object)new{id=Id(aid),aid,sectionId=Section,
        title=Name(aid),state=0,archive=Archive(aid)}).ToArray();
    object Archives(Uri uri){
        int page=int.Parse(uri.Query.TrimStart('?').Split('&').Single(s=>s.StartsWith("pn="))[3..]);
        ArchivePages.Add(page);
        long[] rows=TwoPages?[..Enumerable.Range(1001,52).Select(i=>(long)i),..All]:All;
        if(Deleted)rows=rows.Where(a=>a!=Old).ToArray();
        if(HideNew||NewFirst)rows=rows.Where(a=>a!=New).ToArray();
        if(NewFirst)rows=[New,..rows];
        if(AddedCopy)rows=[333,..rows];
        object Read(long aid)=>aid==333||RenamedCopy&&aid==1051
            ?new{aid,bvid=Bv(aid),title=Name(New),state=0,state_desc=Open,mid=Uid}:ActiveArchive(aid);
        return new{page=new{count=rows.Length},arc_audits=rows.Skip((page-1)*50).Take(50).Select(a=>new{Archive=Read(a)})};
    }
    object ReadDetail(Uri uri){
        var aid=uri.Query=="?bvid="+Bv(Old)?Old:uri.Query=="?bvid="+Bv(New)?New:throw new Exception("查询了无关稿件");
        ArchiveDetails.Add(aid);
        return Split?SplitDetail(aid):Detail(aid);
    }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        var uri=request.RequestUri!;
        var section=SectionData(Members);
        var episodes=Split?Members.Select(aid=>(object)new{id=Id(aid),aid,sectionId=Section,
            title=Name(aid),state=0,cid=aid==WrongSectionCid?Cid(aid)+1000:Cid(aid),archive=ActiveArchive(aid)}).ToArray():Episodes(Members);
        if(uri.AbsolutePath=="/x2/creative/web/season/section"&&MutateSectionAt>0&&--MutateSectionAt==0){
            int index=Array.IndexOf(Members,3L);
            episodes[index]=new{id=9003,aid=3,sectionId=Section,title=Name(3),state=0,archive=Archive(3)};
        }
        object data;
        if(request.Method==HttpMethod.Get){
            if(uri.AbsolutePath=="/x2/creative/web/seasons")SeasonLists++;
            if(uri.AbsolutePath=="/x2/creative/web/season")Require(uri.Query=="?id="+Collection);
            if(uri.AbsolutePath=="/x2/creative/web/season/section")Require(uri.Query=="?id="+Section);
            data=uri.AbsolutePath switch{
                "/x/web-interface/nav"=>new{isLogin=true,mid=Uid,uname="offline"},
                "/x/web/archives"=>Archives(uri),
                "/x2/creative/web/seasons"=>new{total=1,seasons=new[]{new{season=new{id=Collection,title=Show,state=0,mid=Uid,epCount=Members.Length}}}},
                "/x2/creative/web/season"=>new{season=new{id=Collection,title=Show,state=0,mid=Uid,epCount=Members.Length},
                    sections=new{sections=new[]{new{section,episodes}}}},
                "/x2/creative/web/season/section"=>new{section,episodes=new{episodes}},
                "/x/web-interface/view"=>Split?SplitView():new{aid=New,bvid=Bv(New),title=Name(New),owner=new{mid=Uid},cid=Cid(New),pages=new[]{new{cid=Cid(New)}}},
                "/x/vupre/web/archive/view"=>ReadDetail(uri),
                _=>throw new Exception("意外的读取接口")
            };
        }else{
            Require(request.Method==HttpMethod.Post&&request.Content!=null);
            var raw=await request.Content!.ReadAsStringAsync(ct);
            switch(uri.AbsolutePath){
                case "/x2/creative/web/season/section/episodes/add":{
                    var body=JsonSerializer.Deserialize<JsonElement>(raw);
                    var add=body.GetProperty("episodes").EnumerateArray().Single();
                    Require(body.GetProperty("sectionId").GetInt64()==Section&&add.GetProperty("aid").GetInt64()==New&&
                        add.GetProperty("cid").GetInt64()==Cid(New)&&add.GetProperty("title").GetString()==Name(New)&&
                        (RemovedByUser||Members.Contains(Old))&&!Members.Contains(New)&&++Adds==1&&Removes==0);
                    Members=[..Members,New];
                    break;
                }
                case "/x2/creative/web/season/section/episode/del":{
                    Require(Members.Contains(New)&&Members.Contains(Old)&&raw.Split('&').Contains("id="+Id(Old))&&
                        ++Removes==1&&Adds==1&&Orders==0);
                    Members=Members.Where(a=>a!=Old).ToArray();
                    break;
                }
                case "/x2/creative/web/season/section/edit":{
                    var body=JsonSerializer.Deserialize<JsonElement>(raw);
                    var sorts=body.GetProperty("sorts").EnumerateArray().ToArray();
                    long[] desired=[1,New,3,10];
                    Require(sorts.Select(s=>s.GetProperty("id").GetInt64()).SequenceEqual(desired.Select(Id))&&
                        sorts.Select(s=>s.GetProperty("sort").GetInt32()).SequenceEqual([1,2,3,4])&&
                        Members.ToHashSet().SetEquals(desired)&&++Orders==1&&Removes==(RemovedByUser?0:1));
                    Members=desired;
                    break;
                }
                default:throw new Exception("禁止修改账号稿件或调用无关写入接口");
            }
            if(Lose)throw new HttpRequestException(HttpRequestError.ResponseEnded);
            data=new{};
        }
        return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{code=0,data}))};
    }
    object Detail(long aid)=>new{archive=ChangeDetail&&aid==New?
        new{aid,bvid=Bv(aid),title=Name(aid),mid=Uid,state=0,state_desc=Limited}:
        aid==Old?new{aid,bvid=Bv(aid),title=Name(aid),mid=Uid,state=0,state_desc=OpenOriginal?Open:Limited,
            reason=OpenOriginal?"":ChangeOriginalReason?"说明已变化":Limited}:
        Archive(aid),videos=new[]{new{cid=Cid(aid)}}};
}

sealed class OfflineProfile:ICreatorProfile {
    public void ProtectAndSave(byte[] payload)=>throw new NotSupportedException();
    public byte[] OpenProtected()=>JsonSerializer.SerializeToUtf8Bytes(new{
        Format=1,Owner=Fixture.Uid,SavedUtc=DateTime.UtcNow,Entries=new[]{"SESSDATA","bili_jct"}.Select(Name=>
            new{Name,Value="offline-only",ExpiresUtc=DateTime.UtcNow.AddHours(1),HttpOnly=true})});
}
