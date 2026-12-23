# 旧稿回执只读对照

运行目录为序集桌面版。所有生成命令都要求新文件名，避免覆盖现存报告。

```powershell
dotnet run -c Release --project tests/LegacyReceiptCheck
dotnet run -c Release --project tests/LegacyReceiptCheck -- --project ../工具/01-B站投稿流水线/pipeline_state.json $newProjection
dotnet run -c Release --project tests/LegacyReceiptCheck -- --compare $newProjection $report $database .. $newReport
dotnet run -c Release --project tests/SeasonFlowUiCheck -- --legacy $report $seed $newProjection
```

* 投影仅纳入状态为 submitted、回执 accepted、返回码为零、内外稿件编号一致的记录。投影保留 AID、BVID、标题、番名、集号、合集号、可选番库标识与成片名后缀。后缀为空字符串代表标题同名成片，缺失代表旧流水线没有记载原成片路径。未记录账号登录数据、文件路径、源地址或文件指纹。
* 完整目录按编号和标题精确比对。原合集存在、成员唯一、番库可独占对应、番名与季号及题名集号一致才显示归属一致。同名候选仍需检查节目内容、字幕、长度、片尾和授权，不写回数据库、不补档、不投稿。
* WPF 通过已同步目录和 db.Shows() 读取，对照操作不与平台通信。命令行对照用 SQLite 只读连接。WPF 测试通过副本打开初始库，检查当前 456 条验收报告的筛选与清空。
* 从序集目录向上定位下载、素材及番剧_拼接。下载及素材查两级子目录，涵盖 .待移出_已上传B站 及其番剧子目录。仅检索有完整番名与明确集号、大于 1 MiB 的常规 MP4 和 MKV，跳过临时片段和链接。单条文件名证据不能证实无片尾。

## 本轮实测

456 条已同步稿件中，有 212 条精确匹配 225 条旧回执，其中 160 条同时通过归属检查。13 条旧编号未在当前目录找到。其余精确匹配中 51 条番名或季别尚待核实，1 条缺少旧合集号。

21 条公开限流稿件中 20 条匹配旧回执，13 条同时通过归属检查。下载目录内找到 6 份对应原片候选，均为 1080p、H.264 和 AAC，时长约 23 分 40 秒或 25 分 03 秒。旧成片不可等同于原片。未主动变更实际账号、旧脚本或真实数据。
