using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Core;

// Core also runs in the Worker, which has no WindowsDesktop reference.
internal static class AniChToken {
    const string Prefix="dpapi:v1:";
    const string Unreadable="当前 Windows 用户无法读取本机 AniCh 登录记录，请重新登录或退出账号。";
    static readonly UTF8Encoding Utf8=new(false,true);
    static bool Valid(string token,string user)=>
        !string.IsNullOrWhiteSpace(token)&&token.Length<=4096&&!token.Any(char.IsControl)&&
        !string.IsNullOrWhiteSpace(user)&&user.Length<=128&&!user.Any(char.IsControl);

    public static string Protect(string token,string user){
        if(!Valid(token,user))throw new InvalidOperationException("AniCh 登录记录无效，请重新登录。");
        byte[] plain=Utf8.GetBytes(token);
        try{return Prefix+Convert.ToBase64String(Transform(plain,user,true));}
        finally{CryptographicOperations.ZeroMemory(plain);}
    }

    public static string Open(string stored,string user){
        // Only unmarked records from earlier versions may contain plaintext.
        if(!stored.StartsWith("dpapi:",StringComparison.OrdinalIgnoreCase))
            return Valid(stored,user)?stored:throw new InvalidDataException(Unreadable);
        if(!stored.StartsWith(Prefix,StringComparison.Ordinal)||stored.Length is >32768||
            stored.Length==Prefix.Length||user.Length>128)throw new InvalidDataException(Unreadable);
        try{
            byte[] plain=Transform(Convert.FromBase64String(stored[Prefix.Length..]),user,false);
            try{
                string token=Utf8.GetString(plain);
                return Valid(token,user)?token:throw new InvalidDataException(Unreadable);
            }finally{CryptographicOperations.ZeroMemory(plain);}
        }catch(Exception ex)when(ex is FormatException or ArgumentException){
            throw new InvalidDataException(Unreadable);
        }
    }

    static byte[] Transform(byte[] bytes,string user,bool protect)=>
        CurrentUserData.Transform(bytes,"Xuji.Studio.AniCh.CurrentUser.v1/"+user,protect,
            protect?"Windows 无法加密 AniCh 登录记录。":Unreadable);
}

internal static class CurrentUserData {
    [StructLayout(LayoutKind.Sequential)]
    struct Blob { public int Length; public IntPtr Data; }
    [DllImport("crypt32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool CryptProtectData(ref Blob input,IntPtr description,ref Blob entropy,
        IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("crypt32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool CryptUnprotectData(ref Blob input,IntPtr description,ref Blob entropy,
        IntPtr reserved,IntPtr prompt,uint flags,out Blob output);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern IntPtr LocalFree(IntPtr block);

    internal static byte[] Transform(byte[] bytes,string context,bool protect,string failure){
        const uint UiForbidden=1; // Current account only, never CRYPTPROTECT_LOCAL_MACHINE.
        byte[] purpose=new UTF8Encoding(false,true).GetBytes(context);
        GCHandle dataPin=default,purposePin=default;
        Blob output=default;
        try{
            dataPin=GCHandle.Alloc(bytes,GCHandleType.Pinned);
            purposePin=GCHandle.Alloc(purpose,GCHandleType.Pinned);
            Blob input=new(){Length=bytes.Length,Data=dataPin.AddrOfPinnedObject()};
            Blob entropy=new(){Length=purpose.Length,Data=purposePin.AddrOfPinnedObject()};
            bool ok=protect
                ?CryptProtectData(ref input,0,ref entropy,0,0,UiForbidden,out output)
                :CryptUnprotectData(ref input,0,ref entropy,0,0,UiForbidden,out output);
            if(!ok||output.Data==0||output.Length is <=0 or >24000)
                throw new InvalidDataException(failure);
            byte[] result=new byte[output.Length];
            Marshal.Copy(output.Data,result,0,result.Length);
            return result;
        }finally{
            if(dataPin.IsAllocated)dataPin.Free();
            if(purposePin.IsAllocated)purposePin.Free();
            if(output.Data!=0){
                if(!protect)for(int i=0;i<output.Length;i++)Marshal.WriteByte(output.Data,i,0);
                LocalFree(output.Data);
            }
        }
    }
}
