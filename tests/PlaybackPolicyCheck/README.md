# 播放线路黑名单回归

在序集桌面版目录运行以下命令。

```powershell
dotnet run -c Release --project tests/PlaybackPolicyCheck
dotnet run -c Release --project tests/PlaybackPolicyCheck -- --manual
dotnet run -c Release --project tests/PlaybackPolicyCheck -- --public
```

默认 40 项在新建临时库中执行。加载随包来源目录，使用合成星港搜索页、分集快照和模拟详情。检查联搜、缓存、重映射、逐集解析、手动保存与接收、直接媒体入口、运行时禁止改规则、旧窗口冲突、规则读回。备用线路使用反射调用生产方法 ResolveBoundPage 读取实际候选，不请求播放页。模拟详情和公开详情均不解析脚本、不启动播放器、不下载媒体。

加 --public 后仅对 https://www.880nnn.com/detail/{作品编号}/ 发起三个 GET，不附带登录信息，不跟随重定向。在隔离目录中暂时移除规则以解析原目录，恢复规则再比较所有分组、集号及原 href。2026-12-20 结果见 [public.log](public.log)，末行已去除临时目录绝对路径。三页合计排除高清 25 个分集链接，保留其他线路 71 个。

这些结果只验证目录和请求前的策略。未运行 WebView 真实播放、页面跳转、媒体接收、视频质量或出片验证，未改动正式配置、账号或数据库。

加 --manual 在上述离线检查后追加 11 项，详见 [manual.log](manual.log)。使用隔离临时目录下两个 Store 连接和模拟 HTTP，在返回 HLS 清单时修改下载权限、来源授权或真实分集映射，确认停止于首个分片之前。另测未标字幕线路能进入单独保存的传输入口，不能进入自动拼接。两个工具文件均为空占位文件，未启动外部程序。此轮 51 项均未联网，日志末行已移除临时目录绝对路径。
