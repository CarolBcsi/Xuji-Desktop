#requires -Version 7.2
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $job=Join-Path $PWD.Path ('artifacts/submit41/'+[Guid]::NewGuid().ToString('N'))
 $out=Join-Path $job 'out'
 $refs=Join-Path $job 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><EnableDefaultCompileItems>false</EnableDefaultCompileItems><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup><Compile Include="SubmissionCrash41.cs"/>'
 $files=@{}
 $marker=$Version
 if($Version){
   $release="artifacts/setup-$Version"
   $manifest=Import-Csv -LiteralPath "$release/payload.csv"
   $line=Get-Content "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'}
   $dir=$line.Substring('PASS Administrative extraction exit 0 in '.Length)
   $payload=(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
   foreach($lib in 'Xuji.Core','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3'){
     $name="$lib.dll"
     $path=Join-Path $payload $name
     $files[$name]=($manifest|Where-Object Path -eq $name).SHA256
     if((Get-FileHash -LiteralPath $path).Hash -ne $files[$name]){throw 'unexpected binary'}
     Copy-Item -LiteralPath $path -Destination $refs
     $xml+='<Reference Include="'+$lib+'"><HintPath>release/'+$name+'</HintPath></Reference>'
   }
 }else{
   $marker='source'
   $xml+='<ProjectReference Include="../../../src/Xuji.Core/Xuji.Core.csproj"/>'
 }
 $proj=Join-Path $job 'Submit41.csproj'
 ($xml+'</ItemGroup></Project>')|Set-Content -LiteralPath $proj -Encoding utf8
 Copy-Item -LiteralPath 'scripts/SubmissionCrash41.cs' -Destination $job
 dotnet build $proj -c Release -p:NuGetAudit=false "-p:ArtifactsPath=$out"
 if($LASTEXITCODE){throw 'submission interrupted proof build failed'}
 $bin=Join-Path $out 'bin/Submit41/release'
 foreach($item in $files.GetEnumerator()){
   if((Get-FileHash -LiteralPath (Join-Path $bin $item.Key)).Hash -ne $item.Value){throw 'runtime library mismatch'}
 }
 & (Join-Path $bin 'Submit41.exe') $marker
 if($LASTEXITCODE){throw 'submission interrupted proof failed'}
}finally{Pop-Location}

