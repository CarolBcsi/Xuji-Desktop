param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,[Parameter(Mandatory)][ValidatePattern('^migration-[a-f0-9]{32}$')][string]$Snapshot)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $store=Join-Path $PWD.Path "private-backup/$Snapshot"
 $inputDir=Join-Path $store 'input'
 foreach($dir in @((Split-Path $store),$store,$inputDir)){
  if((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'linked sandbox'}
 }
 $manifest=Import-Csv -LiteralPath (Join-Path $store 'sha256.csv')
 function CheckSnapshot {
  foreach($item in $manifest){
   $name=[IO.Path]::GetFullPath((Join-Path $inputDir $item.File))
   if(!$name.StartsWith($inputDir+'\') -or (Get-FileHash -LiteralPath $name).Hash -ne $item.SHA256){throw 'changed input'}
  }
 }
 CheckSnapshot
 $job=Join-Path $PWD.Path ('artifacts/migration-crash-'+[guid]::NewGuid().ToString('N'))
 $refs=Join-Path $job 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $files=Import-Csv -LiteralPath "artifacts/setup-$Version/payload.csv"
 $line=Get-Content "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'}
 $dir=$line.Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>'
 foreach($lib in @('Xuji.Core','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3')){
  $name="$lib.dll"
  $path=Join-Path $payload $name
  if((Get-FileHash -LiteralPath $path).Hash -ne ($files|Where-Object Path -eq $name).SHA256){throw 'unexpected binary'}
  Copy-Item -LiteralPath $path -Destination $refs
  $xml+='<Reference Include="'+$lib+'"><HintPath>release/'+$name+'</HintPath></Reference>'
 }
 ($xml+'</ItemGroup></Project>')|Set-Content -LiteralPath (Join-Path $job 'Proof.csproj')
 Copy-Item -LiteralPath 'scripts/MigrationCrash.cs' -Destination $job
 $scratch=Join-Path $store ('interrupt-'+[guid]::NewGuid().ToString('N'))
 [void][IO.Directory]::CreateDirectory($scratch)
 dotnet run --project $job -c Release -- $inputDir $scratch $Version
 if($LASTEXITCODE){throw 'migration interruption proof failed'}
 CheckSnapshot
 $exports=@(Get-ChildItem -LiteralPath (Join-Path $scratch 'redacted') -Filter 'migration-audit-*.json' -File)
 if($exports.Count -ne 1){throw 'Expected one redacted migration summary'}
 $audit=Get-Content -LiteralPath $exports[0].FullName -Raw|ConvertFrom-Json
 if($audit.Format -ne 'Xuji.MigrationAudit.1' -or $audit.Files -ne $manifest.Count -or $audit.MissingFiles -ne 0 -or
    $audit.Conflicts -ne 0 -or $audit.NotImported -ne 0 -or $audit.TargetOnly -ne 0 -or $audit.ReviewBlocked -or
    $audit.ReviewInvalid -ne 0 -or $audit.ReviewPending -ne 179 -or $audit.PendingHistory -ne 175){throw 'Unexpected migration differences'}
 $baseline=@(Import-Csv -LiteralPath 'docs/第36轮迁移对数.csv')
 if($baseline.Count -ne 31 -or $audit.Ledgers.Count -ne 31){throw 'Expected 31 ledger groups'}
 $summary=foreach($row in $baseline){
    $entries=@($audit.Ledgers|Where-Object Kind -eq $row.类别)
    if($entries.Count -ne 1){throw 'Unmatched ledger category'}
    $a=$entries[0]
    if($a.Coverage -notin '已覆盖','明确空账' -or $a.Source -ne [int]$row.副本 -or $a.Matched -ne [int]$row.隔离库 -or
       $a.Orphans -ne [int]$row.孤儿 -or $a.Conflicts -ne 0 -or $a.SourceOnly -ne 0 -or $a.TargetOnly -ne 0){throw "Ledger mismatch: $($row.类别)"}
    [pscustomobject]@{类别=$row.类别;覆盖=$a.Coverage;基线=[int]$row.副本;副本=$a.Source;隔离库=$a.Target;逐项匹配=$a.Matched;冲突=$a.Conflicts;孤儿=$a.Orphans}
 }
 if(($audit.Links|Measure-Object Matched -Sum).Sum -ne 752 -or ($summary|Measure-Object 逐项匹配 -Sum).Sum -ne 2957){throw 'Unexpected audit totals'}
 $summary|Export-Csv -LiteralPath "evidence/migration-totals-$Version.csv" -Encoding utf8BOM
 "PASS 08-47.02 all 31 categories match baseline including explicit empty ledgers and per-category orphan counts"
 "PASS 08-47.02 no missing files, conflicts, omissions or target-only entries; 2957 primary and 752 companion entries"
 "PASS verified all $($manifest.Count) input hashes after interruption, retry and both restores"
}finally{Pop-Location}