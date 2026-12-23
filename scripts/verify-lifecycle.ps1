#requires -Version 7.2
[CmdletBinding()]
param(
    [string]$OldVersion='0.15.0',
    [string]$NewVersion='0.16.0',
    [string]$OldSha256,
    [string]$NewSha256,
    [switch]$Execute,
    [switch]$VerifyReinstall,
    [switch]$ConfirmEmptyTestProfile,
    [string]$ExpectedSid
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
function Require($condition,[string]$message){if(!$condition){throw $message}}
Require ($IsWindows -and [Environment]::Is64BitProcess) 'Requires 64-bit Windows PowerShell 7.'
foreach($value in $OldVersion,$NewVersion){
    Require ($value -cmatch '\A(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})\z') 'Use a three-part MSI version.'
    $v=[version]$value
    Require ($v.Major -le 255 -and $v.Minor -le 255 -and $v.Build -le 65535) 'MSI version out of range.'
}
Require ([version]$OldVersion -lt [version]$NewVersion) 'Upgrade requires a strictly newer version.'
$upgradeCode='{C984515A-E277-4DBD-BDF9-7F2992E230CE}'
$wi=New-Object -ComObject WindowsInstaller.Installer
$artifacts=Join-Path (Split-Path $PSScriptRoot) 'artifacts'
function LocalOnly([string]$path){
    Require ($path -match '^[a-z]:\\' -and [IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).DriveType -eq 'Fixed') 'Use a local fixed drive.'
    for($dir=$path;$dir;$dir=[IO.Path]::GetDirectoryName($dir)){
        if(Test-Path -LiteralPath $dir){
            $file=Get-Item -LiteralPath $dir -Force
            Require (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) "Unexpected link: $dir"
        }
    }
}
function Rows($database,[string]$table){
    $view=$database.OpenView("SELECT * FROM $table")
    try{
        [void]$view.Execute()
        while($row=$view.Fetch()){,$row}
    }finally{[void]$view.Close()}
}
function InspectPackage([string]$version,[string]$pin){
    $folder=Join-Path $artifacts "setup-$version"
    $path=Join-Path $folder "Xuji-Offline-$version-x64.msi"
    $manifest=Join-Path $folder 'payload.csv'
    $hashFile=Join-Path $folder 'SHA256.txt'
    foreach($file in $path,$manifest,$hashFile){
        LocalOnly $file
        Require (Test-Path -LiteralPath $file -PathType Leaf) "Missing $file"
    }
    $digest=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    Require ((Get-Content -LiteralPath $hashFile -Raw).Trim() -eq $digest) "MSI checksum mismatch: $version"
    if($Execute -or $pin){Require ($pin -match '\A[0-9a-f]{64}\z' -and $pin -eq $digest) "Independent SHA256 pin missing or wrong: $version"}
    $hashes=@{}
    foreach($row in Import-Csv -LiteralPath $manifest){
        Require ($row.Path -match '\A(?:[a-z0-9_-]+\\)*[a-z0-9._-]+\.(dll|json|exe)\z' -and
            $row.SHA256 -match '\A[0-9a-f]{64}\z' -and !$hashes.ContainsKey($row.Path)) 'Invalid or duplicate payload entry.'
        $hashes[$row.Path]=$row.SHA256
    }
    foreach($name in 'Xuji.Desktop.exe','worker\Xuji.Worker.exe','Xuji.Core.dll'){
        Require $hashes.ContainsKey($name) "Missing $name in release manifest"
    }
    # Read-only MSI database. No Win32_Product enumeration, extraction, repair or registration.
    $db=$wi.OpenDatabase($path,0)
    $props=@{}
    foreach($r in Rows $db 'Property'){$props[$r.StringData(1)]=$r.StringData(2)}
    Require ($props['ProductName'] -ceq '序集 · 离线预览' -and $props['Manufacturer'] -ceq 'Xuji' -and
        $props['ProductVersion'] -ceq $version -and $props['ProductLanguage'] -eq '2052' -and
        $props['UpgradeCode'] -eq $upgradeCode -and $props['MSIRESTARTMANAGERCONTROL'] -eq 'Disable' -and
        !$props.ContainsKey('ALLUSERS') -and !$props.ContainsKey('MSIINSTALLPERUSER') -and
        $db.SummaryInformation(0).Property(7) -eq 'x64;2052') 'Unexpected MSI identity, language, scope or architecture.'
    $code=$props['ProductCode']
    Require ($code -eq ([guid]::ParseExact($code,'B')).ToString('B') -and $code -ne $upgradeCode) 'Unexpected ProductCode.'
    $allowed='Upgrade','LaunchCondition','Property','Directory','Registry','RemoveFile','File','Shortcut','Component','Feature','FeatureComponents',
        'AdminUISequence','AdminExecuteSequence','AdvtExecuteSequence','InstallUISequence','InstallExecuteSequence','Media','MsiFileHash','_Validation'
    foreach($r in Rows $db '_Tables'){Require ($r.StringData(1) -in $allowed) "Unexpected MSI table: $($r.StringData(1))"}
    $upgrade=@(Rows $db 'Upgrade')
    Require ($upgrade.Count -eq 2 -and
        @($upgrade|Where-Object {$_.StringData(1) -eq $upgradeCode -and $_.StringData(3) -eq $version -and $_.StringData(7) -eq 'WIX_UPGRADE_DETECTED'}).Count -eq 1 -and
        @($upgrade|Where-Object {$_.StringData(1) -eq $upgradeCode -and $_.StringData(2) -eq $version -and $_.StringData(7) -eq 'WIX_DOWNGRADE_DETECTED'}).Count -eq 1 -and
        @(Rows $db 'LaunchCondition'|Where-Object {$_.StringData(1) -eq 'NOT WIX_DOWNGRADE_DETECTED'}).Count -eq 1) 'Unexpected upgrade or downgrade rules.'
    foreach($r in Rows $db 'Media'){Require ($r.StringData(4) -match '^#cab[0-9]+\.cab$') 'External cabinet not permitted.'}
    $dirs=@{}
    foreach($r in Rows $db 'Directory'){
        $dirs[$r.StringData(1)]=@($r.StringData(2),$r.StringData(3).Split('|')[-1])
    }
    Require ($dirs['LocalAppDataFolder'][0] -eq 'TARGETDIR' -and $dirs['ProgramMenuFolder'][0] -eq 'TARGETDIR') 'Unexpected standard directory.'
    $relative=@{}
    foreach($key in $dirs.Keys){
        if($key -in 'TARGETDIR','LocalAppDataFolder','ProgramMenuFolder'){continue}
        $id=$key;$sub=''
        for($level=0;$level -le 8;$level++){
            $item=$dirs[$id]
            if($item[0] -eq 'LocalAppDataFolder'){
                Require ($item[1] -ceq 'XujiOffline') 'Unexpected installation destination.'
                $relative[$key]=$sub;break
            }
            Require ($item[1] -match '^[a-z0-9_-]+$') 'Unexpected subdirectory.'
            $sub=$item[1]+'\'+$sub;$id=$item[0]
        }
        Require $relative.ContainsKey($key) 'Invalid directory hierarchy.'
    }
    foreach($r in Rows $db 'RemoveFile'){
        Require (!$r.StringData(3) -and $r.StringData(5) -eq '2' -and $relative.ContainsKey($r.StringData(4))) 'Unexpected cleanup rule.'
    }
    foreach($r in Rows $db 'Registry'){
        Require ($r.StringData(2) -eq '1' -and $r.StringData(3) -eq 'Software\Xuji\OfflineInstaller' -and
            $r.StringData(5) -eq '[ProductVersion]') 'Unexpected registry write.'
    }
    $links=@(Rows $db 'Shortcut')
    Require ($links.Count -eq 1 -and $links[0].StringData(2) -eq 'ProgramMenuFolder' -and
        $links[0].StringData(3).Split('|')[-1] -eq '序集（离线预览）' -and $links[0].StringData(5) -eq '[#DesktopExe]') 'Unexpected shortcut.'
    $components=@{};$seen=@{}
    foreach($r in Rows $db 'Component'){
        Require $relative.ContainsKey($r.StringData(3)) 'Component outside program directory.'
        $components[$r.StringData(1)]=$relative[$r.StringData(3)]
    }
    foreach($r in Rows $db 'File'){
        $file=$components[$r.StringData(2)]+$r.StringData(3).Split('|')[-1]
        Require ($components.ContainsKey($r.StringData(2)) -and $hashes.ContainsKey($file) -and !$seen.ContainsKey($file)) "Unexpected MSI payload: $file"
        $seen[$file]=$true
    }
    Require ($seen.Count -eq $hashes.Count) 'Incomplete MSI payload.'
    Write-Host "PASS read-only MSI structure, checksum, $($hashes.Count) payload names: $version SHA256=$digest"
    return [pscustomobject]@{Version=$version;Code=$code;Path=$path;Hash=$digest;Files=$hashes}
}
$old=InspectPackage $OldVersion $OldSha256
$new=InspectPackage $NewVersion $NewSha256
Require ($old.Code -ne $new.Code) 'Major upgrade requires distinct ProductCodes.'
if(!$Execute){
    Require (!$VerifyReinstall) 'Reinstallation requires explicit execution in the dedicated test profile.'
    Write-Output 'READ ONLY: no MSI operations, files or product changes. NOT RUN: install, upgrade, exit, uninstall and rollback.'
    return
}

# Changing the workstation is opt-in and restricted to a disposable local account.
Require ($ConfirmEmptyTestProfile -and $ExpectedSid -match '^S-1-5-21-[0-9-]+$') 'Explicit test profile confirmation and expected SID required.'
Require ([Environment]::UserInteractive -and ![Console]::IsInputRedirected) 'Interactive local console required.'
$profileRoot=[Environment]::GetFolderPath('UserProfile')
$localRoot=[Environment]::GetFolderPath('LocalApplicationData')
$menu=[Environment]::GetFolderPath('Programs')
$program=Join-Path $localRoot 'XujiOffline'
$dataRoot=Join-Path $localRoot 'Xuji'
$data=Join-Path $dataRoot 'OfflinePreview'
$shortcut=Join-Path $menu '序集（离线预览）.lnk'
$registry='HKCU:\Software\Xuji\OfflineInstaller'
$evidence=Join-Path $localRoot ('XujiMsiTestLogs\'+[guid]::NewGuid().ToString('N'))
$msiexec=Join-Path ([Environment]::SystemDirectory) 'msiexec.exe'
function CheckAccount{
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $principal=[Security.Principal.WindowsPrincipal]::new($identity)
    Require ($identity.Name -ieq ([Environment]::MachineName+'\XujiMsiTest') -and $identity.User.Value -eq $ExpectedSid -and
        !$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) 'Use only the dedicated local XujiMsiTest account without elevation.'
    Require ((Split-Path $profileRoot -Leaf) -eq 'XujiMsiTest' -and $localRoot -eq (Join-Path $profileRoot 'AppData\Local') -and
        $menu.StartsWith(($profileRoot+'\'),[StringComparison]::OrdinalIgnoreCase)) 'Unexpected or redirected test profile.'
    foreach($file in $program,$data,$shortcut,$evidence){LocalOnly $file}
    Require (@(Get-Process|Where-Object {$_.ProcessName -in 'Xuji.Desktop','Xuji.Worker'}).Count -eq 0) 'Desktop or Worker still running. Exit normally; never kill processes.'
}
function CheckRegistered($expected){
    $installer=New-Object -ComObject WindowsInstaller.Installer
    $related=$installer.RelatedProducts($upgradeCode)
    if($null -eq $expected){
        Require ($related.Count() -eq 0 -and $installer.ProductState($old.Code) -eq -1 -and
            $installer.ProductState($new.Code) -eq -1) 'Related or existing registration found; stop.'
        foreach($file in $program,$shortcut,$registry){Require (!(Test-Path -LiteralPath $file)) "Unexpected installation residue: $file"}
    }else{
        Require ($related.Count() -eq 1 -and $related.Item(0) -eq $expected.Code -and
            $installer.ProductState($expected.Code) -eq 5 -and $installer.ProductInfo($expected.Code,'VersionString') -eq $expected.Version -and
            [IO.Path]::TrimEndingDirectorySeparator($installer.ProductInfo($expected.Code,'InstallSource')) -eq (Split-Path $expected.Path) -and (Test-Path -LiteralPath $registry) -and
            (Test-Path -LiteralPath $shortcut -PathType Leaf)) 'Installed identity, version or shortcut mismatch.'
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        Require ($link.TargetPath -eq (Join-Path $program 'Xuji.Desktop.exe')) 'Unexpected shortcut target.'
        CompareTree $program $expected.Files
    }
}
function ReadTree([string]$base){
    LocalOnly $base
    Require (Test-Path -LiteralPath $base -PathType Container) "Missing directory: $base"
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($base)
    $result=@{}
    while($pending.Count){
        foreach($file in Get-ChildItem -LiteralPath $pending.Pop() -Force){
            Require (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) 'Links are not allowed in test data or payload.'
            if($file.PSIsContainer){$pending.Push($file.FullName);continue}
            $result.Add([IO.Path]::GetRelativePath($base,$file.FullName),(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
        }
    }
    return $result
}
function CompareTree([string]$base,$reference){
    $found=ReadTree $base
    Require ($found.Count -eq $reference.Count) "File count changed: $base"
    foreach($item in $reference.Keys){Require ($reference[$item] -eq $found[$item]) "File changed or missing: $item"}
    Write-Host "PASS $($found.Count) file hashes in $base"
}
function SaveData([string]$phase){
    CheckAccount
    $files=ReadTree $data
    Require $files.ContainsKey('offline.db') 'No offline test database. Aborting.'
    $copy=Join-Path $evidence $phase
    Require (!(Test-Path -LiteralPath $copy)) 'Never overwrite a snapshot.'
    foreach($item in $files.Keys){
        $target=Join-Path $copy $item
        LocalOnly $target
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        [IO.File]::Copy((Join-Path $data $item),$target,$false)
    }
    CompareTree $copy $files
    CompareTree $data $files
    $files|ConvertTo-Json|Out-File -LiteralPath (Join-Path $evidence "$phase.json") -Encoding utf8NoBOM -NoClobber
    return $files
}
function ConfirmExact([string]$phrase){
    $answer=Read-Host "Type exactly '$phrase' to continue; anything else stops without cleanup"
    Require ($answer -ceq $phrase) 'Confirmation declined; no further steps.'
}
function RunStage([ValidateSet('INSTALL','UPGRADE','UNINSTALL','REINSTALL','REMOVEAGAIN')][string]$stage){
    $package=if($stage -eq 'INSTALL'){$old}else{$new}
    ConfirmExact "$stage $($package.Version) XujiMsiTest"
    CheckAccount
    switch($stage){
        INSTALL {
            CheckRegistered $null
            Require (!(Test-Path -LiteralPath $dataRoot) -and !(Test-Path -LiteralPath 'HKCU:\Software\Xuji')) 'Profile is not blank.'
            Require (!(Test-Path -LiteralPath $evidence)) 'Evidence folder already exists.'
            [void][IO.Directory]::CreateDirectory($evidence)
            Write-Host "Logs and snapshots: $evidence"
        }
        UPGRADE {CheckRegistered $old;CompareTree $data $preUpgrade}
        UNINSTALL {CheckRegistered $new;CompareTree $data $preUninstall}
        REINSTALL {CheckRegistered $null;CompareTree $data $preUninstall}
        REMOVEAGAIN {CheckRegistered $new;CompareTree $data $preUninstall}
    }
    LocalOnly $package.Path
    $handle=[IO.File]::Open($package.Path,'Open','Read','Read')
    try{
        Require ((Get-FileHash -InputStream $handle -Algorithm SHA256).Hash -eq $package.Hash) 'MSI changed after inspection.'
        $log=Join-Path $evidence "$stage.log"
        Require (!(Test-Path -LiteralPath $log)) 'Log already exists.'
        $operation=if($stage -in 'UNINSTALL','REMOVEAGAIN'){'/x '+$package.Code}else{'/i "'+$package.Path+'"'}
        $arguments=$operation+' /qn /norestart /L*v "'+$log+'"'
        $result=Start-Process -FilePath $msiexec -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
        Require ($result.ExitCode -eq 0) "MSI exit $($result.ExitCode); stop and inspect $log"
    }finally{$handle.Dispose()}
    CheckAccount
    switch($stage){
        INSTALL {CheckRegistered $old;Require (!(Test-Path -LiteralPath $dataRoot)) 'MSI unexpectedly created user data.'}
        UPGRADE {CheckRegistered $new;CompareTree $data $preUpgrade}
        UNINSTALL {CheckRegistered $null;CompareTree $data $preUninstall}
        REINSTALL {CheckRegistered $new;CompareTree $data $preUninstall}
        REMOVEAGAIN {CheckRegistered $null;CompareTree $data $preUninstall}
    }
    # Attest only after both exit status and postconditions. No SID, user paths,
    # private filenames or logs are copied into the portable stage receipt.
    LocalOnly $log
    Require ((Get-Item -LiteralPath $log).Length -gt 0) 'Missing MSI log.'
    $receipt=[ordered]@{
        Run=(Split-Path $evidence -Leaf);Stage=$stage;Version=$package.Version
        Package=$package.Hash;Product=$package.Code;Exit=[int]$result.ExitCode
        Payload=$package.Files.Count;Log=(Get-FileHash -LiteralPath $log).Hash
        Registered=($stage -notin 'UNINSTALL','REMOVEAGAIN')
        Profile=if($stage -eq 'INSTALL'){'absent'}elseif($stage -eq 'UPGRADE'){'before-upgrade'}else{'before-uninstall'}
    }
    $receipt|ConvertTo-Json|Out-File -LiteralPath (Join-Path $evidence "$stage.stage.json") -Encoding utf8NoBOM -NoClobber
    Write-Host "PASS $stage $($package.Version)"
}
CheckAccount
CheckRegistered $null
Require (!(Test-Path -LiteralPath $dataRoot) -and !(Test-Path -LiteralPath 'HKCU:\Software\Xuji')) 'Existing user data or installation; stop.'
RunStage INSTALL
Write-Host 'Open the OLD Start menu shortcut. Verify stopped state. Create only test item Lifecycle01. Use Exit and Stop Worker.'
ConfirmExact 'OLD STOPPED AND EXITED'
CheckAccount
CheckRegistered $old
$preUpgrade=SaveData 'before-upgrade'
RunStage UPGRADE
Write-Host 'Open the NEW Start menu shortcut. Verify stopped state and retained Lifecycle01. Use Exit and Stop Worker.'
ConfirmExact 'NEW STOPPED DATA VERIFIED AND EXITED'
CheckAccount
CheckRegistered $new
$preUninstall=SaveData 'before-uninstall'
RunStage UNINSTALL
if($VerifyReinstall){
    # Compare the entire private profile byte-for-byte before any application can open the database.
    RunStage REINSTALL
    $installed=SaveData 'after-reinstall'
    CompareTree (Join-Path $evidence 'before-uninstall') $installed
    CompareTree (Join-Path $evidence 'before-upgrade') $preUpgrade
    RunStage REMOVEAGAIN
    CompareTree $data $installed
    Write-Output "PASS 01-01.04 reinstalled program and shortcut verified; all profile bytes retained through second removal"
}else{Write-Output 'NOT RUN: reinstall and second removal.'}
Write-Output "PASS isolated lifecycle with operator confirmations. Data retained. Rollback NOT RUN. Evidence: $evidence"
