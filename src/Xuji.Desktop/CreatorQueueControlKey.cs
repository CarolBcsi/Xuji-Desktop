using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Xuji.Desktop;

internal sealed record CreatorQueueControlResult(bool Ok,string State,string Message);

internal static class CreatorQueueControlKey {
    // Stable only for this process. A snapshot key can be sent back over the local
    // command pipe, but cannot be decoded into the collection/episode identity.
    static readonly byte[] Secret=RandomNumberGenerator.GetBytes(32);
    const int KeyBytes=18;

    internal static string For(string collection,int episode){
        if(!long.TryParse(collection,NumberStyles.None,CultureInfo.InvariantCulture,out var id)||id<=0||episode<=0)return "";
        string identity=collection+"/"+episode.ToString(CultureInfo.InvariantCulture);
        var digest=HMACSHA256.HashData(Secret,Encoding.UTF8.GetBytes(identity));
        return Convert.ToBase64String(digest.AsSpan(0,KeyBytes)).TrimEnd('=').Replace('+','-').Replace('/','_');
    }
    internal static bool IsValid(string key){
        if(string.IsNullOrEmpty(key)||key.Length!=24||key.Any(c=>!((c>='A'&&c<='Z')||(c>='a'&&c<='z')||(c>='0'&&c<='9')||c is '-' or '_')))return false;
        try{
            string padded=key.Replace('-','+').Replace('_','/');
            padded+=new string('=',(4-padded.Length%4)%4);
            return Convert.FromBase64String(padded).Length==KeyBytes;
        }
        catch(FormatException){return false;}
    }
}
