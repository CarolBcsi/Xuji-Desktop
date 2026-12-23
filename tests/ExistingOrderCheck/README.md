# 合集核序和重复集号

在桌面项目根目录运行以下命令。测试使用隔离 SQLite 和内存 HTTP 处理器，不登录账号、不调用真实写接口。

```powershell
dotnet run -c Release --project tests/ExistingOrderCheck
dotnet run -c Release --project tests/ExistingOrderCheck -- --duplicates
dotnet run -c Release --project tests/ExistingOrderCheck -- --report $snapshot $newOutput
```

第三条只读取导出的本地账号快照并新建报告。没有番库和实时分节证据时只能判断数字顺序，不能证明可在线调整。

## 核实依据

旧 collection_order_maintenance.cjs 按平台原始成员顺序判断递增，缺集允许，collection_order.cjs 拒绝重复编号和重复集号。collection_duplicate_apply.cjs 只令未保留任务失效，不移除平台成员。旧草稿中的 section/del 操作面向整个小节，不可用于移出单集。

创作中心公开静态脚本版本 9e1e3edb 的 [合集交互](https://s1.hdslb.com/bfs/static/studio/creativecenter-platform-next/static/js/async/js/creativecenter-v3.4775.9e1e3edb.js) 使用选定小节成员自己的 id，并区分付费、充电与打卡。对应[合集服务](https://s1.hdslb.com/bfs/static/studio/creativecenter-platform-next/static/js/async/js/creativecenter-v3.3543.9e1e3edb.js) 的 deleteVideo 表单提交成员编号，区别于删除小节和删除投稿。测试只允许模拟该成员变更，其他写路径直接失败。线上响应和时间延迟未实测。

## 操作与保护

进入“合集核序 → 重复集号”，每次选择一个合集、一个集号下要保留的稿件，点击预览，逐行核对保留及移出的 BV 和 AID。点提交后还有一次确认。更换选择会清空草稿。“到稿件页查看或删除”只根据 BV 定位，若要删除投稿须在稿件页另行选稿并确认。

只允许本人账号近期同步、完整且归属唯一的正片小节，需成员标题与稿件编号对应。用户可决定重复组中不同季名的去留，无默认选择。不会自动调整番库绑定。自动排序仍要求同番同季，不明确时保留原顺序。付费、活动打卡及未公开等情况会停止移出。

多条移出逐条提交并回读，平台不提供整组原子操作。断线可能此前已有部分成功。每次写入前本机记录待核，回读核实剩余小节及所有稿件后才记录成功。移出待核和成功项均按账号、合集、AID 排除自动恢复。保存结果不明时保留本机待核记录，不重发，不自动回滚或删除稿件。
