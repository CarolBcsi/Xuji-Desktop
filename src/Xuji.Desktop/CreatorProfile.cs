using System.IO;
using System.Security.Cryptography;
using System.Text;
using Xuji.Core;

namespace Xuji.Desktop;

// The user profile is separate from the media library and from versioned app
// directories. No secrets in the database, developer logs, backups or installer.
internal sealed partial class CreatorProfile:ICreatorProfile,IDisposable {
    const int Limit=65536;
    static readonly byte[] Purpose=Encoding.UTF8.GetBytes("Xuji.Studio.Creator.CurrentUser.v1");
    static string Folder=>RuntimePaths.TestDirectory is {} test?Path.Combine(test,"LoginTest"):
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Xuji","SignIn",
            Path.GetFileName(RuntimePaths.Data));
    static string FileName=>Path.Combine(Folder,"local.bin");
    static string PauseName=>Path.Combine(Folder,"platform.pause");
    FileStream? lease;
    internal bool OwnsLogin=>lease is {CanRead:true,CanWrite:true};
    internal static bool Exists=>File.Exists(FileName);
    internal static bool Paused=>File.Exists(PauseName);
    internal void Pause(){
        Acquire();MediaEngine.RejectLinks(PauseName);
        if(!File.Exists(PauseName))using(File.Open(PauseName,FileMode.CreateNew,FileAccess.Write,FileShare.None)){}
        ClearInterruptedFlow();
    }
    internal void ContinueManually(){
        Acquire();MediaEngine.RejectLinks(PauseName);
        ClearInterruptedFlow();
        File.Delete(PauseName);
    }
    internal void Acquire(){
        if(lease!=null)return;
        var dir=Folder;
        if(!Path.IsPathFullyQualified(dir)||dir.StartsWith(@"\\")||
           new DriveInfo(Path.GetPathRoot(dir)!).DriveType!=DriveType.Fixed)throw new IOException();
        MediaEngine.RejectLinks(dir);
        System.IO.Directory.CreateDirectory(dir);
        var lockName=Path.Combine(dir,"creator.lock");
        MediaEngine.RejectLinks(lockName);
        lease=new FileStream(lockName,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    public byte[] OpenProtected(){
        Acquire();MediaEngine.RejectLinks(FileName);
        using var file=new FileStream(FileName,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(file.Length is <=0 or >Limit)throw new CryptographicException();
        var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);
        return ProtectedData.Unprotect(bytes,Purpose,DataProtectionScope.CurrentUser);
    }
    public void ProtectAndSave(byte[] payload){
        Acquire();MediaEngine.RejectLinks(FileName);
        byte[] bytes=ProtectedData.Protect(payload,Purpose,DataProtectionScope.CurrentUser);
        if(bytes.Length>Limit)throw new CryptographicException();
        var path=FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
        bool owned=false;
        try{
            using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                owned=true;output.Write(bytes);output.Flush(true);
            }
            File.Move(path,FileName,true);owned=false;
        }finally{if(owned)File.Delete(path);}
    }
    internal void Forget(){
        Acquire();MediaEngine.RejectLinks(FileName);
        ClearInterruptedFlow();
        ArchiveRemovalWindow.ForgetSavedProfiles();
        File.Delete(FileName);
        if(File.Exists(FileName))throw new IOException();
    }
    public void Dispose(){lease?.Dispose();lease=null;}
}
