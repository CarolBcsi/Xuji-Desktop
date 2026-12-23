# 《恐怖收集者》第 11 集单集准备

仅供本机使用，固定到 Bangumi 613256，第一季第 11 集，合集 9426626。此工具不联网，不打开登录资料或正式库，不建集、不投稿。使用项目内 `MediaEngine.Render` 的短版 NVENC 配方，片尾为本机 `快速上传.mp4`，复制到隔离目录后核验 SHA-256。源文件和成片均不覆盖。

在项目目录按需运行，已完成的成片仅执行第二条复核命令。

```powershell
dotnet run -c Release --project tests/GapTrial558 --no-restore -- --render
dotnet run -c Release --project tests/GapTrial558 --no-restore -- --verify
dotnet run -c Release --project tests/GapTrial558 --no-restore -- --handoff $SnapshotPath
```

第三条仅接受本机只读快照工具生成的 `Xuji-AccountRead-*/snapshot.json`。读取 0.55.7 包的 CreatorAutoSnapshot 标题投影，按同一合集旧模板检查标题、历史占位、全目录、既有分集号。仅为目录核对临时模拟启用，输出项目始终禁用。若合集成员有变化，须重新盘点。

`local/evidence.json` 保留项目渲染器的原始证据，`local/handoff.json` 包含原片、成片和封面 SHA-256、候选封面路径、正片时间位置及禁用的排片草稿。未创建生产稿件、上传凭据、队列或新的生产绑定。封面从成片原节目边界之内随机抽样，使用已保存的候选图片与时间记录。字幕、广告、发布权和最终账号状态均需另行核对，不能凭本工具的文件验收推定。
