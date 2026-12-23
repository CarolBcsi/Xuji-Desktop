param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,[Parameter(Mandatory)][string]$Ffmpeg,[switch]$ReviewOnly,[ValidatePattern('^\d+\.\d+\.\d+$')][string]$PreviousVersion,[switch]$SetupOnly)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $release="artifacts/setup-$Version"
 $line=Get-Content "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'}
 if(!$line){throw 'Verify the MSI before this test'}
 $folder=$line.Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 if(!$payload){throw 'Missing extracted desktop'}
 $job=Join-Path $PWD.Path ('artifacts/gui-audit-'+[Guid]::NewGuid().ToString('N'))
 $refs=Join-Path $job 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $manifest=Import-Csv -LiteralPath "$release/payload.csv"
 $files=@('Xuji.Core.dll','Xuji.Desktop.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','Microsoft.Web.WebView2.WinForms.dll','Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.winsqlite3.dll')
 foreach($name in $files){
    $hash=($manifest|Where-Object Path -eq $name).SHA256
    if(!$hash -or $hash -ne (Get-FileHash -LiteralPath (Join-Path $payload $name)).Hash){throw "Payload hash mismatch: $name"}
    Copy-Item -LiteralPath (Join-Path $payload $name) -Destination $refs
 }
 $proj=Join-Path $job 'Xuji.UiTests.csproj'
 $meta=Get-Content -LiteralPath tests/Xuji.UiTests/Xuji.UiTests.csproj -Raw
 if([version]$Version -lt [version]'0.32.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>PRE_BRIDGE</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.33.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_SOURCES</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.47.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_EDITION47</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/EditionUi.cs','tests/Xuji.UiTests/EditionEntryUi.cs','tests/Xuji.Tests/EditionSandbox.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.46.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_PROOF46</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/ProofReviewUi.cs','tests/Xuji.UiTests/ProofEntryUi.cs','tests/Xuji.Tests/ProofSandbox.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.45.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_SUB45</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/SubEditorUi.cs','tests/Xuji.UiTests/SubEntryUi.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.44.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_ROUTE44</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/RouteReviewUi.cs','tests/Xuji.UiTests/RouteOrderUi.cs','tests/Xuji.Tests/RouteSandbox.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.43.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_LAB43</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/WeekLabUi.cs','tests/Xuji.UiTests/WeekLabRunUi.cs','tests/Xuji.UiTests/WeekLabCancelUi.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.42.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_RECEIVE42</DefineConstants></PropertyGroup></Project>')
 }else{
    Copy-Item -LiteralPath 'tests/Xuji.UiTests/ReceiveUi.cs','tests/Xuji.UiTests/EnrollUi.cs','tests/Xuji.UiTests/ReceiveHistoryUi.cs','tests/Xuji.Tests/WeekSandbox.cs','tests/Xuji.Tests/ReceiveSandbox.cs' -Destination $job
 }
 if([version]$Version -lt [version]'0.41.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_HEALTH41</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.40.1'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_LAYOUT401</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.40.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_WEEK40</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.39.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_DESK39</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.38.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_SWEEP38</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.37.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_DRILL37</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.36.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_BATCH36</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.35.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_MIRROR</DefineConstants></PropertyGroup></Project>')}
 if([version]$Version -lt [version]'0.34.0'){$meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);PRE_WATCH</DefineConstants></PropertyGroup></Project>')}
 $references=($files|ForEach-Object{'<Reference Include="'+[IO.Path]::GetFileNameWithoutExtension($_)+'"><HintPath>release/'+$_+'</HintPath></Reference>'}) -join ''
 $meta.Replace('<ProjectReference Include="../../src/Xuji.Desktop/Xuji.Desktop.csproj"/>',$references) |Set-Content -LiteralPath $proj -Encoding utf8
 Copy-Item -LiteralPath 'tests/Xuji.UiTests/Program.cs','tests/Xuji.UiTests/ShelfUi.cs','tests/Xuji.UiTests/WatchUi.cs','tests/Xuji.UiTests/MirrorUi.cs','tests/Xuji.UiTests/ShelfHealthUi.cs','tests/Xuji.UiTests/RepairHealthUi.cs','tests/Xuji.UiTests/WeekUi.cs','tests/Xuji.UiTests/WeekSweepUi.cs','tests/Xuji.UiTests/DeskUi.cs','tests/Xuji.UiTests/DeskPlay.cs','tests/Xuji.UiTests/SweepUi.cs','tests/Xuji.UiTests/SweepEditorUi.cs','tests/Xuji.UiTests/DrillUi.cs','tests/Xuji.UiTests/BatchUi.cs','tests/Xuji.UiTests/AuthorUi.cs','tests/Xuji.UiTests/RejoinTest.cs','tests/Xuji.UiTests/ReviewSmoke.cs','tests/Xuji.UiTests/InstallSmoke.cs' -Destination $job
 dotnet build $proj -c Release -p:NuGetAudit=false
 if($LASTEXITCODE){throw 'Isolated UI harness build failed'}
 $bin=Join-Path $job 'bin/Release/net10.0-windows'
 $loader='WebView2Loader.dll'
 if(($manifest|Where-Object Path -eq $loader).SHA256 -ne (Get-FileHash (Join-Path $payload $loader)).Hash){throw 'WebView2 loader mismatch'}
 Copy-Item -LiteralPath (Join-Path $payload $loader) -Destination $bin
 foreach($name in $files){if((Get-FileHash (Join-Path $bin $name)).Hash -ne (Get-FileHash (Join-Path $refs $name)).Hash){throw 'Test binaries must match package'}}
 if([version]$Version -ge [version]'0.47.0'){
    foreach($mode in 'ui','entry'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--edition47-$mode" "$release/整周演练" $Ffmpeg *> "evidence/packaged-edition-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged edition $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.46.0'){
    foreach($mode in 'ui','entry'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--proof46-$mode" "$release/整周演练" (Join-Path $payload 'worker/Xuji.Worker.exe') $Ffmpeg *> "evidence/packaged-proof-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged proof $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.45.0'){
    foreach($mode in 'ui','entry'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--sub45-$mode" "$release/整周演练" $Ffmpeg *> "evidence/packaged-sub-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged sub $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.44.0'){
    foreach($mode in 'ui','order'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--route44-$mode" "$release/整周演练" $Ffmpeg *> "evidence/packaged-route-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged route $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.43.0'){
    foreach($mode in 'ui','ui-run','ui-cancel'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--lab43-$mode" (Join-Path $payload 'worker/Xuji.Worker.exe') $Ffmpeg *> "evidence/packaged-lab-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged lab $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.42.0'){
    foreach($mode in 'ui','enroll','history'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--receive42-$mode" "$release/整周演练" $Ffmpeg *> "evidence/packaged-receive-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged receive $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.41.0'){
    foreach($mode in 'ui','repair'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--health41-$mode" "$release/整周演练" *> "evidence/packaged-health-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged health $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.40.0'){
    foreach($mode in 'ui','sweep'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--week40-$mode" "$release/整周演练" *> "evidence/packaged-week-$mode-$Version.txt"
        if($LASTEXITCODE){throw "Packaged week $mode failed"}
    }
 }
 if([version]$Version -ge [version]'0.39.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') "--desk39-ui" "$release/联搜演练" *> "evidence/packaged-desk-ui-$Version.txt"
    if($LASTEXITCODE){throw "Packaged season desk failed"}
    & (Join-Path $bin 'Xuji.UiTests.exe') "--desk39-play" $Ffmpeg *> "evidence/packaged-desk-play-$Version.txt"
    if($LASTEXITCODE){throw "Packaged season preview failed"}
 }
 if([version]$Version -ge [version]'0.38.0'){
    foreach($n in 'ui','author'){
        & (Join-Path $bin 'Xuji.UiTests.exe') "--sweep38-$n" "$release/联搜演练" *> "evidence/packaged-sweep-$n-$Version.txt"
        if($LASTEXITCODE){throw "Packaged sweep $n failed"}
    }
 }
 if([version]$Version -ge [version]'0.37.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --drill37-ui *> "evidence/packaged-drill-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged restore drill failed'}
 }
 if([version]$Version -ge [version]'0.36.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --batch36-author *> "evidence/packaged-author-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged manifest author UI failed'}
    & (Join-Path $bin 'Xuji.UiTests.exe') --batch36-ui $Ffmpeg *> "evidence/packaged-batch-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged batch mirror UI failed'}
 }
 if([version]$Version -ge [version]'0.35.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --mirror-ui $Ffmpeg *> "evidence/packaged-mirror-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged mirror UI test failed'}
 }
 if([version]$Version -ge [version]'0.34.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --watch-ui *> "evidence/packaged-watch-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged schedule UI test failed'}
 }
 if([version]$Version -ge [version]'0.33.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --shelf-play $Ffmpeg *> "evidence/packaged-shelf-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged source shelf test failed'}
 }
 if([version]$Version -ge [version]'0.32.0'){
    & (Join-Path $bin 'Xuji.UiTests.exe') --resolve-consent $Ffmpeg *> "evidence/packaged-consent-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged consent test failed'}
 }
 if($PreviousVersion){
    & (Join-Path $bin 'Xuji.UiTests.exe') --setup-window $payload (Resolve-Path "$release/Xuji-Offline-$Version-x64.msi").Path (Resolve-Path "artifacts/setup-$PreviousVersion/Xuji-Offline-$PreviousVersion-x64.msi").Path $Ffmpeg *> "evidence/packaged-setup-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged setup test failed'}
    if($SetupOnly){return}
 }
 if($ReviewOnly){
    & (Join-Path $bin 'Xuji.UiTests.exe') --review-window *> "evidence/packaged-review-$Version.txt"
    if($LASTEXITCODE){throw 'Packaged review failed'}
    return
 }
 & (Join-Path $bin 'Xuji.UiTests.exe') (Join-Path $payload 'worker/Xuji.Worker.exe') --capture --package-test $Version $Ffmpeg
 if($LASTEXITCODE){throw 'Packaged UI test failed'}
 foreach($name in 'worker\Xuji.Worker.exe','worker\Xuji.Worker.dll','worker\Xuji.Core.dll'){
    if((Get-FileHash (Join-Path $payload $name)).Hash -ne ($manifest|Where-Object Path -eq $name).SHA256){throw "Unexpected Worker: $name"}
 }
 & (Join-Path $bin 'Xuji.UiTests.exe') --rejoin (Join-Path $payload 'worker/Xuji.Worker.exe') $Ffmpeg *> "evidence/packaged-rejoin-$Version.txt"
 if($LASTEXITCODE){throw 'Packaged rejoin failed'}
 & (Join-Path $bin 'Xuji.UiTests.exe') --review-window *> "evidence/packaged-review-$Version.txt"
 if($LASTEXITCODE){throw 'Packaged review failed'}
}finally{Pop-Location}
