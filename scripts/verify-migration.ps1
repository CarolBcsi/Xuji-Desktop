param([Parameter(Mandatory)][string]$SourceRoot)
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
 $legacy=(Resolve-Path -LiteralPath $SourceRoot).Path
 $private=Join-Path $PWD.Path 'private-backup'
 if(-not (Test-Path -LiteralPath $private)){[void][IO.Directory]::CreateDirectory($private)}
 if((Get-Item -LiteralPath $private).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'private-backup is a link'}
 $target=Join-Path $private ('migration-'+[guid]::NewGuid().ToString('N'))
 $dir=[IO.Directory]::CreateDirectory($target)
 $acl=Get-Acl -LiteralPath $target
 $acl.SetAccessRuleProtection($true,$false)
 $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.WindowsIdentity]::GetCurrent().User,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
 Set-Acl -LiteralPath $target -AclObject $acl
 $copy=Join-Path $target 'input'
 $items=@('02-追番监控\monitor_map.json','02-追番监控\下载名单.json','02-追番监控\下载名单_整部补全.json','02-追番监控\upload_rules.json','01-B站投稿流水线\pipeline_state.json')
 $pipeline='01-B站投稿流水线'
 $items+='02-追番监控\publication_verification.json'
 foreach($name in @('week','bili_down','collection_episodes','monitor_state','fastlane_state','.parts_cleanup')){
   $items+=Join-Path '02-追番监控' ($name+'.json')
 }
 foreach($name in @('anime_giveup','episode_giveup','replacement_download_requests','replacement_scan','replacement_apply','plan','upload_continuation','upload_throttle','collection_binding_apply','collection_backfill','collection_order_maintenance','archive_delete_ledger','archive_delete_ledger.quarantined','output_cleanup_report')){
   $items+=Join-Path $pipeline ($name+'.json')
 }
 foreach($sub in @('upload_attempts','upload_attempts_replacement','post_upload_attempts','collection_order_maintenance_attempts')){
   $base=Join-Path $pipeline $sub
   $folder=Join-Path $legacy $base
   foreach($p in @($legacy,(Join-Path $legacy $pipeline),$folder)){
     if((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'linked source'}
   }
   [void][IO.Directory]::CreateDirectory((Join-Path $copy $base))
   foreach($f in Get-ChildItem -LiteralPath $folder -File -Filter '*.json'){
     $items+=Join-Path $base $f.Name
   }
 }
 $checks=foreach($rel in $items){
   $src=Join-Path $legacy $rel
   $dst=Join-Path $copy $rel
   foreach($p in @($legacy,(Split-Path $src),$src)){
     if((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'linked input'}
   }
   $hash=(Get-FileHash -LiteralPath $src).Hash
   [void][IO.Directory]::CreateDirectory((Split-Path $dst))
   [IO.File]::Copy($src,$dst,$false)
   if((Get-FileHash -LiteralPath $dst).Hash -ne $hash){throw "snapshot mismatch $rel"}
   [pscustomobject]@{File=$rel;SHA256=$hash}
 }
 $checks|Export-Csv -LiteralPath (Join-Path $target 'sha256.csv')
 Write-Output "Isolated rehearsal: $target"
 try {
   dotnet run --project tests/Xuji.Tests -c Release --no-restore -- --migration-rehearsal $copy (Join-Path $target 'output')
   if($LASTEXITCODE){throw "rehearsal failed; retain private snapshot"}
 } finally {
   foreach($item in $checks){
     foreach($root in @($legacy,$copy)){
       if((Get-FileHash -LiteralPath (Join-Path $root $item.File)).Hash -ne $item.SHA256){throw 'source or snapshot changed'}
     }
   }
   Write-Output "PASS $($checks.Count) original files and their copies remain byte-identical"
 }
}finally{Pop-Location}
