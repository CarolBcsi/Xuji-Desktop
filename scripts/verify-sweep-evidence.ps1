#requires -Version 7.2
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,[switch]$Stage,[switch]$CheckRuns)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
    $release=Get-Item -LiteralPath "artifacts/setup-$Version"
    if($release.Attributes -band [IO.FileAttributes]::ReparsePoint -or
        (Get-FileHash -LiteralPath "$release/Xuji-Offline-$Version-x64.msi").Hash -cne (Get-Content "$release/SHA256.txt" -First 1)){
        throw 'Expected the original isolated MSI'
    }
    foreach($folder in '联搜演练','六源联搜'){
        $source=Get-Item -LiteralPath "docs/$folder"
        $target=Join-Path $release.FullName $folder
        $list=@(Get-ChildItem -LiteralPath $source.FullName -Force)
        $expected=if($folder -eq '联搜演练'){12}else{15}
        if($source.Attributes -band [IO.FileAttributes]::ReparsePoint -or $list.Length -ne $expected -or
            @($list|Where-Object {$_.PSIsContainer -or $_.Attributes -band [IO.FileAttributes]::ReparsePoint -or
                $_.Extension -notin '.json','.html','.md'}).Length){throw "Unexpected fixture tree $folder"}
        $adding=$Stage -and !(Test-Path -LiteralPath $target)
        $pending=if($adding){[IO.Directory]::CreateDirectory("$target.$([guid]::NewGuid().ToString('N')).partial")}else{Get-Item -LiteralPath $target}
        if($pending.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
        foreach($file in $list){
            $dst=Join-Path $pending.FullName $file.Name
            if($adding){[IO.File]::Copy($file.FullName,$dst,$false)}
            if((Get-Item -LiteralPath $dst).Attributes -band [IO.FileAttributes]::ReparsePoint -or
                (Get-FileHash -LiteralPath $dst).Hash -cne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Fixture mismatch $folder"}
        }
        if(@(Get-ChildItem -LiteralPath $pending.FullName -Force).Length -ne $expected){throw "Unexpected fixture count $folder"}
        if($adding){[IO.Directory]::Move($pending.FullName,$target)}
        "PASS $folder · $expected files match, no linked inputs or overwrite"
    }
    if(!$CheckRuns){return}
    function Proof([string]$name){
        $lines=Get-Content -LiteralPath "evidence/$name.txt"
        if($lines -match '^(Unhandled exception|FAIL )'){throw "Nonpassing log $name"}
        @($lines -cmatch '^PASS ')
    }
    $pair=Proof "version-pair-$Version"
    $common=@(Proof "$Version-verify-sweep38")+@(Proof "$Version-verify-sweep38-worker")
    foreach($prefix in '联搜清单','本机联搜路线','联搜防护','联搜身份','联搜独立 Worker','联搜投递'){
        $pattern="^PASS $prefix · "
        $left=@($common -cmatch $pattern)
        $right=@($pair -cmatch $pattern)
        if(!$left.Length -or ($left -join "`n") -cne ($right -join "`n")){throw "Different runtime checks $prefix"}
        "PASS $prefix · $($left.Length) assertions match extracted binaries"
    }
    foreach($mode in 'author','ui'){
        $src=@(Proof "$Version-verify-sweep38-$mode")
        $out=@(Proof "packaged-sweep-$mode-$Version")
        if(!$src.Length -or ($src -join "`n") -cne ($out -join "`n")){throw "Different UI assertions $mode"}
        "PASS WPF $mode · $($src.Length) assertions match extracted binaries"
    }
    if(@(Proof "six-$Version").Length -lt 13){throw 'Missing six-source verification'}
    'NOT RUN: external requests, production credentials, remote files, MSI registration, or business sign-off'
}finally{Pop-Location}
