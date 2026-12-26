# 格序项目约束

面向用户默认简体中文。当前产品是 Windows 11 桌面图标分区工具，首版不做文件夹映射。

- 分组、合并、拆分、删除分区只修改元数据，不能移动或删除真实文件。
- 未分组项和回收站必须继续可用。展示层就绪且恢复进程确认后，才允许交接原生图标层。
- 正式运行只创建分区大小的窗口，禁止全局隐藏/裁剪原生图标层或以 SurfaceWindow 模拟桌面；逐项接入失败必须保留原生桌面。
- Core 不引用 WPF、Win32、COM 或数据库；Windows 拓扑假设只能进入桌面适配器。
- 文件改动走 Shell 接口，和分组用例分开。不得把真实文件删除当成“移出分组”。
- 产品操作契约、依赖方向和生命周期以 `docs/architecture.md` 为准。
- 构建用 `scripts/build.ps1`，回归用 `scripts/test.ps1`；真实桌面测试需要交互式 Windows 会话。
- 验证证据和未覆盖环境记录在 `docs/verification.md`，不得将未测兼容性写成通过。
- SDK、编译产物和测试配置位于 `.tools`、`artifacts`，不应加入源码版本控制。
- 本机（二号机 `E:\格序`）为唯一开发机；初号机仅保留运行版，不存放源码和开发缓存，后续由本机打轻量包后通过 `pending-update` 增量推送更新。
- 本机联手协作：Antigravity 负责整体规划、WPF 前端交互/呈现与验收统筹；本机 Codex CLI（`codex.cmd exec --ephemeral`）负责后端/Win32/COM/NativeBridge 实现与独立交叉代码审查。
- 每次在二号机完成新版本验收并推送到 GitHub（origin/main）后，同步打轻量包并通过 pending-update 更新初号机运行版。
