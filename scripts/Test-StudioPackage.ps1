param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference='Stop'
$folder=(Resolve-Path -LiteralPath $Package).Path
$core=Join-Path $folder 'Xuji.Core.dll'
$meta=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($core)).CustomAttributes |
    Where-Object { $_.AttributeType.Name -eq 'AssemblyMetadataAttribute' -and $_.ConstructorArguments[0].Value -eq 'XujiStudioSeedSha' }
if(!$meta){throw 'Missing XujiStudioSeedSha: this build selects OfflinePreview, not Studio.'}
$seed=(Get-FileHash -LiteralPath (Join-Path $folder 'initial.db')).Hash
if($seed -cne $meta.ConstructorArguments[1].Value){throw 'Studio seed digest mismatch'}
if((Get-FileHash $core).Hash -ne (Get-FileHash (Join-Path $folder 'worker/Xuji.Core.dll')).Hash){throw 'Desktop and Worker use different Core builds'}
$version=[Diagnostics.FileVersionInfo]::GetVersionInfo($core).ProductVersion
foreach($file in 'Xuji.Desktop.exe','Xuji.Desktop.dll','worker/Xuji.Worker.exe','worker/Xuji.Worker.dll'){
    if([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $folder $file)).ProductVersion -ne $version){throw "Wrong version of $file"}
}
foreach($file in 'creator-titles.json','tracking-report.json','LICENSE-QRCoder.txt','coreclr.dll','worker/coreclr.dll'){
    if(!(Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)){throw "Missing $file"}
}
# ProductVersion may include the SDK's source revision after the version.
$releaseVersion=[version](($version -split '[+-]',2)[0])
if($releaseVersion -ge [version]'0.56.38'){
    $mosaic=Join-Path $folder 'tools/mosaic'
    $required=@(
        'Xuji.Mosaic.exe','Xuji.Mosaic.dll','Xuji.Mosaic.deps.json','Xuji.Mosaic.runtimeconfig.json',
        'coreclr.dll','hostfxr.dll','hostpolicy.dll','DirectML.dll','onnxruntime.dll','Microsoft.ML.OnnxRuntime.dll',
        'model.onnx','NOTICE.txt',
        'licenses/Microsoft.AI.DirectML/LICENSE.txt','licenses/Microsoft.AI.DirectML/LICENSE-CODE.txt',
        'licenses/Microsoft.AI.DirectML/ThirdPartyNotices.txt',
        'licenses/Microsoft.ML.OnnxRuntime.DirectML/LICENSE','licenses/Microsoft.ML.OnnxRuntime.DirectML/ThirdPartyNotices.txt',
        'licenses/Microsoft.ML.OnnxRuntime.Managed/LICENSE.txt','licenses/Microsoft.ML.OnnxRuntime.Managed/ThirdPartyNotices.txt',
        'licenses/System.Numerics.Tensors/LICENSE.TXT','licenses/System.Numerics.Tensors/THIRD-PARTY-NOTICES.TXT'
    )
    foreach($file in $required){
        $path=Join-Path $mosaic $file
        if(!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0){
            throw "Missing or empty tools/mosaic/$file"
        }
    }
    foreach($file in 'Xuji.Mosaic.exe','Xuji.Mosaic.dll'){
        if([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $mosaic $file)).ProductVersion -ne $version){
            throw "Wrong version of tools/mosaic/$file"
        }
    }
    $modelSha='2c2524824d7d320c5619a0a73702a2e2186f619067c823d211e94f7cfe489cba'
    if((Get-FileHash -LiteralPath (Join-Path $mosaic 'model.onnx') -Algorithm SHA256).Hash -ne $modelSha){
        throw 'Mosaic model digest mismatch'
    }
    if($releaseVersion -ge [version]'0.56.39'){
        $secondary=Join-Path $mosaic '640m.onnx'
        $license=Join-Path $mosaic 'NudeNet-LICENSE.txt'
        if((Get-FileHash -LiteralPath $secondary -Algorithm SHA256).Hash -ne '04FE3D77980780C1F8297DC6D7F942FD5B3ABE6942A188F742A85241E4F634EB' -or
           (Get-FileHash -LiteralPath $license -Algorithm SHA256).Hash -ne '8486A10C4393CEE1C25392769DDD3B2D6C242D6EC7928E1414EFFF7DFB2F07EF'){
            throw 'Secondary detector or license digest mismatch'
        }
        "PASS secondary detector and license verified"
    }
    if($releaseVersion -ge [version]'0.56.48'){
        $notice=Get-Content -LiteralPath (Join-Path $mosaic 'NOTICE.txt') -Raw -Encoding UTF8
        $reviewModels=@(
            @{
                Name='face_v14s.onnx'; Bytes=44583229
                Source='https://huggingface.co/deepghs/anime_face_detection/tree/784dc4c0bb692351ddcdbe6131a050b17d3025d5/face_detect_v1.4_s'
                Sha256='403b5bc93b6ff789b7d183418df4a1364049bac00c24acd927604a7ff6891483'
            }
            @{
                Name='review_v010s.onnx'; Bytes=44586353
                Source='https://huggingface.co/deepghs/anime_censor_detection/tree/0cf62fd6b28213b40ae0c0055f92e7ae6a96bdc2/censor_detect_v0.10_s'
                Sha256='e9acfbfe4dd888d64d1b2b35a7acddbc0a84ede9800cae48ac7dfb1758943e7a'
            }
        )
        foreach($asset in $reviewModels){
            $path=Join-Path $mosaic $asset.Name
            if(!(Test-Path -LiteralPath $path -PathType Leaf) -or
               ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
               (Get-Item -LiteralPath $path).Length -ne $asset.Bytes -or
               (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $asset.Sha256){
                throw "Missing or invalid tools/mosaic/$($asset.Name)"
            }
            foreach($entry in $asset.Name,$asset.Source,$asset.Sha256,'MIT License','Copyright (c) DeepGHS and contributors'){
                if(!$notice.Contains($entry)){throw "Missing source or license for $($asset.Name) in tools/mosaic/NOTICE.txt"}
            }
        }
        "PASS both pinned review models and DeepGHS notices verified"
    }
    "PASS Mosaic $version runtime, licenses and pinned model verified"
}
"PASS Studio seed verified, Desktop and Worker $version match, self-contained runtimes and resources present"
