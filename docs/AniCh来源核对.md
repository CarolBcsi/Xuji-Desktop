# AniCh 备选来源核对（2026-12-16）

**结论：公开客户端并未提供可整体导入的番源解析器清单。** 不能把服务入口数计作接入站点数。本次仅核对公开 GitHub 文本及源代码树；未访问服务端、媒体站、账号、APK 或视频。

## 证据

- [Sle2p/AniCh 的 README](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/README.md) 标注公开源码对应 1.0.0、2024-08-25。核对提交为 `c5729a28af239aec78c7059ad122ff00f3f7c47a`，不据此推断新版应用行为。
- [api.json](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/api.json) 中 `apis` 含 3 个服务入口，不是 3 组独立站点搜索、选集、播放与下载规则。
- [客户端配置](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/config.dart)、[搜索接口](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/apis/search.dart) 及 [番剧接口](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/apis/bangumi.dart) 表明，搜索、分集、播放信息由远端服务返回。弹幕等辅助接口也不能计作视频源。
- 此版本[仓库树](https://github.com/Sle2p/AniCh/tree/c5729a28af239aec78c7059ad122ff00f3f7c47a) 未见项目 LICENSE、COPYING 或 README 内的再分发授权。本次不复制该仓库源码，不打包第三方地址或资源。后续如取得明确授权的协议与数据，再单独验证可用性。

## 序集端已实现和未实现

- 原创 `SourceMatching` 仅处理候选文本。Windows 使用系统简繁转换，保留原始显示名；括号年份、数字及中文季号参与判断。别名来自同一条名单，季号或年份传 0 表示未知。
- 同一提供方的同一条目先按稳定 ID 合并后，按作品调用 `ClassifyAll`。多条精确项降为待确认；不要跨来源消除首选/备选顺序。精确是标题层面的结果，不代表剧集、授权、下载或投稿验证通过。
- 备选策略：先按用户排序搜索首选来源，失败或无合适结果后再评估备选。未验证的来源不能冒充在线可用；待确认与冲突不得直接交给自动下载。当前未证明 AniCh 在线搜索、播放、下载或上传可用。

## 本次离线复验

在项目根执行 `dotnet run --project artifacts/match41/run -c Release --no-restore`，该隔离入口直接编译 `src/Xuji.Core/SourceMatching.cs` 和 `tests/Xuji.Tests/SourceMatchingTests.cs`；输出记录见 `evidence/match41.txt`。这只是匹配器回归，不计入在线验收。
