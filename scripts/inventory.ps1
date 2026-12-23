param([string]$SourceRoot,[string]$OutputFile)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $SourceRoot).Path.TrimEnd('\')
$out=[IO.Path]::GetFullPath($OutputFile)
if($out.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw '清单不得写入旧根'}
# 不跟随重解析点；本脚本只读取元数据和文件字节，不加载任何旧模块。
function Walk([string]$dir){
 foreach($entry in Get-ChildItem -LiteralPath $dir -Force){
  if($entry.Attributes -band [IO.FileAttributes]::ReparsePoint){
   [pscustomobject]@{Path=$entry.FullName.Substring($root.Length+1);Bytes=$null;SHA256='';Status='REPARSE_NOT_FOLLOWED'}
  } elseif($entry.PSIsContainer){Walk $entry.FullName}
  else{
   try {$hash=(Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash;$status='HASHED'}
   catch {$hash='';$status='READ_FAILED'}
   [pscustomobject]@{Path=$entry.FullName.Substring($root.Length+1);Bytes=$entry.Length;SHA256=$hash;Status=$status}
  }
 }
}
Walk $root | Export-Csv -LiteralPath $out -NoTypeInformation -Encoding UTF8
