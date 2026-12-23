# AnimeFlow 来源目录接入 · 0.54.6

## 修复内容

上游检查此前只将 16 份 AnimeFlow 规则写入 AnimeFlow 缓存，来源管理页仍只显示数据库预置的少数来源。本版读取最近一个完整快照并登记全部 16 项；与现有七色、AGE、girigiri 三项合并去重，因此来源顺序表能看到 17 个 AnimeFlow 项（另外含内置 xfdmnext）。来源名、上游版本、目录 API 标记和适配状态都在「多源追番 → 来源顺序」列出。

新登记而未适配的来源默认停用且下载授权关闭。同步只更新上游元数据，不覆盖现有搜索配置、用户顺序、停用状态或已有权限。没有适配器的 AnimeFlow 来源无法从按钮开启搜索或下载。读取来源列表时先校验快照摘要、规则文件摘要和文件大小；上游失败则仍使用上次完整缓存。

## 验证

- 定向回归：dotnet run --project tests/Xuji.Tests/Xuji.Tests.csproj -c Release -p:NuGetAudit=false -- --animeflow-directory-test，18 项通过。
- WPF 隔离窗口回归：dotnet run --project tests/Xuji.UiTests/Xuji.UiTests.csproj -c Release -p:NuGetAudit=false -- --animeflow-directory-ui %LOCALAPPDATA%/Xuji/Studio/AnimeFlowUpstream，10 项通过；实际 UI 的来源表和“操作来源”下拉都显示 17 个 AnimeFlow 来源。
- 桌面构建：dotnet build src/Xuji.Desktop/Xuji.Desktop.csproj -c Release -p:NuGetAudit=false，0 错误、0 警告。
- Studio 包：artifacts/Creator-0.54.6；Desktop 和 Worker 均 0.54.6，自包含文件及 Studio 种子校验通过。包内种子与 0.54.5 相同；来源同步在首次打开时读取本机缓存并迁移到该用户本地数据库。
- 启动入口：根目录的启动序集.lnk 与 AniCh 入口原指向 Creator-0.54.4，已备份到 artifacts/before-546/ 并切换到 Creator-0.54.6；没有启动应用或打开账号窗口。
- 代理关闭下的 16 源公开页面/线路分层探测见 evidence/animeflow-direct546-summary.md；完整媒体下载均 NOT RUN。

## 未完成

此项只修复上游完整目录在本机的显示与状态管理。已列出来源不代表其搜索、详情、线路或媒体下载可用。现有固定在线搜索/分集解析适配仍只有少数来源；其余规则需要逐项适配及网络核验。直连探测确认只有部分公开页面/线路可读，尚无任何 AnimeFlow 源在本轮通过完整媒体下载。

## 四件套

- MODIFIED：AnimeFlowUpstreamTracker.cs、SourceShelf.cs、MultiSourceWindow.cs、对应测试、根启动快捷方式和本记录；新增本地来源目录表，未改旧根、用户成片或真实线上数据。
- DIFF：之前只缓存上游 JSON、不写来源表；现在将缓存中的 16 项追加/合并进来源顺序表，并显示规则版本和适配状态。新条目为停用、无下载授权。
- VERIFICATION：evidence/test-546.txt（18 项核心定向回归）、evidence/ui-test-546.txt（10 项隔离 WPF 窗口回归）、evidence/build-546.txt（0 警告/错误）、evidence/package-546.txt（Studio 包校验）及 evidence/animeflow-direct546-summary.md（代理关闭的 16 源分层探测）。
- ROLLBACK：根快捷方式原件在 artifacts/before-546/，可复制回去恢复 0.54.4 入口；也可将入口指向 artifacts/Creator-0.54.5。来源表迁移保留原始行及权限，不删除既有来源/媒体。需要撤销目录迁移时，备份 offline.db 后删除 animeflow_source_directory 中对应记录及本次新增、仍为空且未使用的 AF… 来源行；不要清除快照或媒体目录。
