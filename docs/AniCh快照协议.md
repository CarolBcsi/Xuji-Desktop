# AniCh 备选源：搜索解码与详情当前集

范围：仅处理本地、可授权使用的元数据。没有联网搜索、访问账号、解码二进制、解析播放链接、下载、投稿或验证上游在线可用性。未复制客户端实现。上游版本及许可核对见 [AniCh来源核对](AniCh来源核对.md)。

## 如何准备快照

1. 搜索页使用已解码为 JSON 的搜索消息（不是客户端接收的原始 Protobuf 字节）。必需字段为 `data` 数组中的 `id`、`title`。例如：

   ```json
   {"data":[{"id":41,"title":"星港","episode":2,"episodesTotal":12}],"next":42}
   ```

   保留顺序、同名异作及原简繁。每页 1–500 条，ID 为不重复的 1–4294967295 整数，标题 1–512 个 UTF-16 代码单元，不含首尾空白、控制字符、格式控制符或 `://`。只输出标题及 `AniCh-41` 这样的内部作品代号，不缓存上游页面其他内容。分页字段不触发请求。

2. 在本地名单中选好作品和季，核准搜索候选。详情导入采用单个作品详情 JSON，必需字段是 `id`、`title`、`episode`：

   ```json
   {"id":41,"title":"星港","episode":3,"episodes_total":12,"status":"standard"}
   ```

   仅当候选已绑定、来源为 AniCh、判定为精确或待确认，且作品 ID 与原始标题**逐字一致**时，提取「更新集」线路中的第 3 集。季号是已核准的本地季，不声称上游验证过季号。集号必须为 1–99999 的整数；提供总数时，必须为不小于集号的正整数。状态字段若存在，只接受 standard、released（单集）、finale（须与总集数一致）。状态为空、未知或矛盾时拒绝。不能用总集数推导已更新集，也不会补出第 1、2 集。线路只是元数据分组，不是可播放线路。

3. 文件各限 4 MiB（UTF-8），拒绝重复属性、非白名单顶层字段、搜索项额外字段和超过六层的 JSON。仅导入元数据，不要附带账号、访问凭据或媒体地址。所做的是快照间的一致性校验，不是来源真实性鉴定。没有当前集号或希望导入完整分集时，不要手填 ID 冒充来自上游的响应。

## 为什么不能直接导入分集数组

[搜索控制器](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/pages/search/controller.dart) 与 [详情控制器](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/pages/bangumi_detail/controller.dart) 显示搜索和分集分别来自二进制消息，作品详情才是 JSON。[消息字段描述](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/protobuf/bangumi.pbjson.dart) 中搜索项含作品 ID 和标题，独立分集消息仅有 data 数组，行内有 sort 等字段，但没有所属作品 ID。即使额外手填作品 ID 也无法证明数组归属，因此拒绝此类输入。后续需具备可验证来源与作品关联的获准数据，才可支持该分集表。

[详情模型](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/pages/bangumi_detail/models/bangumi_detail_model.dart) 和 [详情展示](https://github.com/Sle2p/AniCh/blob/c5729a28af239aec78c7059ad122ff00f3f7c47a/lib/src/pages/bangumi_detail/view.dart) 支持核对作品身份、当前集、总数与状态语义。示例均为虚构夹具；测试入口为 `AniChSnapshotsTests.Run(temp, Check)`，不计线上验收。
