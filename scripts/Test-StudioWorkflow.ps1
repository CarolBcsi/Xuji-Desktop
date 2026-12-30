#requires -Version 7.3
# All inputs are fixed below. No live account arguments, user media, model
# loading, hardware stress mode or desktop lifecycle commands are forwarded.
[CmdletBinding()]
param(
    [ValidateSet('Daily','Pipeline','Extended','Layout','All')][string]$Suite='Daily',
    [string[]]$Only,
    [switch]$List
)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
$pipeline=@(
    'ShellPerformanceCheck'
    'TrackedEpisodeProgressCheck'
    'LiveEpisodeCheck'
    'WatchLibraryUiCheck'
    'WatchLibraryUiCheck --navigation'
    'WatchLibraryUiCheck --shell'
    'CreatorNetworkCheck --layout'
    'CreatorNetworkCheck --member-edges'
    'CreatorNetworkCheck --media-members'
    'CreatorNetworkCheck --workflow-start'
    'CreatorNetworkCheck --queue-pages'
    'CreatorNetworkCheck --queue-recheck'
    'CreatorNetworkCheck --ranking-read'
    'CreatorNetworkCheck --submission-deferral'
    'CreatorNetworkCheck --transfer-review'
    'CreatorNetworkCheck --parallel-preparation'
    'CreatorNetworkCheck --mcp-operations'
    'CreatorNetworkCheck --upload-priority-mcp'
    'CreatorNamesCheck'
    'SeasonTrialReceiptCheck'
    'NativeUnsubmittedRecoveryCheck'
    'NativeContinuousArchiveCheck'
    'NativeRepairPlanCheck'
    'CreatorPrefetchCheck'
    'ExistingOrderCheck --part-outlines'
    'CreatorNetworkCheck --queue-grouping'
    'CreatorNetworkCheck --interrupted-flow'
    'CreatorNetworkCheck --series-split-ui'
    'CreatorNetworkCheck --navigation'
    'CreatorNetworkCheck --membership-audit'
    'WatchGapOrderCheck'
    'WatchDownloadOrderCheck'
    'QueueAcceptanceCheck'
    'NativeLibraryQueueCheck --duplicate-output-check'
    'WatchCatalogRecoveryCheck'
    'WatchSourceMcpCheck'
    'CreatorReadRecoveryCheck'
    'WatchNetworkCheck'
    'ProgrammeCaptionCheck'
    'PlaybackCaptionUiCheck'
    'ShellPerformanceCheck --progress'
    'ShellPerformanceCheck --receipts'
    'CreatorNetworkCheck --retention-failure'
    'CreatorNetworkCheck --edit-receipts'
    'NativeMembershipWorkCheck'
    'NativeLinkedMemberCheck'
    'ShellPerformanceCheck --cover-profile'
    'NativePartUploadCheck --progress-only'
)
$extended=@(
    'ProgrammeAdCheck --rules-only'
    'ApprovedPartCacheCheck'
    'AutoQueueResetCheck'
    'ChineseTranslationCheck'
    'LocalEpisodeIndexCheck'
    'MediaDurationCheck'
    'RepairPlanUiCheck'
    'ReviewCacheCheck'
    'StorageSummaryCheck'
    'StoreReadIndexCheck'
    'TrackingCleanupCheck'
    'QualityCacheCheck'
    'LockedOpenCheck'
    'NativeEditPartsCheck'
    'NativeMembershipAuditCheck'
    'NativePartRetryCheck'
    'NativeSubjectCheck'
    'NativeTrafficEditCheck'
    'NativeUploadQuotaCheck'
    'PreuploadGateCheck'
    'PublicMemberInspectionCheck'
    'SeasonRebuildCheck'
    'EpisodeDurationCheck'
    'WebPlotTranslationCheck'
    'Xuji.MosaicCheck --gpu-policy-check'
    'AniChManualUiCheck'
    'AnimekoCatalogCheck'
    'AnimekoCatalogCheck --rotation'
    'AnimekoPeerCheck'
    'MikanCatalogCheck'
    'AnimekoSelectorsCheck'
    'XfdmCatalogCheck'
    'AniChPolicyCheck'
    'FsdmPolicyCheck'
    'Flow558ApiCheck'
    'FlowPauseCheck'
    'FlowXPathCheck'
    'PlaybackPolicyCheck --manual'
    'PlaybackInspectionUiCheck'
    'PlaybackLineUiCheck'
    'CreatorTransportCheck'
    'LegacyReceiptCheck'
    'JapanSeasonCheck'
    'JapanSeasonCheck --regression'
    'MissingSeasonCheck'
    'SeasonDescriptionCheck'
    'NativeOwnedCheck'
    'NativeRevisionEditorCheck'
    'SeasonFlowCheck'
    'DesktopLifecycleCheck --stop-only'
    'JapanSeasonUiCheck'
    'ManualSeasonCheck'
    'CreatorProcessingCheck'
)
$layout=@(
    'WorkspaceLayoutCheck'
    'WorkspaceLayoutCheck --maintenance'
    'MediaLayoutCheck'
    'CreatorLayoutCheck'
    'CreatorLayoutCheck --queue'
    'CreatorLayoutCheck --dialogs'
)
$daily=@(
    'CreatorNetworkCheck --ranking-read'
    'ShellPerformanceCheck'
    'WatchGapOrderCheck'
    'CreatorNetworkCheck --transfer-review'
    'CreatorNetworkCheck --queue-grouping'
    'CreatorNetworkCheck --member-edges'
    'QueueAcceptanceCheck'
    'NativeMembershipWorkCheck'
    'NativePartUploadCheck --progress-only'
    'Xuji.MosaicCheck --gpu-policy-check'
)
$cases=switch($Suite){
    'Daily'    {$daily}
    'Pipeline' {$pipeline}
    'Extended' {$extended}
    'Layout'   {$layout}
    'All'      {$pipeline;$extended;$layout}
}
if($Only){
    $names=@($cases|ForEach-Object {($_ -split ' ')[0]})
    foreach($choice in $Only){
        if($choice -cnotin $names){throw "Test '$choice' is not in suite $Suite."}
    }
    $cases=@($cases|Where-Object {($_ -split ' ')[0] -cin $Only})
}
if($List){$cases;return}
if(!$IsWindows){throw 'The Studio checks require Windows.'}

$repo=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$top=Get-Item -LiteralPath $repo
if($top.PSDrive.Name -ne 'E' -or $top.LinkType){throw 'Use an ordinary E: checkout for these isolated tests.'}
function New-CheckDirectory([IO.DirectoryInfo]$Parent,[string]$Leaf){
    $folder=[IO.Directory]::CreateDirectory((Join-Path $Parent.FullName $Leaf))
    $folder=Get-Item -Force -LiteralPath $folder.FullName
    if($folder.Parent.FullName -ne $Parent.FullName -or $folder.LinkType -or
       ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected check folder.'}
    return $folder
}
$parent=New-CheckDirectory $top '.temp'
$reports=New-CheckDirectory $parent 'workflow-checks'
$nonce=[guid]::NewGuid().ToString('N')
$run=New-CheckDirectory $reports ((Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+$nonce.Substring(0,8))
# The project may contain a protected private backup. Keep every test
# input outside that tree so the real path safeguards remain enabled.
$workParent=New-CheckDirectory $top.Parent '.xuji-temp'
$work=New-CheckDirectory $workParent ('verify-'+$nonce)
$logRoot=$run.FullName
$guardPath=Join-Path $reports.FullName 'running.lock'
if(Test-Path -LiteralPath $guardPath){
    $guard=Get-Item -Force -LiteralPath $guardPath
    if($guard.LinkType -or $guard.PSIsContainer){throw 'Unexpected lock file.'}
}
$lock=[IO.File]::Open($guardPath,[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
$results=[Collections.Generic.List[object]]::new()
$built=@{}
$old=@{}
function Remove-CheckScratch {
    # Only this invocation's newly created scratch directory may be removed.
    $path=(Resolve-Path -LiteralPath $work.FullName).Path
    $expected=Join-Path $workParent.FullName ('verify-'+$nonce)
    if($path -cne $expected -or [IO.Path]::GetDirectoryName($path) -cne $workParent.FullName -or
       !(Get-Item -LiteralPath $path -Force).PSIsContainer){throw 'Check scratch identity changed.'}
    foreach($folder in $top.Parent,$workParent,$work){
        $actual=Get-Item -Force -LiteralPath $folder.FullName
        if($actual.LinkType -or ($actual.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Redirected check path.'}
    }
    if(Get-ChildItem -LiteralPath $path -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1){
        Write-Warning "Link found. Preserved test directory $path"
        return
    }
    Remove-Item -LiteralPath $path -Force -Recurse
}
function Get-CheckProgram([string]$Project){
    if($built.ContainsKey($Project)){return $built[$Project]}
    $dir=Join-Path $repo "tests/$Project"
    $file=Join-Path $dir "$Project.csproj"
    if(!(Test-Path -LiteralPath (Join-Path $dir 'obj/project.assets.json'))){
        $feed=New-CheckDirectory $work 'empty-package-source'
        $restore=@('restore',$file,'--no-dependencies','-v:q','-p:NuGetAudit=false','--source',$feed.FullName)
        if(Test-Path (Join-Path $dir 'packages.lock.json')){$restore+='--locked-mode'}
        else{$restore+='-p:RestorePackagesWithLockFile=false'}
        & dotnet @restore *> "$logRoot/$Project-restore.log"
        if($LASTEXITCODE){throw 'Local package cache is incomplete. See the restore log.'}
    }
    & dotnet build $file -c Release --no-restore -m:2 -v:q *> "$logRoot/$Project-build.log"
    if($LASTEXITCODE){throw 'Build failed. See the build log.'}
    $properties=([xml](Get-Content -LiteralPath $file -Raw)).Project.PropertyGroup
    $name=[string]$properties.AssemblyName
    if(!$name){$name=$Project}
    if($name -cnotin 'Xuji.Tests','Xuji.UiTests',$Project){throw "Unexpected assembly $name"}
    $target=[string]$properties.TargetFramework
    if($target -cnotin 'net10.0','net10.0-windows'){throw "Unexpected target $target"}
    $release=Join-Path $dir "bin/Release/$target"
    if($properties.RuntimeIdentifier){
        if($properties.RuntimeIdentifier -cne 'win-x64'){throw 'Unexpected runtime.'}
        $release=Join-Path $release 'win-x64'
    }
    $binary=Get-Item -LiteralPath (Join-Path $release "$name.exe")
    if($binary.LinkType -or $binary.Directory.FullName -ne $release){throw 'Unexpected executable location.'}
    $built[$Project]=$binary.FullName
    return $binary.FullName
}
Push-Location -LiteralPath $repo
try{
    Write-Output "Report folder $logRoot"
    foreach($k in 'TMP','TEMP','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO','DOTNET_PROCESSOR_COUNT','XUJI_TEST_PREVIEW_DIR'){
        $old[$k]=[Environment]::GetEnvironmentVariable($k,'Process')
    }
    $env:TEMP=$env:TMP=$work.FullName
    $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
    $env:DOTNET_NOLOGO='1'
    $env:DOTNET_PROCESSOR_COUNT='4'
    $env:XUJI_TEST_PREVIEW_DIR=$null
    foreach($case in $cases){
        $project,$option=$case -split ' ',2
        $tag=$project+$option
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $code=-1
        $log=Join-Path $logRoot "$tag.log"
        try{
            $program=Get-CheckProgram $project
            $arguments=@()
            if($case -cin $layout){$arguments+=(New-CheckDirectory $run $tag).FullName}
            if($option){$arguments+=$option}
            if($project -ceq 'NativePartUploadCheck'){$arguments+=$env:TEMP}
            & $program @arguments *> $log
            $code=$LASTEXITCODE
        }catch{
            $_.Exception.Message | Add-Content -LiteralPath $log
        }
        $watch.Stop()
        $status=if($code -eq 0){'PASS'}else{'FAIL'}
        $assertions=@(Select-String -LiteralPath $log -Pattern '^PASS ').Count
        $row=[pscustomobject]@{Case=$case;Status=$status;ExitCode=$code;PassLines=$assertions;DurationMs=$watch.ElapsedMilliseconds}
        $results.Add($row)
        $row | Export-Csv -LiteralPath "$logRoot/results.csv" -Append
        Write-Output "$status $case ($assertions)"
        if($code -ne 0){Get-Content -LiteralPath $log -Tail 5}
    }
}finally{
    Pop-Location
    foreach($entry in $old.GetEnumerator()){[Environment]::SetEnvironmentVariable($entry.Key,$entry.Value,'Process')}
    try{Remove-CheckScratch}finally{$lock.Dispose()}
}
$failed=@($results|Where-Object Status -ne 'PASS')
Write-Output "Finished $($results.Count) cases, $($failed.Count) failures. $logRoot/results.csv"
if($failed.Count -or $results.Count -ne @($cases).Count){throw 'Studio verification failed.'}
