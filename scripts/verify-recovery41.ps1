#requires -Version 7.2
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version='0.31.0',[Parameter(Mandatory)][string]$Ffmpeg)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try{
 $release="artifacts/setup-$Version"
 $msi=Get-FileHash -LiteralPath "$release/Xuji-Offline-$Version-x64.msi"
 if($msi.Hash -ne (Get-Content -LiteralPath "$release/SHA256.txt")){throw 'Unexpected MSI digest'}
 $manifest=Import-Csv -LiteralPath "$release/payload.csv"
 $line=Get-Content -LiteralPath "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'}
 $extract=$line.Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $extract -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 $folder=Join-Path $PWD.Path ('artifacts/recovery41/'+[Guid]::NewGuid().ToString('N'))
 $refs=Join-Path $folder 'release'
 foreach($dir in @('artifacts','artifacts/recovery41',$folder)){
    if((Test-Path -LiteralPath $dir) -and ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Linked workspace'}
 }
 [void][IO.Directory]::CreateDirectory($refs)
 $ffmpeg=(Resolve-Path -LiteralPath $Ffmpeg).Path
 $probe=Join-Path (Split-Path $ffmpeg) 'ffprobe.exe'
 if([IO.Path]::GetFileName($ffmpeg) -ne 'ffmpeg.exe' -or !(Test-Path -LiteralPath $probe -PathType Leaf)){throw 'Select trusted FFmpeg with ffprobe'}
 $libs='Xuji.Core','Xuji.Desktop','Microsoft.Web.WebView2.Core','Microsoft.Web.WebView2.Wpf','Microsoft.Web.WebView2.WinForms','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3'
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><AssemblyName>Xuji.UiTests</AssemblyName><TargetFramework>net10.0-windows</TargetFramework><UseWPF>true</UseWPF><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>'
 foreach($lib in $libs){
    $name=$lib+'.dll'
    $path=Join-Path $payload $name
    $hash=($manifest|Where-Object Path -eq $name).SHA256
    if(!$hash -or (Get-FileHash -LiteralPath $path).Hash -ne $hash){throw "Unexpected DLL: $lib"}
    Copy-Item -LiteralPath $path -Destination $refs
    $xml+='<Reference Include="'+$lib+'"><HintPath>release/'+$name+'</HintPath></Reference>'
 }
 ($xml+'</ItemGroup></Project>')|Set-Content -LiteralPath (Join-Path $folder 'Proof.csproj')
 Copy-Item -LiteralPath 'scripts/Recovery41.cs' -Destination $folder
 '<configuration><packageSources><clear/></packageSources></configuration>'|Set-Content -LiteralPath "$folder/NuGet.Config"
 dotnet build $folder -c Release -p:NuGetAudit=false
 if($LASTEXITCODE){throw 'Build failed'}
 $bin=Join-Path $folder 'bin/Release/net10.0-windows'
 foreach($lib in $libs){
    $name=$lib+'.dll'
    if((Get-FileHash -LiteralPath (Join-Path $bin $name)).Hash -ne ($manifest|Where-Object Path -eq $name).SHA256){throw "Non-release test reference: $lib"}
 }
 "PASS 08-46.03 verified $Version release DLLs; MSI=$($msi.Hash)"
 "WORKSPACE=$([IO.Path]::GetFileName($folder))"
 foreach($stage in 'prepare','hold','restore','verify'){
    & (Join-Path $bin 'Xuji.UiTests.exe') $Version $folder $ffmpeg $probe $stage
    if($LASTEXITCODE){throw "Failed $stage"}
 }
 'PASS 08-46.03 受控测试媒体目录预览、取消、隔离、重开恢复及可用空间核对，原素材与未批准文件不变'
}finally{Pop-Location}

