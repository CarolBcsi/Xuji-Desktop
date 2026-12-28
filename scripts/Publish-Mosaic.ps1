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

# Keep model weights and the runtime on the media/tool drive.
$extras=@(
    @("640m.onnx","https://api.github.com/repos/notAI-tech/NudeNet/releases/assets/176832019","04FE3D77980780C1F8297DC6D7F942FD5B3ABE6942A188F742A85241E4F634EB"),
    @("NudeNet-LICENSE.txt","https://raw.githubusercontent.com/notAI-tech/NudeNet/v3/LICENSE","8486A10C4393CEE1C25392769DDD3B2D6C242D6EC7928E1414EFFF7DFB2F07EF")
)
foreach($extra in $extras){
    $from=Join-Path $tools $extra[0]
    $to=Join-Path $target $extra[0]
    if(Test-Path -LiteralPath $from){Copy-Item -LiteralPath $from -Destination $to}
    else{Invoke-WebRequest -UseBasicParsing -Headers @{Accept='application/octet-stream'} -Uri $extra[1] -OutFile $to -TimeoutSec 300}
    if((Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -ne $extra[2]){throw "Unexpected digest for $($extra[0])"}
    if(!(Test-Path -LiteralPath $from)){[IO.File]::Copy($to,$from,$false)}
}

# Review models have their own cache. The checked-in pins are authoritative,
# even on a clean build without the optional local download receipts.
if([version]$Version -ge [version]'0.56.48'){
    $reviewCache=Join-Path $tools 'review'
    if(!(Test-Path -LiteralPath $reviewCache)){
        New-Item -ItemType Directory -Path $reviewCache | Out-Null
    }
    $reviewModels=@(
        @{
            Name='face_v14s.onnx'; Bytes=44583229
            Url='https://huggingface.co/deepghs/anime_face_detection/resolve/784dc4c0bb692351ddcdbe6131a050b17d3025d5/face_detect_v1.4_s/model.onnx'
            Sha256='403b5bc93b6ff789b7d183418df4a1364049bac00c24acd927604a7ff6891483'
        }
        @{
            Name='review_v010s.onnx'; Bytes=44586353
            Url='https://huggingface.co/deepghs/anime_censor_detection/resolve/0cf62fd6b28213b40ae0c0055f92e7ae6a96bdc2/censor_detect_v0.10_s/model.onnx'
            Sha256='e9acfbfe4dd888d64d1b2b35a7acddbc0a84ede9800cae48ac7dfb1758943e7a'
        }
    )
    foreach($asset in $reviewModels){
        $from=Join-Path $reviewCache $asset.Name
        $to=Join-Path $target $asset.Name
        if(Test-Path -LiteralPath "$from.json"){
            $receipt=Get-Content -LiteralPath "$from.json" -Raw -Encoding UTF8 | ConvertFrom-Json
            $page=$asset.Url.Replace('/resolve/','/tree/').Replace('/model.onnx','')
            if($receipt.url -cne $page -or $receipt.sha256 -ne $asset.Sha256 -or $receipt.size -ne $asset.Bytes){
                throw "Unexpected source metadata for $($asset.Name)"
            }
        }
        if(Test-Path -LiteralPath $from -PathType Leaf){
            Copy-Item -LiteralPath $from -Destination $to
        }else{
            Invoke-WebRequest -UseBasicParsing -Uri $asset.Url -OutFile $to -TimeoutSec 300
        }
        if((Get-Item -LiteralPath $to).Length -ne $asset.Bytes -or
           (Get-FileHash -LiteralPath $to -Algorithm SHA256).Hash -ne $asset.Sha256){
            throw "Unexpected review model size or digest for $($asset.Name)"
        }
        if(!(Test-Path -LiteralPath $from)){[IO.File]::Copy($to,$from,$false)}
    }
}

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
