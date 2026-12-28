param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$project=Join-Path $root 'src/Xuji.Mosaic'
$modelSha='2c2524824d7d320c5619a0a73702a2e2186f619067c823d211e94f7cfe489cba'
$modelUrl='https://huggingface.co/deepghs/anime_censor_detection/resolve/0cf62fd6b28213b40ae0c0055f92e7ae6a96bdc2/censor_detect_v1.0_s/model.onnx'
$tools=Join-Path $root 'artifacts/tools/mosaic'
$cache=Join-Path $tools 'model.onnx'
$packages=Join-Path $tools 'packages'

# Use the same restored package versions and NuGet package folders as the build.
$assets=Get-Content -LiteralPath (Join-Path $project 'obj/project.assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$packageFolder=$assets.packageFolders.PSObject.Properties.Name | Where-Object {
    [IO.Path]::GetFullPath($_).TrimEnd('\','/') -eq [IO.Path]::GetFullPath($packages).TrimEnd('\','/')
} | Select-Object -First 1
if(!$packageFolder){throw "Restore Xuji.Mosaic with --packages `"$packages`" before publishing"}
function Find-MosaicDependency([string]$Id){
    $lib=@($assets.libraries.PSObject.Properties | Where-Object { $_.Name -like "$Id/*" })
    if($lib.Count -ne 1){throw "Expected one restored package for $Id"}
    $path=Join-Path $packageFolder $lib[0].Value.path
    if(!(Test-Path -LiteralPath $path -PathType Container)){throw "Missing restored package for $Id"}
    return $path
}

# Only create a fresh staging subdirectory. Do not overwrite a previous release.
$target=(New-Item -ItemType Directory -Path $Destination -ErrorAction Stop).FullName
$model=Join-Path $target 'model.onnx'
if(Test-Path -LiteralPath $cache -PathType Leaf){
    Copy-Item -LiteralPath $cache -Destination $model
}else{
    Invoke-WebRequest -UseBasicParsing -Uri $modelUrl -OutFile $model -TimeoutSec 300
}
if((Get-FileHash -LiteralPath $model -Algorithm SHA256).Hash -ne $modelSha){
    throw 'Unexpected anime detector model digest. Check the build cache and pinned revision.'
}
if(!(Test-Path -LiteralPath $cache)){[IO.File]::Copy($model,$cache,$false)}

# Copy only the x64 DirectML runtime, excluding debug layers and their symbols.
$flags=@('-c','Release','-r','win-x64','--self-contained','true','--no-restore',"-p:Version=$Version",
    "-p:RestorePackagesPath=$packages",
    '-p:Microsoft_AI_DirectML_SkipDebugLayerCopy=true','-p:Microsoft_AI_DirectML_SkipLibraryCopy=true')
dotnet publish (Join-Path $project 'Xuji.Mosaic.csproj') @flags -o $target
if($LASTEXITCODE -ne 0){throw 'Mosaic publish failed'}
Copy-Item -LiteralPath (Join-Path $project 'NOTICE.txt') -Destination $target
$notices=@{
    'Microsoft.AI.DirectML'=@('LICENSE.txt','LICENSE-CODE.txt','ThirdPartyNotices.txt')
    'Microsoft.ML.OnnxRuntime.DirectML'=@('LICENSE','ThirdPartyNotices.txt')
    'Microsoft.ML.OnnxRuntime.Managed'=@('LICENSE.txt','ThirdPartyNotices.txt')
    'System.Numerics.Tensors'=@('LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')
}
foreach($id in $notices.Keys){
    $package=Find-MosaicDependency $id
    $licenses=New-Item -ItemType Directory -Path (Join-Path $target "licenses/$id")
    foreach($file in $notices[$id]){
        Copy-Item -LiteralPath (Join-Path $package $file) -Destination $licenses.FullName
    }
    if($id -eq 'Microsoft.AI.DirectML'){
        Copy-Item -LiteralPath (Join-Path $package 'bin/x64-win/DirectML.dll') -Destination $target
    }
}
