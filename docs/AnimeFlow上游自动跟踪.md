# AnimeFlow 上游自动跟踪

## 行为

来源窗口打开时检查一次；随后在窗口保持打开期间每 12 小时检查。也可点「检查 AnimeFlow 上游更新」立即同步。检查目标固定为 `openAnimeFlow/animeFlow-assets` 的公开 `main/plugins/index.json` 和索引列出的 JSON 规则。它会抓取每条来源的完整规则，因此线路名称、线路列表与集链接选择规则都进入本地快照。

同步器只访问固定的 `raw.githubusercontent.com` HTTPS 主机，拒绝重定向、路径越界、重复名称/文件名、无效 JSON、目录与规则版本不一致及超限文件。整个索引和所有规则读完并校验后，才生成内容哈希快照并原子更新 `latest.json`。网络中断或任一规则异常时，先前完整快照仍为当前版本。旧快照保留，可用快照 ID 回查。

上游插件是数据文件，当前同步器只缓存与显示变化，不执行远端代码，不把上游新规则自动替换已验证的在线搜索/下载适配器。原因是多个插件包含不同的搜索和播放线路协议，自动应用未经适配的规则会造成错误来源或无法验证的下载。规则兼容后还要单独接入来源优先级、播放线路和获准的媒体接收流程。

## 本次实施

- `src/Xuji.Core/AnimeFlowUpstreamTracker.cs`：固定地址的目录和规则同步、校验、差异比较、不可变快照与原子指针。
- `src/Xuji.Desktop/MultiSourceWindow.cs`：来源管理页按钮；窗口打开时检查，活动期间 12 小时轮询；显示变更来源和快照 ID。
- `tests/Xuji.Tests/AnimeFlowUpstreamTests.cs`：首次同步、重复同步、线路/版本变化、失败保留当前快照、路径穿越和重定向拒绝。
- `tests/Xuji.Tests/Program.cs`：核心回归入口与一次性公开上游同步检查命令。

## 实际核对

2026-12-18 对上游执行只读同步：索引中的 16 份规则文件全部读取并校验，生成快照 `E90DE297A55556AB227E975F9DCB8D90EA0B634AADE7B9119682F16D3F47CF7F`。包括七色动漫、girigiri愛動漫、萌道动漫、动漫KIKU、动漫巴士、橘子动漫、mutefun、AGE动漫、MX动漫、嘀嗒影视、路慢慢动漫、月之祠、akianime、花子动漫、动漫共和国和 Fantuan。该结果只证明上游规则成功缓存，不代表 16 个站点的搜索、线路、播放或下载已通过。

`dotnet run --project tests/Xuji.Tests/Xuji.Tests.csproj -c Release -p:NuGetAudit=false`：核心回归退出码 0；本新增同步器夹具覆盖通过。

`dotnet build src/Xuji.Desktop/Xuji.Desktop.csproj -c Release -p:NuGetAudit=false`：3 个项目、0 错误、0 警告。随后打包 `artifacts/Creator-0.54.5`；打包前后 Studio 种子校验通过，Desktop 与 Worker 均为 0.54.5，自包含运行时和启动快捷方式齐全。仅生成独立包，没有替换根目录的启动入口。

## 后续未完成

16 个上游插件规则尚未全部转换成本机在线来源；现有 AnimeFlow 活动适配器仍限于旧登记的七色、AGE、girigiri 与 xfdmnext 等实现。需按源逐项适配搜索结果、详情、每条播放线路、语言/版本和接收协议，并在许可范围内分别验收。此次没有下载媒体、登录账号、越过站点验证或访问线上投稿业务。
