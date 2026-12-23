using System.Buffers.Binary;
using System.Security.Cryptography;
using Xuji.Core;

public static class PostCoverTests {
    public static async Task Run(string temp,string ffmpeg,Action<bool,string> check){
        var root=Directory.CreateDirectory(Path.Combine(temp,"post-cover-"+Guid.NewGuid())).FullName;
        string FileAt(string name)=>Path.Combine(root,name);
        async Task Reject(string path,string label,string hint=""){
            try{await PostCover.Verify(path,ffmpeg);}
            catch(Exception e)when(e is InvalidDataException or IOException){
                check(e.Message.Contains(hint,StringComparison.Ordinal)&&e.Message.Any(c=>c>127),"06-33 cover "+label);
                return;
            }
            check(false,"06-33 cover should reject "+label);
        }
        var png=FileAt("本机 样图.PNG");
        var jpg=FileAt("本机 样图.jpg");
        foreach(var file in new[]{png,jpg}){
            await MediaEngine.Run(ffmpeg,["-nostdin","-v","error","-n","-f","lavfi","-i","color=c=teal:s=320x180",
                "-frames:v","1","-threads","1","-update","1",file],default);
            var before=File.ReadAllBytes(file);
            var digest=await PostCover.Verify(file,ffmpeg);
            check(digest==Convert.ToHexString(SHA256.HashData(before))&&before.SequenceEqual(File.ReadAllBytes(file)),
                "06-33 cover real decode and immutable "+Path.GetExtension(file));
        }
        var jpeg=FileAt("copy.jpeg");File.Copy(jpg,jpeg);
        check(await PostCover.Verify(jpeg,ffmpeg)==MediaEngine.Hash(jpg),"06-33 cover JPEG extension");
        await Reject(FileAt("missing.jpg"),"missing");
        await Reject("relative.png","relative path","本机");
        await Reject(@"\\localhost\share\image.png","UNC before access","网络");
        await Reject("//localhost/share/image.jpg","forward slash UNC","网络");
        await Reject(png+":stream.jpg","alternate data stream","备用数据流");
        var fake=FileAt("fake.jpg");File.Copy(png,fake);
        await Reject(fake,"mismatched signature","JPEG");
        var gif=FileAt("wrong.gif");File.Copy(jpg,gif);
        await Reject(gif,"unsupported extension","只支持");
        var broken=FileAt("broken.jpg");
        File.WriteAllBytes(broken,[255,216,255,192,0,11,8,0,16,0,16,1,1,17,0,255,217]);
        await Reject(broken,"JPEG without scan","扫描数据");
        File.WriteAllBytes(broken,[255,216,255,192,0,11,8,0,16,0,16,1,1,17,0,255,218,0,8,1,1,255,0,63,0,32,21,12,255,217]);
        await Reject(broken,"valid dimensions but nondecodable","解码");
        var wrong=FileAt("broken.png");var pixels=File.ReadAllBytes(png);
        File.WriteAllBytes(wrong,pixels[..^12]);
        await Reject(wrong,"truncated PNG","不完整");
        pixels[^1]^=1;
        File.WriteAllBytes(wrong,pixels);
        await Reject(wrong,"PNG checksum","校验失败");
        pixels[^1]^=1;
        BinaryPrimitives.WriteUInt32BigEndian(pixels.AsSpan(16),8192);
        BinaryPrimitives.WriteUInt32BigEndian(pixels.AsSpan(20),8192);
        File.WriteAllBytes(wrong,pixels);
        await Reject(wrong,"pixel cap before decode","像素");
        using(var excessive=File.Create(wrong))excessive.SetLength(10*1024*1024+1);
        await Reject(wrong,"file cap before allocation","10 MiB");
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        bool stopped=false;
        try{await PostCover.Verify(png,ffmpeg,cancel.Token);}
        catch(OperationCanceledException){stopped=true;}
        check(stopped,"06-33 cover cancellation");
    }
}
