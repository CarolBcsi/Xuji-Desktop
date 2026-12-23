#requires -Version 7.2
param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version='0.31.0')
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try{
 $release="artifacts/setup-$Version"
 $line=@(Get-Content "evidence/install-verify-$Version.txt"|Where-Object {$_ -like 'PASS Administrative extraction exit 0 in *'})
 if($line.Count -ne 1){throw 'Verify the MSI before this test'}
 $folder=$line[0].Substring('PASS Administrative extraction exit 0 in '.Length)
 $payload=(Get-ChildItem -LiteralPath $folder -Recurse -File -Filter Xuji.Desktop.exe).Directory.FullName
 if(!$payload -or !(Get-Item -LiteralPath $payload).FullName.StartsWith((Resolve-Path 'artifacts').Path+'\msi-audit-')){throw 'Missing extracted desktop'}
 $job=Join-Path $PWD.Path ('artifacts/ui41/'+[Guid]::NewGuid().ToString('N'))
 $refs=Join-Path $job 'release'
 [void][IO.Directory]::CreateDirectory($refs)
 $manifest=Import-Csv -LiteralPath "$release/payload.csv"
 $files=@('Xuji.Core.dll','Xuji.Desktop.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.Wpf.dll','Microsoft.Web.WebView2.WinForms.dll','Microsoft.Data.Sqlite.dll','SQLitePCLRaw.core.dll','SQLitePCLRaw.provider.winsqlite3.dll')
 foreach($name in $files){
    $hash=($manifest|Where-Object Path -eq $name).SHA256
    if(!$hash -or $hash -ne (Get-FileHash -LiteralPath (Join-Path $payload $name)).Hash){throw "Payload hash mismatch: $name"}
    Copy-Item -LiteralPath (Join-Path $payload $name) -Destination $refs
 }
 $proj=Join-Path $job 'Xuji.UiTests.csproj'
 $meta=Get-Content -LiteralPath tests/Xuji.UiTests/Xuji.UiTests.csproj -Raw
 if([version]$Version -ge [version]'0.40.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);WEEK40</DefineConstants></PropertyGroup></Project>')
 }
 if([version]$Version -ge [version]'0.39.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);DESK39</DefineConstants></PropertyGroup></Project>')
 }
 if([version]$Version -ge [version]'0.38.0'){
    $meta=$meta.Replace('</Project>','<PropertyGroup><DefineConstants>$(DefineConstants);SWEEP38</DefineConstants></PropertyGroup></Project>')
    $sample=Get-Item -LiteralPath "$release/六源联搜"
    if($sample.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unexpected fixture directory'}
    $dir=New-Item -ItemType Directory -Path "$job/six"
    foreach($item in Get-ChildItem -LiteralPath $sample.FullName -File){
        if($item.Extension -notin '.html','.json'){continue}
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint -or
            (Get-FileHash -LiteralPath $item.FullName).Hash -cne (Get-FileHash -LiteralPath "docs/六源联搜/$($item.Name)").Hash){throw 'Invalid local metadata fixture'}
        Copy-Item -LiteralPath $item.FullName -Destination $dir.FullName
    }
 }
 $references=($files|ForEach-Object{'<Reference Include="'+[IO.Path]::GetFileNameWithoutExtension($_)+'"><HintPath>release/'+$_+'</HintPath></Reference>'}) -join ''
 $meta.Replace('<ProjectReference Include="../../src/Xuji.Desktop/Xuji.Desktop.csproj"/>',$references) |Set-Content -LiteralPath $proj -Encoding utf8
 Copy-Item -LiteralPath 'scripts/Ui41.cs' -Destination $job
 '<configuration><packageSources><clear/></packageSources></configuration>' | Set-Content -LiteralPath "$job/NuGet.Config"
 dotnet build $proj -c Release -p:NuGetAudit=false
 if($LASTEXITCODE){throw 'Isolated UI harness build failed'}
 $bin=Join-Path $job 'bin/Release/net10.0-windows'
 $loader='WebView2Loader.dll'
 if(($manifest|Where-Object Path -eq $loader).SHA256 -ne (Get-FileHash (Join-Path $payload $loader)).Hash){throw 'WebView2 loader mismatch'}
 Copy-Item -LiteralPath (Join-Path $payload $loader) -Destination $bin
 foreach($name in $files){if((Get-FileHash (Join-Path $bin $name)).Hash -ne (Get-FileHash (Join-Path $refs $name)).Hash){throw 'Test binaries must match package'}}
 $source=Join-Path $job '受控 样片'
 [void][IO.Directory]::CreateDirectory($source)
 foreach($name in '灯塔 第05集 (1).mp4','灯塔 第五话.mp4','桥北 第六话 预告.mp4','桥北 第三话.mp4','桥北 第四话.mp4','轻舟 第01集 IQ.mp4','轻舟 第1话 iq (1).mp4','轻舟 第一话 cr.mp4'){
    $file=Get-Item -LiteralPath "$release/素材演练/$name"
    if($file.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Fixture must not be linked'}
    Copy-Item -LiteralPath $file.FullName -Destination $source
 }
 $log="evidence/ui41-$Version.txt"
 & (Join-Path $bin 'Xuji.UiTests.exe') $Version $job *> $log
 Get-Content $log
 if($LASTEXITCODE){throw 'Desktop workflow incomplete'}
}finally{Pop-Location}
