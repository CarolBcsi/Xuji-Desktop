# Bangumi 日本当季发现核验

在序集桌面版项目目录中按需运行各项测试。

```powershell
dotnet run -c Release --project tests/JapanSeasonCheck
dotnet run -c Release --project tests/JapanSeasonCheck -- --public
dotnet run -c Release --project tests/JapanSeasonCheck -- --regression
dotnet run -c Release --project tests/JapanSeasonCheck -- --media
dotnet run -c Release --project tests/JapanSeasonUiCheck
```

默认跑 17 个隔离用例。公开模式只读 Bangumi 不带账号的 API，先按编号分别核对 6 条资料，再分页读 2026 年第四季度，校对这 6 条的类型、日期和产地结论。公开数据会更新，测试不写死季度总数。可在 --public 后传入一个新文件名，只导出日本动画。[本轮 115 条表格](../../artifacts/workflows-055/日本动画-2026Q4.csv) 已按编号复读去重。测试不访问生产库，不修改真实追踪、下载、投稿或历史记录。

## 桌面与媒体

- 在 Bangumi 追踪页和名单页点“日本当季…”，默认读取北京时间当季。按产地、类型、标题或编号筛选，按 Ctrl 或 Shift 多选后点“加入追踪”。只新开追踪，下载和投稿分别关闭。已有归属跳过。待核和非日本只可查看。一般搜索仍可按编号和标题查找其他地区作品。
- --regression 在临时库复用原有 29 项日历及绑定测试，并检查 7 项单集电影与三次元边界。--media 使用公开 API 分别核对 639278 特摄电影、626870 动画剧场版和 696348 日剧的条目信息、JPEG 海报、简介与排期。两部电影的第 1 集日期为空，按同编号且确认单集的作品上映日补齐，单集简介缺失时留空。
- JapanSeasonUiCheck 用隔离数据库和内存查询结果驱动隐藏 WPF 窗口。验证两个桌面入口、多选、分组、检索、重复、过期季度、旧开关保留和运行中保护。UI 测试不访问网络，公开 API 测试不登录。

## 取数范围与证据

- JapanSeason.Quarter 按 UTC+8 划分季度。DiscoverAsync 取指定季度首播的动画与三次元，起始日计入，下季度首日不计。将搜索返回日期再次核实，日期无法定位到季度的项目不计入本次发现。未将首播日期的星期推定为每周播出日。
- VerifyAsync 只请求指定的正整数条目编号。季度发现使用搜索返回的各条完整 infobox 与 meta_tags。两条路径共用同一核实逻辑。编号冲突、缺页、总数变化或重复 ID 会停止整批，不交付部分名单。
- 仅使用明确的国家、地区或制作地字段，以及精确的结构化产地标记。语言、标题、作者、站点、播映区域、普通用户标签与时长均不能证明产地。明确列出的合拍出品国含日本可计入。只有多国元标签或信息冲突时留待核对。未识别的国家或地区不擅自推定。
- 当季结果包含日本、非日本和产地待核三个状态。应用应按 IsJapan 选择自动候选。类型 6 也会列出日本电影、舞台演出与综艺。短片、单集、集数未定以及题材、性向等均不作为过滤条件。仅代表公共接口当次列出的条目，不保证覆盖未收录、未公开、跨季续播或未定档作品。

## 2026-12-20 公开接口实测

|范围|服务返回|日期复核后|日本|非日本|产地待核|
|---|---:|---:|---:|---:|---:|
|动画|217|217|115|68|34|
|三次元|303|302|171|80|51|
|合计|520|519|286|148|85|

27 页均返回，动画含 14 部日本剧场版，三次元含 7 部明确标记为特摄的日本条目。下列 6 个独立详情与季度返回一致。

|Bangumi|题名|形式|产地依据|
|---|---|---|---|
|[632061](https://api.bgm.tv/v0/subjects/632061)|决斗大师 LOST ～断罪的少年～|动画 WEB|meta_tags 日本|
|[638081](https://api.bgm.tv/v0/subjects/638081)|小狸猫与小狐狸|动画 TV|meta_tags 日本|
|[630160](https://api.bgm.tv/v0/subjects/630160)|黑暗召唤师在地下恋爱中|动画 TV|meta_tags 日本|
|[593863](https://api.bgm.tv/v0/subjects/593863)|罗小黑战记 学前篇|动画 WEB|meta_tags 中国|
|[639278](https://api.bgm.tv/v0/subjects/639278)|假面骑士KABUTO 20周年 天之继承者|特摄电影|国家/地区与 meta_tags 均为日本|
|[696348](https://api.bgm.tv/v0/subjects/696348)|政界怪盗|日剧|国家/地区与 meta_tags 均为日本|
