using System.Security.Cryptography;
using System.Text.Json;

namespace Xuji.Core;

// Only these fixed synthetic inputs can enter the lab. Never use names from a feed.
public static class WeekLabAssets {
    sealed record Entry(string Resource,string Folder,string Name,int Bytes,string Sha256);
    static readonly Entry[] Inputs=[
        new("400001-anich-detail.json","weekly","400001-anich-detail.json",102,"106C1406466D0C3AF701E990D4DD37C53A21889D091A6B0A94B9632FF5351378"),
        new("400001-anich-search.json","weekly","400001-anich-search.json",74,"74D70DBD9FD74269AC0DDD74655AFD6B382B80A926C189438F3894EE9B6A662D"),
        new("400001-fsdm-detail.json","weekly","400001-fsdm-detail.json",217,"C78E048DA57F3F96080CEB759FB114FD2103BAD08C0C2EE2099D0D3DFCEF6660"),
        new("400001-fsdm-search.json","weekly","400001-fsdm-search.json",91,"A9085792007B760CC43BFE9992977CADACC8F44D96DA4901623E6822478FF5E7"),
        new("400001-fsdm-update.json","weekly","400001-fsdm-update.json",228,"DB46E323512EF1EE6B2811A05CF5E46CD06C2769D79AD76D98FEF802E1D44888"),
        new("400001-xfdmnext-detail.json","weekly","400001-xfdmnext-detail.json",516,"8D9D961030AE5B50DF7B13CB61238860AD5766952B5EA227C68F9B42F95EBB12"),
        new("400001-xfdmnext-search.json","weekly","400001-xfdmnext-search.json",54,"D6DCA00222F897F5FB8028ED2E6771547479CC4A5FF41588A159223DB785F9F2"),
        new("400001.json","weekly","400001.json",576,"67990D990A142F2350DC2EB90F2D71A95CB338108552DD2C5AB4497C18B0E3D5"),
        new("400002-anich-detail.json","weekly","400002-anich-detail.json",102,"967BC7E566AEA57994AF806197537CEE01E2D2042D786B076A71F0A95B9DB946"),
        new("400002-anich-search.json","weekly","400002-anich-search.json",74,"4C56B977E965E289E67820BAC5348977897593023A124D083B92AFA60568F2C3"),
        new("400002-fsdm-detail.json","weekly","400002-fsdm-detail.json",217,"E83DAFBE06F14A3AF711EF96FED1F4ED20B821A5799B36732543184E12A49C55"),
        new("400002-fsdm-search.json","weekly","400002-fsdm-search.json",91,"8CCC83FBF78A4BFB35F435A3A5D33C5B05BB68572B11DCB9B44D3B8B05259B96"),
        new("400002-fsdm-update.json","weekly","400002-fsdm-update.json",228,"C96D834C4AA6E927A01EA5930810A2FF958C3B8D4972A66977BFD3C333C1226C"),
        new("400002-xfdmnext-detail.json","weekly","400002-xfdmnext-detail.json",460,"083E9F40D5D28E556AC5B4E79338035970EDAA4107310C2666586E062BD2E830"),
        new("400002-xfdmnext-search.json","weekly","400002-xfdmnext-search.json",54,"88EE02E294F5EBE0FCFF4F1A8C3F08055A7124B10B5755C905B3D668A560775D"),
        new("400002.json","weekly","400002.json",576,"C4B7172A75F868605FD2A5988E4BFFF5BA434C6BF20D4281857F6B044499E627"),
        new("calendar.json","weekly","calendar.json",438,"3FA805D659EFF553303FF089715A3D6A86920D5A12F0A390BF4352814116D464"),
        new("片尾.mp4","tail","tail.mp4",7844,"A28A7E3BDEE8F9563994FB7CF0C36F62F98504EC2E068639044BCD53BECC03E4"),
        new("Batch36-S01E03-FSDM.mp4","input","WeekA40.mp4",7752,"DBC217FB2EBD9CED76198BAE4F22E9D27B3361AEFD9651D5C81ED83EC3BD4A54"),
        new("Batch36-S01E05-AniCh.mp4","input","WeekB40.mp4",7923,"37A7E882BA50AE92888090696DB6C62EF55EDB5FD2AE6FDF3E8272BA6940632F")
    ];

    static byte[] Read(Entry entry){
        using var stream=typeof(WeekLabAssets).Assembly.GetManifestResourceStream("Xuji.Lab."+entry.Resource)
            ??throw new InvalidDataException("缺少内置演练素材："+entry.Resource);
        if(stream.Length!=entry.Bytes)throw new InvalidDataException("演练素材大小不符："+entry.Resource);
        byte[] data=new byte[entry.Bytes];
        stream.ReadExactly(data);
        if(Convert.ToHexString(SHA256.HashData(data))!=entry.Sha256)
            throw new InvalidDataException("演练素材校验失败："+entry.Resource);
        return data;
    }

    // The caller supplies a newly allocated private directory. On cancellation or
    // failure it must not reuse the partial directory; no files are deleted here.
    public static void Prepare(string root,DateTimeOffset now,CancellationToken token)=>Prepare(root,now,token,false);
    // Keep the historical byte fixtures for import/compatibility checks.
    // Render exercises use one second of native 1080p colour and tone per clip.
    public static async Task PrepareRenderAsync(string root,DateTimeOffset now,string encoder,CancellationToken token){
        Prepare(root,now,token,true);
        foreach(var (folder,name,colour,hz) in new[]{("input","WeekA40","0x27476D",440),
            ("input","WeekB40","0x107766",570),("tail","tail","0x72435B",310)}){
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(ShelfFiles.Folder(Path.Combine(root,folder)),name+".mp4");
            await MediaEngine.Run(encoder,["-nostdin","-v","error","-n","-f","lavfi","-i",
                $"color=c={colour}:s=1920x1080:r=24","-f","lavfi","-i",$"sine=frequency={hz}:sample_rate=48000",
                "-t","1","-c:v","libx264","-threads","2","-preset","veryfast","-pix_fmt","yuv420p","-c:a","aac","-b:a","48k",path],token)
                .ConfigureAwait(false);
            await ProgrammeQuality.RequireFileAsync(path,encoder,token).ConfigureAwait(false);
        }
    }
    static void Prepare(string root,DateTimeOffset now,CancellationToken token,bool render){
        token.ThrowIfCancellationRequested();
        if(now==default)throw new ArgumentOutOfRangeException(nameof(now));
        root=ShelfFiles.Folder(root);
        if(Directory.EnumerateFileSystemEntries(root).Any())
            throw new InvalidDataException("演练必须使用新的空目录。");

        // Check every resource before writing even the first one.
        var assets=new List<(string Folder,string Name,byte[] Data)>();
        foreach(var entry in Inputs){
            token.ThrowIfCancellationRequested();
            assets.Add((entry.Folder,entry.Name,Read(entry)));
        }
        SiteDetail a=new("WeekA40","星港",1,"日本",3,"ok",[1,2,3,4,5],[1,2,4,5],[],[],[]);
        SiteDetail b=new("WeekB40","云帆",1,"日本",7,"ok",[1,2,3,4],[1,2,4],[],[],[]);
        SiteScan scan=new("FSDM","main",now,[1,2,3,4,5,6,7],
            [a with{Episodes=[],Local=[]},b with{Episodes=[],Local=[]}]);
        assets.Add(("catalog","catalog.json",JsonSerializer.SerializeToUtf8Bytes(scan)));
        assets.Add(("catalog","detail-WeekA40-1.json",JsonSerializer.SerializeToUtf8Bytes(a)));
        assets.Add(("catalog","detail-WeekB40-1.json",JsonSerializer.SerializeToUtf8Bytes(b)));

        foreach(var name in new[]{"weekly","catalog","input","tail","drop","queue"}){
            token.ThrowIfCancellationRequested();
            var path=Path.Combine(ShelfFiles.Folder(root),name);
            if(Path.Exists(path))throw new IOException("演练目录发生变化，请重新创建。");
            Directory.CreateDirectory(path);
            ShelfFiles.Folder(path);
        }
        foreach(var item in assets){
            token.ThrowIfCancellationRequested();
            if(render&&item.Folder is "input" or "tail")continue;
            var folder=ShelfFiles.Folder(Path.Combine(root,item.Folder));
            using var file=new FileStream(Path.Combine(folder,item.Name),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            file.Write(item.Data);
            file.Flush(true);
            file.Position=0;
            if(!SHA256.HashData(file).AsSpan().SequenceEqual(SHA256.HashData(item.Data)))
                throw new IOException("演练文件写入校验失败："+item.Name);
        }
        token.ThrowIfCancellationRequested();
    }
}
