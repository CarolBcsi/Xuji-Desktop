# 手动保存与接收隔离验收

在序集桌面版目录执行。最后一个参数需为 C 盘以外、不含旧系统或私有备份标志的本地固定磁盘目录。程序会在该位置新建随机子目录，并将 RuntimePaths.TestDirectory 指向其中的 Data。

```powershell
$tail = (Get-ChildItem artifacts/FreshCheck51 -Recurse -Filter tail.mp4 | Select-Object -First 1).FullName
dotnet run -c Release --project tests/ManualMediaPathsCheck -- (Get-Command ffmpeg).Source artifacts/Chain519/sample.mp4 $tail 'E:\Snow Output\.xuji-manual-media-test'
```

模拟 FSDM 及 AniCh 的正常媒体响应，接收本机 7 秒正片，使用隔离历史记录指向本地测试片尾。调用正式归档、出片、媒体核验与回执代码。测试通过后保留隔离目录。夹具会故意改动隔离副本的首字节，以验证下次接收能拒绝摘要不符的文件。不会改动输入原件。

22 项检查覆盖本地番名、默认路径、显式另存、缓存、真实出片、回执防重、历史回执、同名 MP4/MKV、切线、撤权、传输中目录变化，以及工作区内的临时视频清理。对应的授权回归可单独运行 `tests/AniChPolicyCheck` 和 `tests/PlaybackPolicyCheck --manual`。未访问外网、登录账号或真实媒体库。
