# TS 分片边界回归

从序集桌面版目录运行。输入目录由离线模拟处理器读取，原文件只读，输出目录必须是新路径。

```powershell
$ff = (Get-Command ffmpeg).Source
$target = Join-Path 'artifacts/workflows-055' ('packet-replay-' + [guid]::NewGuid().ToString('N'))
dotnet run --project tests/HlsPacketCheck -c Release -- $ff artifacts/workflows-055/screen558-media $target
dotnet run --project tests/HlsTimelineCheck -c Release -- $ff artifacts/xfdm-retry-20261219-171857 xfdm 142 1420
dotnet run --project tests/HlsTimelineCheck -c Release -- $ff artifacts/source-check-20261219-162730/akianime akianime 355 1420
```

710 个已收齐的 2 秒分片共 344,640,660 字节。原始拼接报错见 `evidence/flow-055/ff-710.log`。各分片内部没有发现在用 PID 的计数中断或传输错误位。零基第 10、89、150、509、570 片开头，分别有 1、5、5、5、5 个 PID 的计数与上一片不连续。视频 DTS 在这些边界仍每帧递增 3,600 个 90 kHz 时钟单位。

产品读取完整分片并核验摘要后，检查同步字、传输错误、适配字段、片内计数、各新单元边界及视频解码时钟。确认属于边界计数重启时，临时拼接列表在该处分片之前放入无负载的适配字段包，标记 discontinuity_indicator。它不重写原始分片、音视频内容或时间戳。对无法核实的跳变拒收，FFmpeg 仍启用 -xerror。未声明时间连续的列表不使用这种封装方式。

测试程序通过产品 DownloadCore 用内存请求回放离线分片，校验输出为 1920 × 1080、有音轨且时长误差不超过 0.30 秒，并复查成品缓存。随后独立注入同步字错误、片内计数丢失、传输错误位、非独立单元、DTS 跳变、适配字段越界和末帧截断标记。封装成功不代表字幕、广告或内容合规已确认。
