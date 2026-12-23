# 新番合集、投稿与核序隔离验收

从序集桌面版目录运行。只在测试输出目录临时写入库存，遇到已有同名文件会停止。数据库在独立临时目录。所有 B 站服务与分片接收器都由内存中的 HTTP 模拟服务提供，不会使用已登录账号。

```powershell
dotnet run -c Release --project tests/SeasonFlowCheck
dotnet run -c Release --project tests/SeasonFlowCheck -- ./artifacts/短版实测-05418/source.mp4 ./artifacts/cover-probe-05421/578.361.jpg
dotnet run -c Release --project tests/SeasonFlowCheck -- --handoff (Get-Command ffmpeg).Source
dotnet run -c Release --project tests/SeasonFlowCheck -- --handoff-disconnect (Get-Command ffmpeg).Source
dotnet run -c Release --project tests/SeasonFlowCheck -- --reverse (Get-Command ffmpeg).Source
```

第一条命令用合成数据验证。第二条复制实际成片并使用选定的 JPEG。两种方式都验证旧库存无法单独发起传输，然后用隔离回执演练入集与核序。测试完成后清除副本和测试库存。不要同时运行同一个输出目录中的两份测试。

第三条和第四条从零稿件账号开始，直接运行收件、渲染、建集、授权、原生队列选片、投稿和再次提交拦截。测试使用临时数据库，读取输出中的目录路径即可回查成片和测试回执。需在同一目录有 ffmpeg.exe 和 ffprobe.exe。无需提供账号、密码或真实库存。

* 用 FFmpeg 生成 1280 × 720 两段各 6 秒的素材。保存模拟 Bangumi 条目，导入模拟 FSDM 详情页，经 WatchDownloadCore 取回前段。ProcessIntake 和 RenderQueueRunner 拼接后，ffprobe 实测 12.021 秒，视频为 H.264，音频为 AAC。
* 建集前两次核对真实 Store.FirstSeasonItem。NativeAutoSlot 从 Arm 经 Bound 继承新绑定并校验范围。用 ForWorkspace、WithFresh、ApplyLibrary 和 CreatorSelection.Pick 选择同一成片。测试中取到 6 张 JPEG 候选，实际 6,408,336 字节的成片拆为 7 片核对。提交成功后执行 Complete，再验证重新打开数据库、审核、入集与核序。
* 第四条在平台收到投稿正文后模拟响应丢失。旧授权作废，重新打开数据库并重新授权后，提交待核回执仍会阻止再次投稿。调度复跑没有重复下载。
* 第五条在独立临时库里按第 2 话、第 1 话的顺序模拟受理和入集。将第 2 话的入集时间调至九分钟前，第 1 话保持刚入集，核实两集都不会抢先排序。将两条时间调至六分钟前，检查只发起一次小节排序并回读两集。需要可用的 NVIDIA 编码器。
* 默认测试还会模拟入集响应丢失后首次确认、手动排序未决、自动排序响应丢失。重开数据库后，另一集不能重复排序。模拟平台显示正确顺序后，两条回执应能相继确认，已核序记录的更新时间不会重新触发五分钟等待。

## 业务对照

| 旧脚本 | 本次覆盖 |
|---|---|
| collection_guard、season_bootstrap | 自动创建需要批次授权、三开、没有上传排除和暂停、正确的 Bangumi 条目和已验证成片。首遍检查通过后获取封面，完整同步再复验成片。模糊匹配、同名多条和状态异常拦截。 |
| collection_create、season_ensure、season_registry | 标题去掉集数和字幕，保留更新日。以标题作为描述，设为免费连载。上传封面后持久记录未决操作，防止响应丢失后反复创建。已存在的精确同名空合集仅在唯一可用小节且无同番稿件时自动绑定。 |
| season_cover | 自动流程用已关联 Bangumi 条目图片，经桌面适配为 1146 × 717 JPEG。测试以固定图像字节模拟此步骤，下载和适配另见 SeasonCoverCheck。视频封面独立上传。 |
| collection_backfill | 只处理本机受理回执对应的公开单分 P 视频。核对账号、AID、BVID、CID、标题、归属，添加后回读完整成员集合。 |
| collection_order、collection_order_apply | 旧版从网页操作，桌面版用原生接口。同一账号、同一合集最近一次核实入集满五分钟，按集号升序排列小节条目 ID，回读核对成员、集号和条目 ID。测试只修改临时库回执时间。 |

## 验收边界

* 前两条命令的首集识别通过注入的成片证明模拟，投稿使用临时历史库存。两条 handoff 命令直接使用新出片的证据，不注入历史库存。两组均调用实际 PrepareSubmission 和 PublishOne。
* 对每个上传分片比对字节和偏移。验证自制投稿的分区、标题、标签、封面、分片合并、公开属性、查重和回执。另用独立库模拟提交响应丢失，确认不再传输。
* 真实平台是否立即列出零稿件新合集、默认小节能否读取、审核耗时以及排序接口是否受理，均未在此测试中验证。旧脚本曾观察到空合集在 10 至 15 分钟后被回收。同步看不到时不自动再建。
* 手动创建仍按用户逐条确认执行，不会解除上传排除或开启自动投稿。
