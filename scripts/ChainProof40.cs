using System.Diagnostics;
using Xuji.Core;
void Check(bool ok,string text){
    if(!ok)throw new InvalidDataException(text);
    Console.WriteLine("PASS "+text);
}
Check(Store.InstalledVersion==args[0],"MSI Core embedded version");
var temp=Directory.CreateTempSubdirectory("xuji-payload40-").FullName;
var database=Path.Combine(temp,"proof.db");
var encoder=Path.GetFullPath(args[2]);
var probe=Path.Combine(Path.GetDirectoryName(encoder)!,"ffprobe.exe");
await InstallAuditTests.Run(temp,Check);
await ToolCheckTests.Run(temp,encoder,probe,Check);
await BackupCompareTests.Run(temp,Check);
await MigrationAuditTests.Run(temp,Check);
