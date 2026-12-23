param(
 [Parameter(Mandatory=$true,ParameterSetName='Compare')][string]$Tanuki,
 [Parameter(Mandatory=$true,ParameterSetName='Compare')][string]$Sato,
 [Parameter(Mandatory=$true,ParameterSetName='FollowUp')][string]$Episode2
)
$ErrorActionPreference='Stop'
$work=[IO.Directory]::CreateTempSubdirectory('Xuji-ProgrammeCaption-').FullName
$meta=Join-Path $env:windir 'System32/WinMetadata'
$framework=Join-Path $env:windir 'Microsoft.NET/Framework64/v4.0.30319'
$references=@('Foundation','Graphics','Media','Globalization','Storage','System')|ForEach-Object {"/r:$meta\Windows.$_.winmd"}
$system=@('System.Runtime','System.Runtime.WindowsRuntime','System.Runtime.InteropServices.WindowsRuntime') | ForEach-Object {"/r:$framework\$_.dll"}
$exe=Join-Path $work 'LocalCaptions.exe'
Write-Output $work
& "$framework\csc.exe" /nologo /optimize /platform:x64 /codepage:65001 "/out:$exe" @references @system "$PSScriptRoot\Program.cs"
if($LASTEXITCODE -ne 0){throw "编译失败"}
if($Episode2){
    & $exe (Get-Command ffmpeg).Source --episode2 (Resolve-Path -LiteralPath $Episode2).Path
}else{
    & $exe (Get-Command ffmpeg).Source (Resolve-Path -LiteralPath $Tanuki).Path (Resolve-Path -LiteralPath $Sato).Path
}
if($LASTEXITCODE -ne 0){throw "字幕检查失败"}
