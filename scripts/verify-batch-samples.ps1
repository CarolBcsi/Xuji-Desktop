#requires -Version 7.2
param([Parameter(Mandatory)][string]$Ffmpeg,[switch]$Stage)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 $line=Get-Content -LiteralPath 'evidence/verify-batch36-examples.txt' -Tail 1
 if(!$line.StartsWith('SYNTHETIC=')){throw 'Run the isolated batch36-examples suite first.'}
 $dir=[IO.Path]::GetFullPath($line.Substring(10))
 $relative=[IO.Path]::GetRelativePath([IO.Path]::GetTempPath(),$dir)
 if($relative -notmatch '^xuji-guide36-[a-z0-9.]+\\batch-worker-[0-9a-f]{32}\\fixture$'){throw 'Not a synthetic fixture'}
 function LocalOnly($file){
    for($p=Get-Item -LiteralPath $file; $p; $p=if($p -is [IO.FileInfo]){$p.Directory}else{$p.Parent}){
        if($p.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected link'}
    }
 }
 LocalOnly $dir
 $root=Join-Path (Split-Path $dir) 'queue/offline-intake'
 LocalOnly $root
 function Decode([string]$file,[string]$start,[string[]]$options){
    $info=[Diagnostics.ProcessStartInfo]::new($Ffmpeg)
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true
    foreach($arg in (@('-nostdin','-v','error','-protocol_whitelist','file','-ss',$start,'-i',$file)+$options+@('pipe:1'))){$info.ArgumentList.Add($arg)}
    $proc=[Diagnostics.Process]::Start($info)
    $stream=[IO.MemoryStream]::new()
    try{
       $proc.StandardOutput.BaseStream.CopyTo($stream)
       $proc.WaitForExit()
       if($proc.ExitCode -ne 0){throw 'Failed to decode fixture'}
       return ,$stream.ToArray()
    }finally{$proc.Dispose();$stream.Dispose()}
 }
 function Sample([string]$file,[string]$start,[int]$channel,[int]$hz){
    $rgb=Decode $file $start @('-an','-frames:v','1','-vf','scale=2:2','-pix_fmt','rgb24','-f','rawvideo')
    if($rgb.Length -ne 12){throw 'Missing frame'}
    for($i=0;$i -lt 12;$i++){
        if(($i%3 -eq $channel -and $rgb[$i] -lt 95) -or ($i%3 -ne $channel -and $rgb[$i] -gt 28)){throw 'Unexpected source or tail frame'}
    }
    $pcm=Decode $file $start @('-vn','-t','0.4','-ac','1','-ar','8000','-f','s16le')
    if($pcm.Length -ne 6400){throw 'Missing audio'}
    $cross=0
    for($i=2;$i -lt $pcm.Length;$i+=2){
        if([BitConverter]::ToInt16($pcm,$i-2) -le 0 -and [BitConverter]::ToInt16($pcm,$i) -gt 0){$cross++}
    }
    if([Math]::Abs($cross/0.4-$hz) -gt 5){throw 'Unexpected tone'}
    return "RGB=$($rgb[0]),$($rgb[1]),$($rgb[2]); Hz=$($cross/0.4)"
 }
 $expected=@{}
 foreach($name in 'Batch36-S01E03-FSDM.mp4','Batch36-S01E05-AniCh.mp4'){
    $source=Join-Path $dir $name
    LocalOnly $source
    $expected[(Get-FileHash -LiteralPath $source).Hash]=$name
 }
 $sets=@(Get-ChildItem -LiteralPath $root -Directory)
 if($sets.Count -ne 2){throw 'Expected two jobs'}
 foreach($item in $sets){
    if($item.Name -notmatch '^[0-9a-f]{32}$'){throw 'Invalid job folder'}
    $source=Join-Path $item.FullName 'input/source.mp4'
    $video=Join-Path $item.FullName 'render/result.mp4'
    LocalOnly $source
    LocalOnly $video
    $digest=(Get-FileHash -LiteralPath $source).Hash
    if(!$expected.ContainsKey($digest)){throw 'Wrong source or duplicate'}
    $name=$expected[$digest]
    $expected.Remove($digest)
    $body=if($name -like '*03-FSDM.mp4'){Sample $video '0.2' 0 330}else{Sample $video '0.2' 1 550}
    $tail=Sample $video '1.3' 2 660
    "PASS $name · $body -> $tail · output=$((Get-FileHash -LiteralPath $video).Hash)"
 }
 if($Stage){
    $release=Join-Path $PWD.Path 'artifacts/setup-0.36.0'
    LocalOnly $release
    $target=Join-Path $release '批量镜像演练'
    if(Test-Path -LiteralPath $target){throw 'Never overwrite existing samples'}
    Copy-Item -LiteralPath 'docs/批量镜像演练' -Destination $target -Recurse
    $media=New-Item -ItemType Directory -Path (Join-Path $target '合成样片')
    foreach($name in 'Batch36-S01E03-FSDM.mp4','Batch36-S01E03-AniCh.mp4','Batch36-S01E05-AniCh.mp4','片尾.mp4','两条授权来源.json'){
        $path=Join-Path $dir $name
        LocalOnly $path
        $out=Join-Path $media.FullName $name
        [IO.File]::Copy($path,$out,$false)
        if((Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath $out).Hash){throw 'Staging hash mismatch'}
    }
    'PASS 四份合成样片与本机清单副本哈希一致，仅供隔离测试。'
 }
}finally{Pop-Location}
