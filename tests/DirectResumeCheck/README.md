# 直连 MP4 断流隔离验收

从序集桌面版目录运行，使用本地工具和已有媒体。

```powershell
$reference = (Get-ChildItem artifacts/source-check-20261219-161724 -Filter *.mp4 | Select-Object -First 1).FullName
dotnet run -c Release --project tests/DirectResumeCheck -- (Get-Command ffmpeg).Source $reference artifacts/Chain519/sample.mp4
```

- 证据源为 `artifacts/source-check-20261219-161724/原站 FSDM.log`。番薯线路 2 在传输中出现 ResponseEnded，缺少至少 314341920 字节。原日志未记录 Accept-Ranges 与 ETag，无法据此确定其线上服务器是否允许续传。
- 所有请求都交给内存模拟服务。以只读方式打开历史线路 3 原件，在第 23,123,456 字节模拟 ResponseEnded，随后在第 333,333,333 字节模拟提前 EOF。检查最终地址、Range、If-Range 与匿名请求条件，验证 426,577,527 字节全部一致、媒体工具通过并且再次请求复用已有成品。
- 小型样本用于服务器不支持续传、弱标识或完整 200 回应时的从头接收。另测错误状态、校验页、重定向、版本及区间错位、重复头、超限、连续中断、取消和撤权。拒收场景要求无成品、回执或临时片段。测试目录由运行时打印。
- 本地运行 39 项通过。未连接任何真实媒体服务，未测试线路 2 线上可用性。续传仅在当前下载期间生效，不跨重启，不记录临时媒体地址。
