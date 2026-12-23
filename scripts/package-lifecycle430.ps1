#requires -Version 7.2
# Isolated lifecycle pair for the 0.43.0 candidate only. No installation, file association or registration.
param([switch]$VerifyOnly)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path $PSScriptRoot)
try {
    $root='.'
    $target='artifacts/Xuji-Lifecycle-0.42.0-to-0.43.0-x64.zip'
    $known=Import-Csv -LiteralPath 'scripts/lifecycle430-files.csv' -Encoding utf8
    $wanted=[ordered]@{}
    foreach($line in $known){
        if($line.Path -notmatch '^[^:/\\]+(/[^:/\\]+)*$' -or $line.Path.Split('/') -contains '..' -or
           $line.SHA256 -cnotmatch '^[A-F0-9]{64}$' -or $wanted.Contains($line.Path)){throw 'Invalid kit list'}
        $wanted.Add($line.Path,$line.SHA256)
    }
    if($wanted.Count -ne 10 -or $wanted['artifacts/setup-0.42.0/Xuji-Offline-0.42.0-x64.msi'] -cne 'AF808180534E02C8933FEF43DEC062E5826E55B96ADBD15C7464EC7B7DD981F9' -or $wanted['artifacts/setup-0.43.0/Xuji-Offline-0.43.0-x64.msi'] -cne '36FF3D767307934D81D71F9C69DCE4EB150E31285501D4614BC027972B3FE65F'){
        throw 'Unexpected kit scope'
    }
    function Plain([string]$path){
        $item=Get-Item -Force -LiteralPath $path
        if($item.LinkType -or ([int]$item.Attributes -band 0x441400)){throw "Expected plain local file or directory: $path"}
        $item.FullName
    }
    $null=Plain 'artifacts'
    $null=Plain $root
    $wanted.Add('00-独立环境验收.md',(Get-FileHash -LiteralPath (Plain 'docs/独立环境验收430.md')).Hash)
    $wanted.Add('校验清单.csv',(Get-FileHash -LiteralPath (Plain 'scripts/lifecycle430-files.csv')).Hash)
    function Inspect([string]$path){
        $zip=[IO.Compression.ZipFile]::OpenRead((Plain $path))
        try{
            $seen=@{}
            foreach($entry in $zip.Entries){
                $name=$entry.FullName
                if(!$wanted.Contains($name) -or $seen.ContainsKey($name) -or $entry.Length -gt 128MB){throw "Unexpected file: $name"}
                $seen[$name]=1
                $stream=$entry.Open()
                try{$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))}finally{$stream.Dispose()}
                if($digest -cne $wanted[$name]){throw "Digest mismatch: $name"}
            }
            if($seen.Count -ne $wanted.Count){throw 'Incomplete kit'}
        }finally{$zip.Dispose()}
    }
    if(!$VerifyOnly){
        if(Test-Path -LiteralPath $target){throw 'Refusing to overwrite existing kit'}
        $temp='artifacts/kit-'+[guid]::NewGuid().ToString('N')+'.partial'
        $out=[IO.File]::Open($temp,'CreateNew','Write','None')
        try{
            $zip=[IO.Compression.ZipArchive]::new($out,'Create',$true,[Text.Encoding]::UTF8)
            try{
                foreach($name in $wanted.Keys){
                    if($name -eq '00-独立环境验收.md'){$path=Plain 'docs/独立环境验收430.md'}
                    elseif($name -eq '校验清单.csv'){$path=Plain 'scripts/lifecycle430-files.csv'}
                    else{
                        $path=$root
                        foreach($part in $name.Split('/')){$path=Plain (Join-Path $path $part)}
                    }
                    if((Get-FileHash -LiteralPath $path).Hash -cne $wanted[$name]){throw "Changed input: $name"}
                    $null=[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$path,$name,'Fastest')
                }
            }finally{$zip.Dispose()}
        }finally{$out.Dispose()}
        Inspect $temp
        [IO.File]::Move((Resolve-Path $temp).Path,(Join-Path $PWD.Path $target),$false)
    }
    Inspect $target
    "PASS lifecycle pair · 12 entries individually read and SHA256 verified; two MSIs, manifests, checks and guides"
    "ZIP SHA256 $((Get-FileHash $target).Hash)"
    'NOT RUN: registration, network requests, account operations or actual publication.'
}finally{Pop-Location}
