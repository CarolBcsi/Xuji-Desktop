using System.IO;
using Xuji.Core;

namespace Xuji.Desktop;

// An explicit choice in the current dialog always wins. Broken preferences
// must leave the picker usable, never select a different executable from PATH.
internal static class MediaToolDefaults {
    internal static string Folder(bool output){
        try{
            if(!MediaLibraryPaths.Enabled)return "";
            var paths=MediaLibraryPaths.Read();
            string folder=output?paths.Output:paths.Download;
            return Directory.Exists(folder)?ShelfFiles.Folder(folder):"";
        }catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException){
            return "";
        }
    }
    internal static string Encoder(){
        try{
            if(!File.Exists(RuntimePaths.Database))return "";
            using var db=new Store(RuntimePaths.Database);
            string? path=null;
            db.ReadHome(()=>path=db.ConfiguredEncoder());
            return path!=null&&EnvironmentCheck.Pair(path)?path:"";
        }catch(Exception){return "";}
    }
}
