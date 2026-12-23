# AnimeFlow 分集详情 · 本地元数据协议

对应 [来源核对](AnimeFlow来源核对.md) 的四份内置配置（提交 34a9ea6）。这里是按公开字段独立编写的**离线读取器**，不是上游在线客户端，也不是通用插件执行器。未访问源站、未验证线上可用性，不读取请求头、执行脚本、解析播放地址或授权下载投稿。

## 输入与绑定

先绑定搜索结果，再交给 `FlowDetails.Parse(hit, raw)`。每次一份 UTF-8 JSON，最大 4 MiB；下列四字段是序集自己的外壳，并非上游响应原有字段：

- `work`：当前绑定结果的完整 Link 字符串。网页来源为详情页，JSON 来源为源内作品 ID，不是单集标识。
- `title`、`season`：绑定结果的原始标题、数字季号，必须完全一致。
- `payload`：脱敏分集数据。两种网页使用 JSON 字符串；两种 API 使用对象而非二次编码的字符串。不要粘贴请求头、账号信息或媒体链接。

来源名及来源代号须匹配；JSON 详情若包含作品 ID、标题或季号，会在相应作品节点再次比对。网页和缺失这些字段的 JSON **只能依赖外壳声明**，不能验证原始页面归属；请勿凭当前选择自动给未知页面套壳。身份不明应中止，不把缺失当作未更新。

## 四份合成示例

[七色动漫](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/7sefun.json) · 读取 chat 下的线路标题与列表，列表只认直接的 span/a 文本：

```json
{"work":"https://example.invalid/detail/41","title":"星桥","season":2,"payload":"<div class='chat'><div class='chat-header anim'><span>主线</span></div><div class='message-container vod-play-list-container'><span><a>第1集</a></span></div></div>"}
```

[AGE动漫](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/age.json) · 按文档顺序对应按钮与列表，仅读取锚点文本：

```json
{"work":"https://example.invalid/detail/41","title":"星桥","season":2,"payload":"<ul class='nav nav-pills'><li><button>主线</button></li></ul><div class='tab-content'><ul><li><a>EP. 4</a></li></ul></div>"}
```

[girigiri愛動漫](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/girigiri.json) · info 中按 `$$$` 分线、`#` 分集，每集只取首个 `$` 之前的标签，后段请替换成占位符 `-`：

```json
{"work":"41","title":"星桥","season":2,"payload":{"info":{"vod_id":41,"vod_name":"星桥","vod_play_from":"主线$$$备线","vod_play_url":"03$-#第1集$-$$$EP2$-#SP1$-"}}}
```

[xfdmnext](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/xfdmnext.json) · sources 数组逐项取名称及 episodes 内标题，不需要单集 ID：

```json
{"work":"41","title":"星桥","season":2,"payload":{"id":"41","title":"星桥","sources":[{"name":"主线","episodes":[{"title":"第2話"},{"title":"第3话"}]}]}}
```

## 输出、验证与回退

结果是 `EpisodePack`，保留各自线路，不跨线补集。仅认 1–99999 的整数、EP/EPISODE 和集/话/話标签；兼容全角，跳过无法判定的标签、SP、小数和范围，不推断季号。没有可用正片的线路、同线重复集号、重名或线路数不对应均报错。线路名只接受字母、数字、空格与有限标点。复用有限 HTML 树，动态渲染、非标准 HTML 与样式差异可能无法读取。

验证入口：`await FlowDetailsTests.Run(temp,Check);`。四份合成夹具覆盖分线、偏移、无附件观察与异常拒绝；未做真实播放或下载验收。回退：先移除调用方和测试入口，再撤下 `FlowDetails.cs`、`FlowDetailsTests.cs` 与本文。若无其他内部使用者，可恢复 `AnimeFlowProfiles.HtmlTree` 为私有。未改变存储结构或原始媒体。
