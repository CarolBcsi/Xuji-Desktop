# AnimeFlow 上游规则适配 · 0.54.16

## 本版范围

- 17 个 AnimeFlow 来源统一读取上游规则。16 个动态目录规则继续使用 XPath，girigiri、花子和内置 xfdmnext 使用 API v2。
- API v2 现支持上游的 GET/POST、查询参数、受限请求头、JSON/表单正文、搜索结果模板、nested/delimited 详情、线路与分集路径、详情变量和播放页模板。
- xfdmnext 使用上游 `search_animes`、`get_anime_detail` 和公开 API 请求头。真实响应得到作品 3454、3 条线路、32 个线路分集映射。
- 播放页按上游模板生成。xfdmnext 进一步使用详情中的线路代码选择 `source=xfxf1`、`source=AL`、`source=CS`，避免三条线路落到同一默认线路。
- 播放器新增与上游一致的 fetch/XHR M3U8 正文捕获和视频标签扫描。POST 返回的清单可直接交给 HLS 下载器，不再要求地址带 `.m3u8` 后缀。
- 媒体请求保留页面 Referer。分片、清单和直链继续执行地址校验、跳转校验、断点续传和成片探测。

## 验证

- `tests/Xuji.Tests --animeflow-api-check` 通过。xfdmnext 真实搜索与详情夹具得到 3 条线路和 32 个分集映射，girigiri 与花子规则可解析。
- `tests/Xuji.Tests --segment-check` 通过，HLS 检查 25 项通过，包含 POST M3U8 正文下载。
- 完整测试 1537 行输出，无失败。桌面版与 Worker 0.54.16 打包校验通过。
- MX 实网回归仍能取得 4 条线路的 M3U8，说明新捕获没有破坏现有 XPath 来源。
- xfdmnext 实网搜索和详情成功。播放接口返回 HTTP 429 和 `Retry-After`，软件停止继续请求并报告等待时间。

## 限制

- xfdmnext 播放接口当前要求等待约 45 分钟，尚未取得本轮完整正片。独立复测会在限流窗口结束后、且系统代理和 FlClash 网卡均关闭时只请求一次。
- 萌道、橘子、路慢慢、花子等来源仍由站点验证控制。本版没有自动绕过或破解验证。
- KIKU 的外部解析主机直连超时。嘀嗒影视返回 522，mutefun 连接超时。
- 本版没有启动生产队列、正式投稿、删稿或恢复旧系统。
