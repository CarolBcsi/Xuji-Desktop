# MCP 全功能覆盖矩阵

本矩阵以 `src/Xuji.Desktop/Workspace.cs:15-54` 的 39 个 `MenuPages` 入口为基准，以当前代码中的真实 UI/业务类为入口。

## 结论：控件树不能替代业务 operation

可以增加一个受限的 WPF 控件树能力，用于读取页面、聚焦控件、打开导航页和操作无副作用的本地控件；它不能作为“所有功能”的唯一 MCP 入口。原因是：

- WPF 控件树看不到 `WebView2` 内部页面的稳定业务语义，也不能可靠确认登录账号、稿件身份、回执状态或平台返回结果。
- 许多操作是异步工作流，不是一次点击：投稿、审核回查、补档、重试、合集核序、删除和替换都需要业务校验、幂等键、状态回读和超时恢复。
- 危险写操作必须继续走现有的原生确认、账号核对、素材/稿件身份核对、权限检查和定点回读；通用控件点击会绕过或误触这些门槛。
- 因此应采用“**类型化 MCP operation 调用同一业务方法** + **受限 UI bridge 只负责导航/无副作用控件**”的双层结构。`desktop_control` 不应扩成任意命令执行器。

UI bridge 允许的最小范围：`ui.pages`（列出页面/当前页）、`ui.navigate`（按已知 Key 导航）、`ui.snapshot`（脱敏可见控件树）、`ui.focus`（按稳定 AutomationId 聚焦）。不允许用它替代远端写操作。

## 现有 MCP 基线

2026-12-23 核对 `CreatorControlProtocol` 与 `CreatorMcpServer`：源码和新生成的 0.55.63 隔离包已注册并暴露相同的 32 个独立、严格 schema 的业务 operation。该数字表示协议白名单和直接工具合约的数量，不是页面或业务验收数量。本轮新增桌面生命周期、导航/偏好和合集成员等 operation。0.55.62 旧包仍保留旧白名单，不能用旧包 smoke 结果代表当前源码。

- 来源与线路：`list_sources`、`set_source_download`、`set_source_enabled`、`move_source`、`pin_source`、`list_blocked_lines`、`replace_blocked_lines`。
- 渲染设置：`get_render_preferences`、`set_render_preferences`、`get_auto_tail_recipes`、`set_auto_tail_recipes`。
- Bangumi 名单：`list_watchlist`、`set_watch_permission`。
- 本机渲染任务：`list_render_tasks`、`cancel_render_task`、`retry_render_task`。
- 媒体路径：`get_media_paths`、`set_media_paths`，读取与保存下载/出片目录；写入复用原生停止状态和版本校验，拒绝 C 盘、链接及相同/互相包含的目录，保存后精确回读。读取会有意返回用户配置的完整本机路径；不代表编码器检测、缓存清理或已有素材迁移已覆盖。
- 投稿账号只读核验：`get_creator_account`、`list_creator_collections`、`list_creator_receipts`。账号与目录数据来自当前桌面内存和本机回执库；未同步或过期时会显式标记，不表示账号没有内容。
- 合集成员只读：`list_creator_collection_members` 分页返回最近一次目录中的原始成员顺序、集号身份/冲突、重复集与成员 ID、新旧和完整度。它不联网刷新或写账号，不会把过期/不完整观察标记为当前顺序已核准，也不执行排序、补入或重复项选择。
- 未绑定候选读取：`list_unbound_creator_seasons` 分页读取本地追踪、已关联 Bangumi 且未绑定创作者合集的候选，并返回 `candidate_version`；工作台分发已接入，候选分页/版本及拒绝边界已通过隔离专项，宿主实际加载和真实工作台仍待验收。
- 合集原生管理：`manage_creator_season` 支持 `add`、`dissolve`、`release`，需要最新合集目录版本、本人账号和完整目录，沿用应用确认流程并定点回读。
- 合集创建：`create_creator_season` 接收候选列表的 `candidate_version`、`show_id` 和 `subject_id`，仅面向一个本地追踪、已关联 Bangumi 且未绑定合集的候选，源码接入原生预览与明确确认后回读。分发和拒绝边界已有隔离证据；真实预览、确认、创建成功及回读仍未验收。它不等于任意合集创建、重建、成员批量编辑、排序或重复集处理。

本轮分发缺口已有源码修复：`CreatorWorkspaceCommands.HandleMcpControlAsync` 已接入 `HandleMcpSeasonCreationControlAsync`，路径和合集成员处理器也在同一分发链中。创建初版专项 29 项、退出码 0；后续 `evidence/acceptance-05562-season-creation.log` 为 56/56、退出码 0，主任务已确认，覆盖实际 `HandleCommandAsync` 分发、候选分页/版本、账号/目录/运行状态和参数拒绝、隔离 WPF 封面/简介预览、预览完成后及加载期间取消、设置变更导致预览失效及持久待核防重试，平台请求与写入为零。独立 `SeasonFlowCheck` 退出码 0，模拟原生封面上传、创建/回读/绑定及成员/核序，日志 `evidence/acceptance-05562-season-flow.log`；它不是 MCP 确认成功链。真实平台明确确认、创建成功及目标回读仍未验收，不能把 25 项注册数解释成 25 项业务已验收。

`desktop_control` 仍是兼容入口，上述 operation 会走同一受控协议和工作台分发；账号与合集只读工具仍只读，合集管理通过原生确认，不代表 39 个页面全部可操控。

`desktop_control` 当前只允许上述 25 个来源/黑名单/渲染设置/片尾配方/追番权限/本机渲染任务/媒体路径/账号目录与成员读取/未绑定候选/合集管理与创建 operation。各直接工具使用独立 schema；不得将未覆盖页面伪装成通用命令或任意控件点击。

`desktop_operation_status` 只查询本 MCP 进程内的原生确认任务；`manage_creator_season` 与 `create_creator_season` 的直接工具和兼容入口都以任务 ID 快速返回，避免 UI 确认阻塞 stdio 读取循环，并对相同请求做任务去重。服务重启后任务状态不保留；未知或结果不明时必须先回查桌面状态，不能盲目重发。

`start_full_workflow` / `stop_full_workflow` 是此前已存在的工具，与 25 项 native operation 分开计数。`desktop_capabilities.workflowTools` 单独声明 `workflow_status`、启动和停止。本轮新增的冷工作台启动路由及 `workflow.startRequest` 观测只说明启动意图/等待原因，仍沿用原生账号、目录、权限、素材及确认门槛，不扩大投稿授权。

当前安装会话的 `xuji_monitor` 只有七项：`workflow_status`、`recent_events`、`queue_snapshot`、`set_priority`、`move_queue_item`、`park_queue_item`、`restore_queue_item`。较丰富的当前源码不表示宿主已加载这些能力；本轮未重新测得旧 `Transport closed` 故障。旧进程、版本、工具发现数量及连接状态只作对应时间的历史证据。

成员读取有两项已复现未解决缺陷：旧回执的 BV/标题未与当前稿件精确匹配，可能把未知集号升级为已识别并误报升序；同 UID 的无关回执若有损坏日期，`FormatException` 会逃逸成员命令。`evidence/agent-mcp-edge-review.md` 与对应 25 项审查日志记录了复现和手工 guard 检查，退出码 0 不表示缺陷已修复。因此上述成员能力仍是部分实现，其身份/核序结果在修复回归前不能作为验收依据。

本轮共享完整 `CreatorNetworkCheck` **468/468、退出码 0** 已由主任务确认，日志 `evidence/acceptance-05562-creator-network-current.log`；它早于随后增加的 `TestSeasonCover` 测试封面入口及弹窗测试，后续变更不能直接沿用此完整结果。此前 391 项日志为历史阶段。路径/成员专项 26/26，保留专项及正式项目重跑均 22/22，既有队列回查 13/13，退出码均为 0，见当前完整日志和 `evidence/agent-retention-review.md`、`evidence/agent-retention-fix-result.md`。创建专项初版 29 项、后续预览/取消日志 56 项，验证边界见上文。启动专项 15/15、队列/观测 57/57 及 WPF 中断/GPU 集成的具体范围见 `evidence/agent-startup-result.md`、`evidence/agent-flow-result.md`。这些是隔离测试；WPF 使用模拟 HTTP 平台和真实本地 GPU 处理，未证明真实账号上传、确认框或合集接口兼容。0.55.62 隔离包已生成，`evidence/acceptance-05562-publish.log` 记录 Desktop/Worker 一致及 Studio 包校验通过；`evidence/acceptance-05562-mcp-old-desktop.log` 显示新版 MCP 可读取在线旧协议桌面，但 `identity=null`，桌面版本及新版加载未验证。本轮没有真实平台投稿、删除或合集写入证据。此前 `NativeCreator.Transfer` 的原始停顿原因仍未知，不能从上述新诊断或模拟结果猜测原始 HTTP 故障。

状态标记：

- **已覆盖**：已有 MCP 工具能直接完成该入口的主要业务。
- **部分覆盖**：只有观察、队列或局部设置，无法完成页面的全部用户动作。
- **缺失**：没有对应 MCP operation。

“最小证据”要求每个写 operation 都有：参数拒绝测试、原生门槛测试、成功后的定点回读，以及重启后持久化/幂等测试（适用时）。

## 39 页面/业务入口矩阵

| # | 页面入口（MenuPages Key → Label） | 真实业务入口 | 当前 MCP | 缺口/建议 operation | 危险操作原生门槛 | 最小验收证据 |
|---:|---|---|---|---|---|---|
| 1 | `工作台` → 概览 | `HomePanel`、`MainWindow.UpdateShell` | 部分覆盖（状态由 `workflow_status` 间接提供） | `ui.pages`、`ui.navigate`、`home.snapshot` | 仅本地读 | 页面导航与状态快照和 UI 一致 |
| 2 | `多源追番与自动下载` → 我的追番 | `SourceWorkspace`（`OpenLibrary`/`OpenBangumi`/`SearchOnline`/来源同步） | 部分覆盖（来源设置和追番权限列表） | `bangumi.search`、`bangumi.bind/unbind`、`bangumi.set_tracking`、`bangumi.set_download`、`bangumi.set_post`、`bangumi.refresh` | 修改追踪库需本地确认；网络搜索需来源黑名单/线路策略回读 | 绑定、开关、刷新后重开软件仍一致；黑名单线路不会被选中 |
| 3 | `实际逐集进度` → 逐集进度 | `LiveEpisodesPanel`、`SetAccount` | 缺失 | `episodes.snapshot`、`episodes.reconcile`、`episodes.filter` | 只读；账号切换需重新绑定 | 账号/番季/集状态与本地数据库和页面一致 |
| 4 | `B站投稿与扫码登录` → B 站投稿与回查 | `CreatorWorkspace`、`CreatorWorkspaceCommands`、`BangumiWorkflow` | 部分覆盖（既有全流程启停、队列、账号/合集/回执及成员观察读取、合集添加/解散/释放；候选/创建已接线，真实创建仍待验收） | 仍缺账号同步/登录、投稿/分P、逐稿在线回查、审核修订/暂停、完整合集操作 | 登录、账号、目录、权限、候选版本、稿件身份、素材和原生确认；远端写入后定点回读 | 脱敏摘要/分页、目录新旧/完整度、观察顺序/身份/重复集、候选身份与版本、原生预览/取消/确认及目标回读 |
| 5 | `剪辑与投稿工具` → 剪辑与素材 | `ManageAutoTails`、`AutoTailOverview`、`CreatorRowsWindow` | 部分覆盖（渲染偏好/片尾配方） | `render.plan.read/write`、`render.materials.list/set`、`render.episode_plan.set` | 修改配方前版本号校验；素材路径需目录权限与存在性校验 | 保存自定义短/长/最长配方，重启后读取相同版本 |
| 6 | `运行记录` → 运行记录 | `EventLogPanel`、`Store.Events`、`Export` | 部分覆盖（`recent_events` 只读） | `events.export`、`events.search`、`events.detail` | 导出必须脱敏；原始未脱敏导出仍本地确认 | 分页、after_id、导出内容与页面条数一致 |
| 7 | `环境与路径` → 环境与路径 | `InspectTools`、`MediaLibraryPaths`、`EncoderPairBar` | 部分覆盖（`get_media_paths` / `set_media_paths`） | 仍缺编码器检测、缓存清理、独立预检与既有素材迁移 | 流程/后台停止及版本校验；非 C 盘固定磁盘、非链接、目录分离；原生目录创建和写入检查 | 保存后精确回读；C 盘/重叠路径、过期版本、待启动/运行中修改被拒绝；26 项路径/成员专项通过不等于整页完成 |
| 8 | `追番库` → 名称与合集绑定 | `Shows`、`RefreshLibrary`、导入/归档/绑定事件 | 部分覆盖（Bangumi 追番名单读取和追踪/下载/投稿权限） | `library.list`、`library.add/update/remove/restore`、`library.bind_collection`、`library.set_full` | 绑定/移除需本地确认；Bangumi ID 是主键，不能以站点 ID 代替 | 增删改、移出/恢复、合集绑定重开后保持；重复 ID 被拒绝 |
| 9 | `名称记录` → 名称变更记录 | `TitleBoard`、`ViewTitleHistory` | 缺失 | `title_history.list`、`title_history.export` | 只读 | 按 Bangumi ID 筛选结果和页面相同 |
| 10 | `素材盘点` → 文件盘点 | `InventoryLoaded`、`CopySelectedAssets`、`PreviewAssetRename/Quarantine/Undo` | 缺失 | `assets.scan`、`assets.copy`、`assets.rename_preview/apply`、`assets.quarantine_preview/apply`、`assets.undo` | 只允许登记工作副本；需摘要、保护项、重复项确认 | 预览与执行计划一致；撤销只影响本批工作副本 |
| 11 | `后台渲染` → 本地渲染任务 | `RenderPreferencesPanel`、`RunRenderQueue`、`CancelRender`、`RetrySelectedRender`、`OpenPreflight` | 部分覆盖（偏好/片尾配方、任务列表/取消/重试） | `render.queue.start`、`render.preflight`、`render.evidence` | GPU/编码器/路径校验；取消/重试不得覆盖已有输出 | 启动、取消、重试、证据读取；输出至少 1080p，CQ 24–26 配置回读 |
| 12 | `样片接收` → 手动收件 | `IntakeRows`、`ShelfScheduleWindow` | 缺失 | `intake.list`、`intake.receive`、`intake.cancel` | 仅本地已授权目录和素材；不联网下载 | 收件状态、重试时间、失败原因与 UI 一致 |
| 13 | `批量收件` → 批量收件 | `BatchAuthorWindow`/`MirrorBatchWindow` | 缺失 | `intake.batch.preview/commit/cancel` | 文件哈希、同源同集重复、路径范围校验 | 1 组/多组批量预览与提交后记录一致 |
| 14 | `下载等待` → 收件下载等待 | 下载等待视图/本地队列 | 缺失 | `download.pending.list/start/cancel/retry` | 来源启用、黑名单、线路策略和磁盘空间校验 | 缺集加入等待、取消、失败退避和重试回读 |
| 15 | `队列调度` → 本地队列设置 | `DispatchPanel.SaveDispatch`、`CreatorQueueControlKey` | **部分覆盖**（队列/优先级/调序/暂缓/恢复） | 缺保存的处理模式设置、计划预览/刷新和离线队列启动/停止；增加 `queue.plan.export` 可选 | 当前领取/传输项目不可调序；controlKey 必须新鲜；本地队列启停须与真实 Bangumi 全流程明确隔离 | 分页快照→相邻调序/暂缓/恢复→保存模式→预览→离线启停→定点回读 |
| 16 | `站点监测` → 订阅源监测 | 来源监测页/`SourceWorkspace` | 缺失 | `source.monitor.snapshot`、`source.monitor.check` | 网络请求受超时/并发/黑名单限制 | 代理/直连模式下每来源结果可重复读取 |
| 17 | `目录监测` → 目录快照 | 目录监测面板/Store 快照 | 缺失 | `directory.snapshot`、`directory.scan` | 只读指定下载/出片目录，禁止越界 | 扫描计数、变更项和页面一致 |
| 18 | `发现与差集` → 快照缺集对照 | `RefreshDiscovery`、`DiscoveryGrid` | 缺失 | `discovery.refresh`、`discovery.select`、`discovery.handoff` | 只操作已导入快照，不直接远端投稿 | 快照导入→缺集计算→移交样片接收闭环 |
| 19 | `逐集进度` → 快照分集明细 | `Episodes`/`LiveEpisodesPanel` | 缺失 | `episode_progress.list/filter/export` | 只读 | 同一番季集号、原片、成片、公开状态一致 |
| 20 | `历史稿件核对` → 历史稿件导入 | `NativeArchivePanel`、历史导入 | 缺失 | `archive.import.preview/commit`、`archive.list` | 账号、稿件 UID/BVID/AID 精确匹配；不盲删 | 导入前后数量与身份回读；重复项可解释 |
| 21 | `档案汇总` → 离线档案汇总 | `CapturePanel`/`CaptureViewPanel` | 缺失 | `archive.summary`、`archive.collect` | 只读本地档案 | 汇总数、账号、季集分组与页面一致 |
| 22 | `档案查重` → 离线档案查重 | `ArchiveGatePanel`、`ArchiveGateView.CheckCurrent` | 缺失 | `archive.duplicate_check` | 需账号/站点/合集/季/集全匹配 | 相同身份得到同一重复判断；不完整身份拒绝 |
| 23 | `后台接续` → 本机后台恢复 | `InitializeWorkerRecovery`、恢复逻辑 | 缺失 | `recovery.status`、`recovery.resume`、`recovery.stop` | 代次、锁、未完成任务和路径校验 | 关闭/重启后恢复状态与证据一致 |
| 24 | `连续证据` → 本机运行交接 | `Store.Control`/运行交接记录 | 缺失 | `evidence.continuity.read/export` | 脱敏；不暴露凭据 | 交接记录包含代次、阶段、下次检查时间 |
| 25 | `迁移预检` → 旧库迁移预检 | 迁移预检页 | 缺失 | `migration.preflight`、`migration.apply` | 先只读预检；应用需备份/冲突报告/原生确认 | 预检报告稳定；冲突不被静默覆盖 |
| 26 | `导入冲突` → 导入冲突 | `ImportConflicts` | 缺失 | `conflicts.list`、`conflicts.resolve` | 同 ID 字段冲突逐项确认；默认保留当前端值 | 解决一项后只改变该项，重启不丢失 |
| 27 | `备份恢复` → 备份与恢复 | 备份恢复面板/Store | 缺失 | `backup.list/create/restore/delete` | 恢复前校验版本、路径、空间；删除备份需本地确认 | 备份可列出、恢复后数据库校验通过 |
| 28 | `开发范围` → 关于序集 | 关于页/版本信息 | 缺失（非必要） | `app.info` | 只读 | 版本、构建、协议版本与 UI 一致 |
| 29 | `总览 / 演练任务` → 流程演练 | 离线演练任务面板、`Jobs` | 缺失 | `simulation.overview/start/stop` | 明确 `simulation` 隔离库，禁止平台请求 | 启动/停止演练不触碰真实账号和稿件 |
| 30 | `投稿准备` → 模拟投稿准备 | 离线 `PostCheckPanel` | 缺失 | `simulation.post_preflight` | 仅模拟账号/临时库 | 预检结果与页面一致，禁止提交 |
| 31 | `传输进度` → 模拟传输 | `TransferRows`/`ToggleTransfer` | 缺失 | `simulation.transfer.status/hold/resume` | 仅模拟传输 | 暂缓/恢复、百分比和 ETA 回读 |
| 32 | `离线投稿账本` → 模拟投稿记录 | `SubmissionRows` | 缺失 | `simulation.submissions.list/export` | 只读模拟账本 | 分页/导出与页面一致 |
| 33 | `回账等待` → 模拟待核回执 | `RecoveryRows`、`RecheckReceipt_Click` | 缺失 | `simulation.receipts.list/recheck` | 只允许离线回执，不触发真实回查 | 回查只更新对应记录，未知结果不重投 |
| 34 | `每日投稿统计` → 模拟投稿统计 | `QuotaSummary`/统计面板 | 缺失 | `simulation.daily_stats` | 只读 | 日期、额度和计数与账本一致 |
| 35 | `模拟复核` → 模拟复核 | `AuditRows` | 缺失 | `simulation.review.list/apply` | 仅模拟审核规则 | 审核状态和连续失败计数可重复 |
| 36 | `审核中心` → 审核规则与恢复 | 审核/修订/暂停入口 | 缺失 | `review.rules.read/write`、`review.pause_episode/show`、`review.resume`、`review.revise` | 回执身份、色情终止规则、两次加长/最长版、分P计划均需原生门槛和回读 | 退回→加长1→加长2→最长/分P→暂停；三集阈值按不同集计数 |
| 37 | `合集核对` → 模拟合集核对 | `CollectionRows`、`ApplySample` | 缺失 | `collection.audit`、`collection.order.preview` | 仅模拟时不触碰远端 | 重复集、缺集、建议顺序与页面一致 |
| 38 | `合集修复` → 合集修复演练 | `ExistingOrderPanel`、`SeasonManagementPanel`、`RepairAsync` | 部分覆盖（共享生产组件的添加/解散/释放、成员观察及受约束创建路径；不代表重建/排序/重复集或隔离演练 API 已覆盖） | 完整 `collection.rebuild`、`collection.members.add/remove`、`collection.order.apply`、`collection.duplicate.resolve`；候选创建成功仍需行为验收 | 合集/稿件/账号及候选版本精确匹配；创建、成员改动、删除和排序必须原生确认+定点回读 | 原生候选创建另验；解散合集重建、成员补回、重复集留存选择、数字顺序回读仍待验证 |
| 39 | `清理演练` → 清理演练 | 清理/删除演练面板 | 缺失 | `cleanup.preview/apply`、`draft.delete/replace` | 稿件身份、状态、账号、最新目录和确认；禁止裸 API 删除 | 预览→确认→单项/批量执行→定点回读；失败不误删 |

## 统一测试清单

1. `tools/list` 必须列出每个已实现 operation 的稳定 schema、只读/写入和危险标记。
2. 每个 operation 做参数边界、未知字段、重复字段、过期 controlKey、错误账号/状态和取消测试。
3. 每个写操作都必须在同一业务层调用 UI 使用的方法，禁止 MCP 直接构造远端 HTTP 请求。
4. 写入后只回读受影响的稿件/合集/队列项，不能每次扫描全账号。
5. 关闭并重启新版软件后复读本地状态，验证持久化；真实平台写操作必须保留原生确认和平台回执。
6. 控件树 bridge 只验收页面枚举、导航、脱敏快照和稳定 AutomationId 聚焦；不能用控件点击测试替代业务 operation 测试。

## 已核实的覆盖计数

按 `Workspace.cs` 中的 `MenuPages` 逐项核对，39 个页面分组如下：

| 菜单组 | 页面数 | 当前分类 |
|---|---:|---|
| 日常工作 | 5 | 生产/本地日常功能 |
| 运行与设置 | 2 | 生产/本地日常功能 |
| 番剧与文件 | 8 | 生产/本地日常功能 |
| 数据与维护 | 13 | 生产/本地维护功能 |
| 离线演练 | 11 | 仅离线模拟功能 |
| **合计** | **39** | |

其中 27 个是可操作的生产或本地维护页面，1 个“开发范围 / 关于序集”是信息页，11 个离线演练页面使用模拟数据且不得触碰真实账号或平台。本轮页面级分类：**10 个部分覆盖、29 个没有 MCP operation、0 个完全覆盖**。部分覆盖项为 #1、#2、#4、#5、#6、#7、#8、#11、#15、#38；#7 因媒体路径读写从缺失改为部分覆盖，其他 29 项为剩余页面。#38 历史“部分覆盖”指共享生产合集组件的部分能力，不表示对应离线演练已有隔离 MCP API。这里的“部分覆盖”只表示某些状态、设置或局部动作可用，不表示该页核心工作流已由 MCP 完成。

现有 25 个 typed 业务 operation 与基础工具、39 个页面是不同粒度：来源配置、追番权限、渲染任务/设置、媒体路径、账号目录/成员读取、候选读取、受保护的合集子操作和工作队列仅部分覆盖业务。新增路径/成员能力没有使任何页面达到完整覆盖，`tools/list` 数量也不能代替页面行为验收。

## 39 个菜单之外的主窗口入口

以下用户可见操作不属于 `MenuPages`，前一张 39 页矩阵没有列到；全流程启停和媒体路径读写已有局部能力，其他缺口逐项列出：

| 主窗口入口 | 现有用户动作 | 缺少的 MCP 能力 | 最小证据 |
|---|---|---|---|
| 主窗口导航 | 列出页面、导航、前进/后退、页面搜索、固定/取消固定 | `ui.pages`、`ui.navigate`、`ui.history`、`ui.pins.set`、`ui.search` | 39 个已知 key 可导航；未知 key 拒绝；当前页与页面标题回读一致 |
| 外观与布局 | 保存启动页、强调色、密度/焦点模式、背景材料和固定页 | `ui.preferences.get/set`，带版本号和字段白名单 | 保存后重启回读相同设置；非法枚举/版本冲突拒绝 |
| 全局运行控制 | 启动/停止 Bangumi 全流程、全部停止、退出并停止后台、暂停/恢复上传、暂停/恢复准备 | 已有 `start_full_workflow` / `stop_full_workflow`；仍缺通用 `workflow.stop_all`、分阶段 `workflow.pause.set(scope)`、`app.shutdown` | 启动意图与授权分开回读；只影响所选阶段；不误删文件或稿件 |
| AniCh 入口 | 登录/账号、线路及分集设置 | `anich.account.status/login/logout`、`anich.routes.list/set`、`anich.episodes.read` | 账号状态脱敏；线路变更写入后重读；登录秘密不进入 MCP 参数或日志 |
| 下载与出片目录入口 | 选择、验证、保存下载/出片/缓存路径 | 已有 `get_media_paths` / `set_media_paths`；仍缺独立预检、缓存清理/配置和已有素材迁移 | 停止状态、版本、非 C 盘/非链接/分离目录、创建/写权限和保存后回读；磁盘空间预检等仍待覆盖 |

这些入口适合增加稳定 typed operation；UI bridge 只提供页面导航、焦点和无副作用的本地视图操作。

## 生产功能中的遗漏子操作

前表按主页面归类。下列子操作是源码中实际存在的用户动作，都要单独列入最终 MCP acceptance；其中已接入的局部能力与缺口分开说明，不能把局部工具算作整页覆盖。

### Bangumi、追踪和收件

- `BangumiPanel`：本地列表筛选、日历/条目在线更新、季度/日本当季搜索、导入、按周追踪、待关联审阅、Bangumi 绑定/解绑、行选择与状态回读。
- `BangumiWatchPanel`：追踪/下载/投稿独立开关和批量开关、手填条目、绑定复核、封面获取、自动查集启停、已授权附件接收/取消、订阅管理、暂停站点复核恢复、整名单对照以及本地接收/出片进度。
- `TrackingDifferenceWindow`：选择只读素材目录、刷新本地差集、联网核对、缺集下载并出片、取消操作。
- `MultiSourceWindow`：搜索/检查线路、人工验证、读取逐集结果、保存普通结果/备选结果、播放、授权下载、单季固定来源和来源恢复；来源配置 MCP 只覆盖其中的权限/顺序/黑名单设置。
- `CatalogWatchPanel`、`DownloadWaitPanel`：监测配置与授权、监测启停/重试/停止、差集入口、等待任务刷新/查看。只读列表不能代替启停或重试能力。

建议把名单读取和权限设置作为一个域：`bangumi.tracking.list{query?,scope?,offset?,limit?}` → `{revision,rows:[{showKey,bangumiId,title,tracking,download,upload,status}]}`；`bangumi.tracking.set{showKey,field:tracking|download|upload,enabled,expected_revision}` → `{accepted,state,row,revision}`。搜索/绑定/解绑/日历刷新、单集来源结果和收件任务分别设 operation，避免一个泛化命令同时读写平台与本地库。

### B 站创作者工作台

`CreatorWorkspace` 的实际主工作区包括 11 个 tab：排片与投稿、稿件与合集、详情与名单对照、补档与复核（另有补档对照/锁定退回两个子 tab）、回执与核序、审核与修订、手工记录、旧回执核对、合集核序、管理合集、批量投稿。当前源码已有全流程启停、队列、账号摘要、合集/本地回执/观察成员读取和合集局部管理，未绑定候选/原生创建已接线并通过读取及拒绝专项，真实预览/创建成功路径仍待验收；仍缺下列完整能力：

- 账号扫码登录/恢复、同步本人账号目录、登出和完整配额读取；`get_creator_account` 仅提供脱敏账号摘要、目录状态及本地回执计数。
- 单集投稿、批量独立投稿、同合集多集组合投稿、同一集分 P 投稿；草稿保存/恢复/删除、投稿表单预检和候选封面/标题操作。
- 完整稿件/详情列表、按账号/番季/审核状态筛选、单条在线回执读取与重查、旧回执核对、手工记录维护、在线合集成员审计和顺序纠正；现有分页合集、本地回执及观察成员列表不能替代这些动作。`list_creator_collection_members` 只读最近目录原序和重复/身份情况，不联网保证当前次序或修复顺序。
- 补档清单、锁定/退回/流量受影响的审核结果、分集/整番停投、恢复停投、替换素材、第一/第二档加长、最长版、单集/整番分 P 计划与执行。
- 任意候选/既有合集重建、批量添加/移除合集成员、重复集的本地选择、合集排序，以及删稿/替换稿和批量删除。`manage_creator_season` 仅支持 add/dissolve/release；`create_creator_season` 是受本地追踪/Bangumi 关联/未绑定和候选版本约束的原生创建路径，真实成功行为仍待验收，不等于上述完整操作。

建议核心 operation contract：

- `creator.account.status{}`、`creator.directory.sync{scope:full|collection|episode,collection_id?,episode?}`；输出账户身份摘要、目录 revision/时间戳和同步范围，不输出 cookie/凭据。
- `creator.post.preflight{render_id,show_key,collection_id,episode,rights,tid,title,description,tags,cover_revision}` → 校验结果、阻断原因和短时 consent digest；`creator.post.single{preflight_id,consent_digest}`、`creator.post.batch{items:[preflight_id],mode,parallelism,split? ,consent_digest}` → 每条稿件的 accepted/state/attempt id。继续使用当前 `Upload`/`SubmitBatch` 的 quota、账号、fresh media、rights 和 collection gate。
- `creator.receipt.read{aid|bvid,expected_uid,expected_collection?,expected_episode?}` → 唯一匹配回执、审核状态、是否入集/序号和读取时间，只查目标稿件。
- `collection.audit{collection_id,expected_uid}` → 成员表、缺集/重复集分组、建议序号和目录 revision；`collection.members.apply{collection_id,add:[{aid,bvid,episode}],remove:[...],order:[aid],expected_revision,consent_digest}` → 预览/确认结果和定点读回。创建合集单列 operation，不能把删除当作重建隐式副作用。
- `review.holds.list{scope,offset,limit}`、`review.hold.set{show_key,episode?,held,expected_revision}`、`review.plan.set{show_key,episode,mode:retry|replace|extend1|extend2|longest|parts,part_minutes?,variance_minutes?,append_tail?,expected_revision}`、`review.execute{plan_id,consent_digest}`；状态枚举应区分 pending_review、traffic_affected、rejected、throttled、blocked 和色情专项暂停。

### 其余页面中的本地与维护动作

- 主窗口“素材盘点”：扫描、选择、创建工作副本、批量改名预览/应用、重复项隔离预览/应用、撤销上一批；必须限制在登记的工作副本内。
- “后台渲染”：选队列项、批量出片、生成样片、开始/取消队列、取消/重试单项、投稿前预检、查看完成证据。当前 MCP 的渲染偏好不会执行这些动作。
- “样片接收 / 批量收件 / 下载等待”：预检、接收、批次建立/取消、下载开始/取消/退避重试和任务明细。
- “目录监测 / 发现与差集 / 逐集进度”：配置本地快照、运行扫描、选择差集、移交收件、按账号/番季查看进度；不得把离线快照伪装成实时平台状态。
- “历史稿件核对 / 档案汇总 / 档案查重”：导入预览/提交、账号分组、单条身份查重和导出。
- “后台接续 / 连续证据”：恢复状态、受控继续/停止、读取运行交接证据和导出脱敏记录。
- “迁移预检 / 导入冲突 / 备份恢复”：只读预检、逐项冲突处理、备份建立/列举/恢复/删除与恢复后数据库校验。
- 离线演练 #29–39：概览、模拟准备、模拟传输、模拟账本/回执/统计/审核、模拟合集核对/修复、清理演练；必须使用隔离临时库，测试真实平台请求为零。

## `desktop_ui_action` 设计/原型（不接管业务写操作）

结论：可以提供一个**受限、可审计的 UI bridge**，但不能用“任意控件点击”覆盖所有业务。它只能把界面操作转成稳定的 UI 语义；真正的业务动作必须继续落到对应的 typed operation。

建议 MCP 工具：`desktop_ui_action`，参数固定为：

```json
{
  "action": "navigate | focus | set_local_value | invoke_local",
  "target": "稳定的页面 Key 或 AutomationId",
  "value": "可选的字符串/布尔/枚举值",
  "expected_revision": "可选的页面/设置版本"
}
```

### 允许的动作

- `navigate`：仅允许 `MenuPages.Key` 白名单；返回当前页 Key、标题和工作台代次。
- `focus`：仅允许带稳定 `AutomationProperties.AutomationId` 的本地控件；不执行点击。
- `set_local_value`：仅允许已登记的本地设置控件（例如页面筛选文本、只读显示过滤、来源/渲染本地设置），并要求对应类型和版本校验。
- `invoke_local`：仅允许无远端副作用的本地动作（刷新本地快照、打开预览、导出脱敏记录、启动离线演练）；每个 target 映射到显式处理器，不能按任意控件名反射调用。

### 必须拒绝的动作

- 任何 `WebView2` 内部 DOM/CSS/JavaScript 操作。
- 任意坐标点击、按键注入、窗口消息、反射方法名、事件名或 XAML 名称。
- B 站投稿、删除/替换稿件、合集创建/成员变更/排序、账号登录、审核修订、下载来源写入、渲染队列启停等远端或高影响动作；这些必须各自提供 typed MCP operation，复用现有业务门槛、原生确认和定点回读。
- 任意文件路径、命令行、网络 URL 或脚本。

### 原生门槛

1. `target` 必须来自服务端签发的 capability registry，不能由客户端拼接。
2. 写入前校验当前页面、账号/流程代次、预期 revision 和控件状态；过期即拒绝。
3. `invoke_local` 必须返回 `accepted/state/message`，必要时附受影响对象的定点 snapshot。
4. 所有动作写入本地事件日志，脱敏后可由 `recent_events` 读取。
5. 只允许主 UI dispatcher 执行；窗口不可见、工作台关闭或流程代次变化时返回明确错误。

### 最小原型验收

- `navigate`：39 个页面 Key 全部成功/未知 Key 拒绝。
- `focus`：已登记 AutomationId 可聚焦；未登记/重复 ID 拒绝。
- `set_local_value`：类型错误、版本过期、只读控件拒绝；成功后 UI 和持久化设置一致。
- `invoke_local`：离线刷新/导出/预览各一条；确认没有向平台发请求。
- 安全回归：传入坐标、脚本、URL、WebView DOM、任意方法名均被拒绝；现有 `desktop_control` 与全流程启停测试不变。

该 bridge 能覆盖“所有页面的可观察/可导航/本地无副作用 UI 行为”，但不能替代 39 个业务入口的 typed operations。要达到用户所说的“所有功能可由 MCP 操控”，最终仍需按矩阵逐项实现 typed operation，并将 bridge 作为辅助入口。
