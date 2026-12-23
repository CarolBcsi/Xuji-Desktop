# AnimeFlow 源核对 · 离线检索

基线：[openAnimeFlow/AnimeFlow @ 34a9ea6](https://github.com/openAnimeFlow/AnimeFlow/tree/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0)。只读 GitHub；没有访问源站、执行上游代码、解析视频、登录或投稿。上游[许可文件](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/LICENSE.txt)为 AGPL v3；本次独立编写 .NET 搜索兼容层，内置名称、检索类型和四份搜索响应的本地读取逻辑，不附带上游程序、插件包、请求头或媒体。索引不是已可访问、可播放或可下载的承诺。

## 本次核实的内置范围

[初始化逻辑](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/lib/features/source/data/services/source_config_initializer.dart)读取 [assets/plugins/*.json](https://github.com/openAnimeFlow/AnimeFlow/tree/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins)。该提交此目录共四份；不等同第三方订阅或用户另行添加的源。

|名称|文件|搜索类型|离线结果身份|
|--|--|--|--|
|七色动漫|[7sefun.json](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/7sefun.json)|XPath|同源详情页；标题和链接分处不同元素|
|AGE动漫|[age.json](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/age.json)|XPath|同源详情页；标题和链接位于同一锚点|
|girigiri愛動漫|[girigiri.json](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/girigiri.json)|GET JSON|嵌套列表的 vod_id|
|xfdmnext|[xfdmnext.json](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/assets/plugins/xfdmnext.json)|POST JSON|根数组的 id；只演算请求正文，不保留请求头|

0.33.0 无须先导入规则即可读取这四种本地响应。七色按 video anim 容器识别；AGE 按 cata_video_list 容器识别，详情链接限同源。API 项只读取 ID。新增源或替换默认规则可手工导入。内置读取器不包含在线请求模板。以上顺序用于索引，不代表强制优先级。API 的 Link 只是源内标识，绝非播放地址，不能直接交给浏览器或下载器。

## 离线输入输出

依据 [CrawlConfigItem](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/lib/core/crawler/item/crawler_config_item.dart) 与 [API 配置模型](https://github.com/openAnimeFlow/AnimeFlow/blob/34a9ea6c3a20a29a23aaffa1952b865e2909b9e0/lib/core/crawler/item/api_rule_config.dart)：

- `AnimeFlowProfiles.Parse` 接受本地单个 JSON 配置对象，或由它们组成的数组（扩展批量导入格式）；保留同批顺序、拒绝重名、未知搜索模式和不支持的路径。搜索阶段不解释章节、反爬、脚本或请求头配置。
- 默认 XPath：name、baseUrl、searchUrl、searchList、searchName、searchLink。支持子元素、前置后代轴、位置、属性等值、取属性、text()，不支持通用 XPath。HTML 只构造惰性有限树，不是浏览器 DOM。
- searchMode=api：searchApiConfig.request 仅支持公开样例范围的 GET 查询和分页 POST JSON；listPath 以 [*] 结束，namePath、sourcePath 是逐层字段路径。不支持任意 JSONPath、动态脚本或鉴权。
- `SearchUrl` 和 `RequestBody` 分别用于演算 URL 与 POST 正文。离线粘贴 HTML 或 JSON 给 `ReadResults`，最多返回 500 个不同链接/ID。无网络操作；没有章节、实际播放、下载、发布或实盘可用性测试。
- 配置上限 1 Mi 字符，页面上限 4 Mi 字符。结构不支持时应提示修正，不能用空列表推断没更新。

### 可直接测试的合成示例（非真实页面）

本地 JSON 配置：

```json
{"name":"合成源","baseUrl":"https://example.invalid/","searchUrl":"https://example.invalid/search?q={keyword}","searchList":"//div[@class='preview']","searchName":"/h3 /text()","searchLink":"/a"}
```

离线结果页：

```html
<div class="preview"><h3>海与星</h3><a href="/detail/42">详情</a></div>
```

预期唯一命中：海与星，详情地址 `https://example.invalid/detail/42`。四份公开配置对应的**合成结果结构**（按表顺序，分开测试）：

```html
<div></div><div><div></div><div><div></div><div><div></div><div><div class="video anim"><a href="/13"></a><div></div><div>虹</div></div></div></div></div></div>
```

```html
<div id="cata_video_list"><div><div><div><div></div><div><h5><a href="/abc">虹</a></h5></div></div></div></div></div>
```

```json
{"info":{"rows":[{"vod_name":"虹","vod_id":11}]}}
```

```json
[{"title":"虹","id":"9875"}]
```

## 验证与回退

独立验证：`dotnet run --project artifacts/flow41 -c Release -p:NuGetAudit=false`，结果留在 `evidence/flow41.txt`。公开配置只取检索字段，剔除请求头，存于隔离测试目录而不嵌入程序。该验证不能替代生产验收。

变更：新增 `src/Xuji.Core/AnimeFlowProfiles.cs`、`tests/Xuji.Tests/AnimeFlowProfilesTests.cs` 和本记录。回退时先从调用方移除该适配器引用和测试入口，再撤下上述新增文件、隔离验证目录和对应证据；不更改原数据、账户或旧系统。

