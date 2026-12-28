# 单集打码与分 P 恢复

适用于 0.56.38 起的 Windows x64 工作台。入口在「审核与修订 → 停投与恢复」。

## 单集怎样回到队列

1. 整部分 P 仍开启且全流程有授权时，确认需要换素材的涉色情单集先独立停投。程序按集排队，逐帧扫描整集，保留原片。其他集的下载、出片、传输和回查照常运行。本人目录与原有分段回执须一致。
2. 选中对应记录，用「一键打码」生成副本，已有结果时点「复核打码副本」。后台一次处理一集。可以取消，保留停投。未检出时不生成可替换的成片，仍可自行换片。
3. 请检查整集，特别是平台反馈的分段与时间点。模型可能漏检或遮错区域。界面给出的时间范围来自本地检测，只列出前 12 段。发现遗漏时保留停投，在本地修正后重新核对。
4. 已确认完整遮挡并且原分 P 方案仍获当前全流程授权时，点「备份换片并恢复分 P」。程序重新核对原片、预览副本、账号、回执及目录，备份原片，换片后按原切段方案交给队列。不会改变其他集的投递设置。
5. 在全流程关闭时也能生成副本。点「备份并替换原片」后，核对换源和分 P 设置，再确认「换源恢复」。已有分 P 的稿件优先保持原分段数量和顺序。
6. 提交前查询本人原稿。退回和锁定都要看实际编辑权。当原稿可换源且分段均已核实，优先保留原稿编号并更换全部分段。只有确认不能编辑且允许重新投稿，或经独立核实原稿已删除，才按对应路径核对新投条件。编辑结果不明、分段编号不符、版权限制或在审时继续待核。审核结果由平台决定。

## 文件和设备

- 程序目录下的 tools/mosaic 自带运行库和 [DeepGHS 动漫区域检测模型](https://huggingface.co/deepghs/anime_censor_detection)。DirectML 初始化不可用时尝试 CPU。识别过程不需要上传视频。说明和授权见随附 NOTICE.txt 与 licenses。
- 副本、核对索引和原片备份位于出片目录的 .序集工作区/单集打码。重启后会重新核对同一回执和文件指纹。有原片备份的文件夹请保留。确认换源时需要额外磁盘空间存放原片备份和临时替换文件。
- 支持有可靠时长、无旋转的单视频单音轨 MP4，原片还须满足既有的投稿画质要求。分段授权、手动暂停、平台验证或日限均沿用工作台规则。

## 构建和隔离验收

编译时将工具和包缓存放在工程所在的非系统盘。先按主程序流程准备 Desktop、Worker 和 Core 的还原文件，再准备打码组件。固定模型版本、摘要和原始地址见 scripts/Publish-Mosaic.ps1。发布脚本只在本地缓存缺失时取模型，桌面应用不在运行时下载模型。

~~~powershell
$tools = Join-Path (Get-Location) 'artifacts/tools/mosaic'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $tools 'http'
$env:NUGET_SCRATCH = Join-Path $tools 'scratch'
$env:TEMP = $env:TMP = (New-Item -ItemType Directory -Path (Join-Path $tools 'temp') -Force).FullName
dotnet restore src/Xuji.Mosaic -r win-x64 --locked-mode
dotnet restore tests/Xuji.MosaicCheck -r win-x64 --no-dependencies --locked-mode
~~~

用 scripts/Publish-Studio.ps1 创建全新包，scripts/Test-StudioPackage.ps1 校验模型和运行库。隔离测试需把该包的 tools/mosaic 目录原样复制到 Xuji.MosaicCheck.exe 同级 tools 下，传入 FFmpeg 绝对路径和非系统盘临时目录。测试仅使用合成图案。真实模型用于空检和取消，脚本给定区域用于测量画面变化与时序。两者都不代表真实内容的检出率。

在 E 盘隔离临时目录中运行 NativePartRecoveryCheck 的 --series-source 检查旧稿、锁定、换源及原分段回读。CreatorNetworkCheck 的 --layout 和 --posting-holds 检查界面与核对门禁。不得使用真实账号做模拟重发。
