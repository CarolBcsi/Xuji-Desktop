#requires -Version 7.2
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $release="artifacts/setup-$Version"
 $imageLog=Get-Content -LiteralPath "evidence/install-verify-$Version.txt"
 $line=@($imageLog|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'})
 if($line.Length -ne 1 -or $imageLog -notcontains 'PASS Extracted Worker isolated process'){throw 'Verify MSI first'}
 $folder=$line[0].Substring('PASS Administrative extraction exit 0 in '.Length)
 $image=(Get-Item -LiteralPath $folder)
 if($image.Parent.FullName -ne (Resolve-Path artifacts).Path -or $image.Name -notmatch '^msi-audit-[0-9a-f]{32}$' -or $image.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Expected isolated image'}
 $payload=(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 $manifest=Import-Csv "$release/payload.csv"
 if((Get-FileHash "$release/Xuji-Offline-$Version-x64.msi").Hash -ne (Get-Content "$release/SHA256.txt" -First 1)){throw 'MSI pin mismatch'}
 $job=Join-Path $PWD.Path ('artifacts/six-msi-'+[Guid]::NewGuid().ToString('N'))
 [void][IO.Directory]::CreateDirectory($job)
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>'
 foreach($lib in 'Xuji.Core','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3'){
    $name="$lib.dll"
    Copy-Item -LiteralPath (Join-Path $payload $name) -Destination $job
    if(($manifest|Where-Object Path -eq $name).SHA256 -ne (Get-FileHash -LiteralPath "$job/$name").Hash){throw "Hash mismatch: $lib"}
    $xml+='<Reference Include="'+$lib+'"><HintPath>'+$name+'</HintPath></Reference>'
 }
 ($xml+'</ItemGroup></Project>')|Set-Content "$job/Six.csproj" -Encoding utf8
 '<configuration><packageSources><clear/></packageSources></configuration>' | Set-Content "$job/NuGet.Config"
 Copy-Item -LiteralPath scripts/SweepPackage.cs -Destination $job
 # Stage only the known synthetic fixtures; never present the development tree to the application's file picker.
 $dir=[IO.Directory]::CreateTempSubdirectory('xuji-six-guide-').FullName
 $orig=Get-Item -LiteralPath 'docs/六源联搜'
 $copy=Get-Item -LiteralPath "$release/六源联搜"
 foreach($base in $orig,$copy){
    if($base.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture link'}
 }
 $entries=Get-ChildItem -LiteralPath $orig.FullName -File
 if($entries.Count -ne 15){throw 'Expected 15 fixture files'}
 foreach($fixture in $entries){
    $f=Get-Item -LiteralPath (Join-Path $copy.FullName $fixture.Name)
    if(($fixture.Attributes -bor $f.Attributes) -band [IO.FileAttributes]::ReparsePoint){throw 'Linked fixture'}
    Copy-Item -LiteralPath $f.FullName -Destination $dir
    if((Get-FileHash $fixture.FullName).Hash -ne (Get-FileHash (Join-Path $dir $fixture.Name)).Hash){throw 'Fixture mismatch'}
 }
 dotnet run --project $job -c Release -- $Version $dir
 if($LASTEXITCODE){throw 'Six-source offline rehearsal failed'}
}finally{Pop-Location}