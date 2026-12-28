# 全流程桌面入口检查

从序集桌面版项目目录运行 `& ./tests/FlowDesktopCheck/Check.ps1`。需 .NET 10 Windows 桌面运行环境、已还原的 Worker 项目、PATH 中的 ffmpeg 和同目录 ffprobe，以及原快速上传.mp4。不会编码视频。

- 将实际 Debug 桌面及 Release Worker 分置在新建的临时 ui 和 engine 目录，ui 下不得有 worker 子目录。入口检查拒绝从正常发布目录运行。
- 创建空下载目录和独立 RuntimePaths.TestDirectory，账号存储随测试路径隔离。只启动子进程 Xuji.Worker.exe --db 指定临时空库。工作台用 [Windows 命名管道服务进程标识](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-getnamedpipeserverprocessid) 核对本次 Worker 的进程编号、启动时间和程序路径。测试会模拟进程编号复用，确认身份不符时不会开始任务或结束进程。隔离工作台本身禁止新起或强停 Worker。
- 用普通 WPF Application 实例承载隐藏的真实 MainWindow，直接调用 ShowCreator，按 1240×810、900×600、1500×900 渲染内容区。检查紧凑布局的「更多操作」菜单中有「恢复消失合集」且关联了实际按钮，宽布局则直接显示按钮。验证未登录时两个入口均禁用。图片保存在脚本打印的临时目录。图片中的版本号来自开发构建。
- 验证未授权启动、启动过程中取消、已存在非准备队列、复用既有准备队列、自有队列启动和结束、全部停止并还原优先级与模式。最后一步仅通过反射标记工作台已接管准备队列，再调用真实 StopDesktop(false) 走结束会话和关闭后台流程。
- 本测试不启动正式 App 的登录或队列恢复，不发起真实授权、上传和投稿，不检验线上业务。新建临时文件保留供复核。

2026-12-26 共 19 项通过。未授权启动不改变停机代次。授权后如后台身份不符，切入和恢复调度各推进一次代次，没有队列启动记录。全部停止后隔离 Worker 已退出，无接收、出片、投稿或登录。
