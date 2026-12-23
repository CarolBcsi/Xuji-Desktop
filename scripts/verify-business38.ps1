param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,[Parameter(Mandatory)][string]$Ffmpeg,[switch]$SeasonDesk)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $folder=Join-Path $PWD.Path ('artifacts/chain-proof-'+[guid]::NewGuid().ToString('N'))
 $refs=Join-Path $folder 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $manifest=Import-Csv -LiteralPath "artifacts/setup-$Version/payload.csv"
 $line=Get-Content "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'}
 $dir=$line.Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 function Verified($name){
    $path=Join-Path $payload $name
    if((Get-FileHash -LiteralPath $path).Hash -ne ($manifest|Where-Object Path -eq $name).SHA256){throw 'Unexpected binary'}
    return $path
 }
 $worker=Verified 'worker\Xuji.Worker.exe'
 foreach($child in 'worker\Xuji.Worker.dll','worker\Xuji.Core.dll'){[void](Verified $child)}
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><AssemblyName>Xuji.Tests</AssemblyName><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>'
 foreach($lib in @('Xuji.Core','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3')){
  $name="$lib.dll"
  Copy-Item -LiteralPath (Verified $name) -Destination $refs
  $xml+='<Reference Include="'+$lib+'"><HintPath>release/'+$name+'</HintPath></Reference>'
 }
 if($SeasonDesk -and [version]$Version -ge [version]'0.40.0'){
    ./scripts/verify-week-evidence.ps1 -Version $Version
    Copy-Item -LiteralPath 'tests/Xuji.Tests/WeekSandbox.cs','scripts/WeekRestore40.cs','scripts/WeekDelivery40.cs' -Destination $folder
    $flags='WEEK40'
    if([version]$Version -ge [version]'0.40.1'){$flags+=';LAYOUT401'}
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);'+$flags+'</DefineConstants></PropertyGroup>')
 }
 ($xml+'</ItemGroup></Project>')|Set-Content -LiteralPath (Join-Path $folder 'Proof.csproj')
 if($SeasonDesk){
    if([version]$Version -lt [version]'0.39.0'){throw 'Requires season desk build'}
    ./scripts/verify-sweep-evidence.ps1 -Version $Version
    Copy-Item -LiteralPath 'tests/Xuji.Tests/SweepMediaTests.cs','scripts/DeskLoop39.cs','scripts/DeskReceipt39.cs','scripts/DeskRestore39.cs','scripts/DeskDamage39.cs' -Destination $folder
    dotnet run --project $folder -c Release -- $Version $worker $Ffmpeg
    if($LASTEXITCODE){throw 'Season desk chain failed'}
    return
 }
 Copy-Item -LiteralPath 'tests/Xuji.Tests/LargeTransfer.cs' -Destination $folder
 Copy-Item -LiteralPath 'scripts/ChainProof38.cs' -Destination $folder
 foreach($unit in @('ChunkRecycle','Intake','MediaFallback','MigrationSemantics','StopBoundary')){
    Copy-Item -LiteralPath "tests/Xuji.Tests/$($unit)Tests.cs" -Destination $folder
 }
 dotnet run --project $folder -c Release -- $Version $worker $Ffmpeg
 if($LASTEXITCODE){throw 'Offline chain failed'}
}finally{Pop-Location}