#requires -Version 7.2
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,[Parameter(Mandatory)][string]$Ffmpeg,[ValidatePattern('^\d+\.\d+\.\d+$')][string]$PreviousVersion,[switch]$HealthUpgrade,[switch]$ReceiveUpgrade,[switch]$ReceiveGuide)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 if([version]$Version -lt [version]'0.34.0'){throw 'Requires the schedule release'}
 if($ReceiveGuide -and ($PreviousVersion -or $HealthUpgrade -or $ReceiveUpgrade -or [version]$Version -lt [version]'0.42.0')){
    throw 'Expected a single receiving-capable MSI'
 }
 if($ReceiveUpgrade){
    if($HealthUpgrade -or $PreviousVersion -ne '0.41.0' -or [version]$Version -lt [version]'0.42.0'){throw 'Expected 0.41.0 and a receiving-capable MSI'}
    ./scripts/verify-week-evidence.ps1 -Version $PreviousVersion
 }
 if($HealthUpgrade){
    if($PreviousVersion -ne '0.40.1' -or [version]$Version -lt [version]'0.41.0'){throw 'Expected pre-health 0.40.1 and a health-capable MSI'}
    ./scripts/verify-week-evidence.ps1 -Version $PreviousVersion
 }
 function BuildWatch([string]$Version,[bool]$upgrade){
 $release="artifacts/setup-$Version"
 $log=Get-Content "evidence/install-verify-$Version.txt"
 $line=@($log|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'})
 if($line.Count -ne 1 -or $log -notcontains 'PASS Extracted Worker isolated process'){throw 'Verify MSI first'}
 $folder=$line[0].Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 if(!$payload -or !$payload.StartsWith((Resolve-Path artifacts).Path+'\msi-audit-')){throw 'Expected isolated image'}
 $manifest=Import-Csv "$release/payload.csv"
 if((Get-FileHash "$release/Xuji-Offline-$Version-x64.msi").Hash -ne (Get-Content "$release/SHA256.txt" -First 1)){throw 'MSI pin mismatch'}
 foreach($entry in $manifest){
   if((Get-FileHash -LiteralPath (Join-Path $payload $entry.Path)).Hash -ne $entry.SHA256){throw "File changed: $($entry.Path)"}
 }
 $job=Join-Path $PWD.Path ('artifacts/watch-msi-'+[Guid]::NewGuid().ToString('N'))
 $refs=Join-Path $job 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $xml='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable><OutputType>Exe</OutputType></PropertyGroup><ItemGroup>'
 $names='Xuji.Core','Microsoft.Data.Sqlite','SQLitePCLRaw.core','SQLitePCLRaw.provider.winsqlite3'
 foreach($lib in $names){
   Copy-Item -LiteralPath (Join-Path $payload "$lib.dll") -Destination $refs
   $xml+='<Reference Include="'+$lib+'"><HintPath>release/'+$lib+'.dll</HintPath></Reference>'
 }
 if([version]$Version -ge [version]'0.35.0'){$xml=$xml.Replace('</PropertyGroup>','<DefineConstants>MIRROR</DefineConstants></PropertyGroup>')}
 if([version]$Version -lt [version]'0.36.0'){$xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);PRE_BATCH36</DefineConstants></PropertyGroup>')}
 if([version]$Version -ge [version]'0.37.0'){
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);DRILL37</DefineConstants></PropertyGroup>')
    if(!$upgrade){
        foreach($name in 'RestoreReceiptsTests','RestoreInventoryTests','DrillTests','DrillDamageTests','DrillExportTests','DrillUpgradeTests','DrillMirrorTests','WorkerFaultTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
        }
    }
 }
 if([version]$Version -ge [version]'0.38.0' -and !$upgrade){
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);SWEEP38</DefineConstants></PropertyGroup>')
    foreach($name in 'SweepManifestTests','SweepRouteTests','SweepGuardTests','SweepIdentityTests','SweepWorkerTests','SweepMediaTests'){
        Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
    }
 }
 if([version]$Version -ge [version]'0.39.0' -and !$upgrade){
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);DESK39</DefineConstants></PropertyGroup>')
    foreach($name in 'DeskMediaWorkflow','DeskGuardsTests','DeskMediaTests','DeskJournalTests','DeskExportTests','DeskArchiveTests','DeskWaitTests'){
        Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
    }
 }
 if([version]$Version -ge [version]'0.40.0' -and !$upgrade){
    $flags='WEEK40'
    if([version]$Version -ge [version]'0.47.0'){
        $flags+=';EDITION47'
        foreach($unit in 'EditionSandbox','EditionTagTests','EditionFlowTests','EditionGuardTests','EditionFaultTests','EditionRestoreTests','EditionSweepTests','EditionMirrorTests','EditionWeekTests','EditionWorkerTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$unit.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.46.0'){
        $flags+=';PROOF46'
        foreach($unit in 'ProofSandbox','ProofFlowTests','ProofGuardTests','ProofExportTests','ProofPlatformTests','ProofPathTests','ProofBlockTests','ProofReceiptTests','ProofMediaTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$unit.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.45.0'){
        $flags+=';SUB45'
        foreach($unit in 'SubParseTests','SubGuardTests','SubFaultTests','SubFlowTests','SubFullTests','SubMirrorTests','SubRestoreTests','SubSweepTests','SubWorkerTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$unit.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.44.0'){
        $flags+=';ROUTE44'
        foreach($unit in 'RouteSandbox','RouteExportTests','RouteOrderGuardTests','RouteFaultTests','RouteSweepTests','RouteRestoreTests','RouteMirrorTests','RouteHealthTests','RouteWorkerTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$unit.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.43.0'){
        $flags+=';LAB43'
        foreach($unit in 'Assets','Report','Exit','Cancel','Guard','Flow','Restore'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/WeekLab${unit}Tests.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.42.0'){
        $flags+=';RECEIVE42'
        foreach($unit in 'ReceiveSandbox','ReceiveFlowTests','ReceiveGuardTests','ReceiveFaultTests','ReceiveExportTests','ReceiveRestoreTests','ReceiveHandoffTests','ReceiveDuplicateTests','ReceiveWorkerTests'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/$unit.cs" -Destination $job
        }
    }
    if([version]$Version -ge [version]'0.41.0'){
        $flags+=';HEALTH41'
        foreach($unit in 'Flow','Guard','Export','Restore','Legacy','Worker'){
            Copy-Item -LiteralPath "tests/Xuji.Tests/Health${unit}Tests.cs" -Destination $job
        }
    }
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);'+$flags+'</DefineConstants></PropertyGroup>')
    foreach($name in 'WeekSandbox','WeekMatchesTests','WeekBoardTests','WeekRouteTests','WeekFaultTests','WeekGuardTests','WeekCalendarTests','WeekWorkerTests'){
        Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
    }
 }
 if($HealthUpgrade -and [version]$Version -ge [version]'0.41.0'){
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);HEALTH41</DefineConstants></PropertyGroup>')
 }
 if($ReceiveUpgrade -and [version]$Version -ge [version]'0.42.0'){
    $xml=$xml.Replace('</PropertyGroup>','<DefineConstants>$(DefineConstants);RECEIVE42</DefineConstants></PropertyGroup>')
 }
 # 0.46+ runs the same non-pooled Store tests as the development test assembly.
 $runnerName='WatchPackage'
 if($xml.Contains(';PROOF46')){
    $runnerName='Xuji.Tests'
    $xml=$xml.Replace('</PropertyGroup>','<AssemblyName>Xuji.Tests</AssemblyName></PropertyGroup>')
 }
 $proj=Join-Path $job 'WatchPackage.csproj'
 ($xml+'</ItemGroup></Project>')|Set-Content -LiteralPath $proj -Encoding utf8
 if($ReceiveGuide){
    Copy-Item -LiteralPath scripts/ReceiveGuide42.cs,tests/Xuji.Tests/WeekSandbox.cs -Destination $job
 }elseif($ReceiveUpgrade){
    Copy-Item -LiteralPath scripts/ReceiveUpgrade42.cs,tests/Xuji.Tests/WeekSandbox.cs -Destination $job
 }elseif($HealthUpgrade){
    Copy-Item -LiteralPath scripts/HealthUpgrade41.cs,tests/Xuji.Tests/WeekSandbox.cs -Destination $job
 }elseif($upgrade){Copy-Item -LiteralPath scripts/WatchUpgrade.cs -Destination $job}else{
 Copy-Item -LiteralPath scripts/WatchPackage.cs -Destination $job
 if([version]$Version -ge [version]'0.36.0'){
    foreach($name in 'BatchManifestTests','BatchAuthorTests','BatchAuditTests','BatchWorkerTests','BatchGuardTests','FullBatchTests'){
        Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
    }
 }
 if([version]$Version -ge [version]'0.35.0'){
    foreach($name in 'MirrorWorkerTests','MirrorCrashTests','MirrorQueueTests','NativeShelfTests'){
        Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
    }
 }
 foreach($name in 'ShelfScheduleTests','ShelfPauseTests','RouteGuardTests','WatchWorkerTests'){
   Copy-Item -LiteralPath "tests/Xuji.Tests/$name.cs" -Destination $job
 }
 }
 dotnet build $proj -c Release -p:NuGetAudit=false |Out-Host
 if($LASTEXITCODE){throw 'MSI harness build failed'}
 $bin=Join-Path $job 'bin/Release/net10.0'
 foreach($lib in $names){
   if((Get-FileHash -LiteralPath "$bin/$lib.dll").Hash -ne ($manifest|Where-Object Path -eq "$lib.dll").SHA256){throw "Runtime library mismatch: $lib"}
 }
 return [pscustomobject]@{Runner="$bin/$runnerName.exe";Worker=(Join-Path $payload 'worker\Xuji.Worker.exe');Release=$Version}
 }
 if($PreviousVersion){
   if([version]$PreviousVersion -lt [version]'0.33.0' -or [version]$PreviousVersion -ge [version]$Version){throw 'Invalid previous version'}
   $old=BuildWatch $PreviousVersion $true
   $current=BuildWatch $Version $true
   $key=[Guid]::NewGuid().ToString('N')
   foreach($action in 'prepare','upgrade','restore'){
      $tool=if($action -eq 'upgrade'){$current}else{$old}
      if($ReceiveUpgrade){& $tool.Runner $tool.Release $tool.Worker $key $action $Ffmpeg}
      else{& $tool.Runner $tool.Release $tool.Worker $key $action}
      if($LASTEXITCODE){throw "Version rehearsal failed: $action"}
   }
   'NOT RUN: Windows registration, rollback of an installation or old versions on an upgraded database.'
 }
 if($HealthUpgrade -or $ReceiveUpgrade){return}
 $payloadTest=BuildWatch $Version $ReceiveGuide.IsPresent
 & $payloadTest.Runner $Version $payloadTest.Worker $Ffmpeg
 if($LASTEXITCODE){throw 'MSI watch verification failed'}
}finally{Pop-Location}
