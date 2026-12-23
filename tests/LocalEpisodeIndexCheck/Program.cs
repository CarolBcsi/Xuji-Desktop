using System.Text;
using System.Text.Json;
using Xuji.Core;

// Optional read-only audit. The caller supplies only the display list via stdin.
if(args is ["--scan",var folder]){
    Console.InputEncoding=Console.OutputEncoding=new UTF8Encoding(false);
    var owners=JsonSerializer.Deserialize<ShowRow[]>(Console.In.ReadToEnd())??throw new InvalidDataException();
    var files=LocalEpisodeIndex.Read(folder,owners);
    Console.WriteLine(JsonSerializer.Serialize(files.Select(f=>new {f.Show,f.Episode})));
    return;
}
if(args.Length!=0)throw new ArgumentException("Expected no arguments or --scan <absolute folder>");

static void Check(bool ok,string reason){
    if(!ok)throw new Exception(reason);
}
static void Throws<T>(Action action) where T:Exception{
    try{action();}catch(T){return;}
    throw new Exception("Expected "+typeof(T).Name);
}
ShowRow[] shows=[
    new("a","测试 A","甲",true,true,true,"""{"aliases":["别名","重名","备份","已移出","Temp","⚠️ Trailer"],"localAliases":"[\"本地别名\"]"}""",""),
    new("b","测试 B","乙",true,true,false,"""{"aliases":["重 名"]}""",""),
    new("c","测试 C","卷1/2",true,false,false,"{}",""),
];
var temp=Directory.CreateTempSubdirectory("XujiEpisodeCheck-");
try{
    var root=temp.CreateSubdirectory("下载").FullName;
    const int size=1024*1024;
    string Put(string relative,int bytes=size){
        var path=Path.GetFullPath(Path.Combine(root,relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.SetLength(bytes);
        return path;
    }
    LocalEpisodeFile[] Scan()=>LocalEpisodeIndex.Read(root,shows);
    Check(Scan().Length==0,"empty folder");
    var first=Put("甲/《甲》第1集.mp4",size+36);
    var stamp=File.GetLastWriteTimeUtc(first);
    Check(LocalEpisodeIndex.Episode(first,out var title)==1&&title=="甲","parse named episode");
    Check(LocalEpisodeIndex.Episode("《甲》第01集.bak.mp4",out title)==0&&title=="","no partial label");
    Put("别名/《别名》第０２集.MKV");
    Put("《测 试ａ》第3集.MP4");
    Put("测试 B/《测试 b》第4集.mkv");
    Put("卷1 2/《卷1 2》第5集.mp4");
    Put("《本地别名》第6集.mp4");
    Put("甲/《甲》第99999集.mp4");
    var expected=Scan();
    Check(expected.Select(f=>(f.Show,f.Episode)).SequenceEqual([("a",1),("a",2),("a",3),("a",6),("a",99999),("b",4),("c",5)]),
        "site, sanitized local title, aliases, normalized spacing, episode limits, deterministic order");
    Check(expected[0].Path==first&&expected[0].Bytes==size+36&&expected[0].LastWriteUtc==stamp,"metadata");
    using(var locked=new FileStream(first,FileMode.Open,FileAccess.Read,FileShare.None))
        Check(Scan().SequenceEqual(expected),"index must not open the media stream");

    foreach(var name in new[]{
        "《甲》第0集.mp4","《甲》第100000集.mp4","《甲》第7集.mp4.tmp","《甲》第7集.part.mp4",
        "《甲》第7集.备份.mp4","《甲》第7集-预告.mp4","《甲》第7集 第8集.mp4","《甲》第7.5集.mp4",
        "《甲》第7集.mov","《甲》第7话.mp4","第7集《甲》.mp4","《甲》第7集.mp4.mkv","《甲》第7集.mp4.bak",
        "《甲》第7集《乙》第8集.mp4","《备份》第8集.mp4","《已移出》第8集.mp4","《Temp》第8集.mp4","《⚠️ Trailer》第8集.mp4",
        "《甲 》第7集.mp4","《甲.》第7集.mp4","《CON》第7集.mp4"
    }){
        Check(LocalEpisodeIndex.Episode(name,out title)==0&&title=="","reject "+name);
        Put(name);
    }
    foreach(var name in new[]{
        "《甲 第二季》第7集.mp4","《重名》第7集.mp4","甲/《重名》第8集.mkv","重名/《乙》第7集.mp4",
        "甲/《乙》第8集.mp4","乙/《甲》第8集.mp4","其他/《甲》第9集.mp4","甲/子目录/《甲》第10集.mp4",
        ".序集工作区/《甲》第11集.mp4","备份/《甲》第12集.mp4",".待移出_已上传B站/《甲》第13集.mp4",
        "已移出/《甲》第21集.mp4","Temp/《甲》第22集.mp4","⚠️ Trailer/《甲》第23集.mp4",
        "甲/《甲》第14集.mp4","别名/《别名》第14集.mkv","《甲》第014集.mp4","《乙》第15集.mp4","《乙》第15集.mkv",
        "别名/《本地别名》第24集.mp4","甲/《测试 A》第25集.mp4",
    })Put(name);
    Put("《甲》第16集.mp4",size-1);
    var hidden=Put("《乙》第17集.mp4");
    File.SetAttributes(hidden,FileAttributes.Hidden);
    var staged=Put("《乙》第18集.mp4");
    File.SetAttributes(staged,FileAttributes.Temporary);
    Check(Scan().SequenceEqual(expected),"ambiguous, conflicting, partial, staging, nested and duplicate files");
    Check(File.GetLastWriteTimeUtc(first)==stamp&&new FileInfo(first).Length==size+36,"read-only media");
    Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read("下载",shows));
    Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(first,shows));
    Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(Path.Combine(root,"备份"),shows));
    Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(Path.Combine(root,".序集工作区"),shows));
    Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(Path.Combine(root,"Temp"),shows));
    Throws<OperationCanceledException>(()=>LocalEpisodeIndex.Read(root,shows,new CancellationToken(true)));

    using var cancelled=new CancellationTokenSource();
    IEnumerable<ShowRow> Owners(){
        yield return shows[0];
        cancelled.Cancel();
        yield return shows[1];
    }
    Throws<OperationCanceledException>(()=>LocalEpisodeIndex.Read(root,Owners(),cancelled.Token));
    var outside=temp.CreateSubdirectory("outside");
    var target=outside.CreateSubdirectory("本地别名");
    File.Copy(first,Path.Combine(target.FullName,"《本地别名》第19集.mp4"));
    var link=Path.Combine(root,"本地别名");
    try{
        Directory.CreateSymbolicLink(link,target.FullName);
        File.CreateSymbolicLink(Path.Combine(root,"《甲》第20集.mp4"),first);
        Check(Scan().SequenceEqual(expected),"linked file or directory");
        Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(link,shows));
        var ancestor=Path.Combine(temp.FullName,"ancestor");
        Directory.CreateSymbolicLink(ancestor,outside.FullName);
        Throws<InvalidDataException>(()=>LocalEpisodeIndex.Read(Path.Combine(ancestor,"本地别名"),shows));
        Console.WriteLine("PASS file, directory and ancestor symlinks");
    }catch(UnauthorizedAccessException)when(OperatingSystem.IsWindows()){
        Console.WriteLine("SKIP symbolic link creation requires Windows privileges");
    }
    Console.WriteLine("PASS LocalEpisodeIndex");
}finally{
    temp.Delete(true);
}
