# 小智运行对照与后续优化（2026-10-26）

## 实测范围

用户开启小智后，只读采样主进程 XZDesktop64（PID 51476）和服务 XZDesktopSvr（PID 5716）。5 次计数器采样中，主进程私有工作集平均 96.33 MiB、总工作集 180.73 MiB、私有提交 106.98 MiB；服务分别为 0.27、12.26、2.24 MiB。主进程 CPU 计数器最高为 4，属于 PerfProc 进程计数器口径，不能直接当作整机 CPU 百分比。原始数据：`artifacts/xz-live-comparison-20261026.json`。

格序在本轮已退出，没有为比较重新启动或与小智争用桌面。此前格序旧版私有工作集约 206.9 MiB、总工作集约 358.8 MiB，记录为 `artifacts/drop-performance-live-before.json`。两次采样不在同一时刻，运行时长、分区与文件状态未控制，只能确认当前观测差距，不能据此断言同场景倍率或新版本表现。

加载模块 `artifacts/xz-live-modules-20261026.json` 确认小智使用 DuiLib64、DUIThink、XZSkinMgr、GDI+，也加载 D2D/DWrite/D3D11；列表没有 coreclr、PresentationFramework 或 wpfgfx。不把 DLL 映像大小解释成实际物理内存，不据模块名称推断精确绘制算法。

窗口工具第一次初始化超时；重试列出窗口成功，但没有小智桌面分区。按工具流程尝试获得小智可操作窗口时返回 `Computer Use app approval timed out`，没有继续输入。菜单、折叠、搜索、刷新及拖入的实时交互本轮均未成功验收，不提供虚构毫秒数；没有修改小智文件、分组或设置。

## 可落实到格序的改进

1. **减少事件等待与全量目录读取。** `DesktopChangeMonitor` 每 200 ms 检查待处理事件，因此外部桌面变化存在 0–200 ms 的调度等待；这不是内部分组拖入的必经路径。`DesktopCatalog.ReadAsync` 仍读取整个视图，存在分组时还会枚举桌面目录，并为项目取属性和身份。建议首个事件立即排队、后续突发事件合并；再按稳定文件身份处理增量，保留低频完整校验和漏事件恢复。验收需分别记录事件到刷新排队、目录扫描、界面提交耗时，不能只缩短定时器。
2. **共享已经解码的图标。** `IconProvider` 已按扩展名共享 PNG 字节、合并提取请求，且有 512 条上限；但每个 `ItemViewModel.LoadAsync` 都新建并解码 `BitmapImage`。建议在 App 层按图标缓存键和尺寸共享冻结图像，后台解码后给界面引用；快捷方式、可执行文件和独立图标保持独立键。当前代码已 Freeze，并非完全没有图标缓存。此优化减少重复解码和图片对象，不能承诺单项就节省约 100 MiB。
3. **让无变化刷新彻底停止传播。** 上一轮已消除文件属性的重复通知和相同状态写盘，但 `WorkspaceViewModel.RebuildPanels` 仍通知所有分区的 X/Y/Width/Height，并触发 LayoutChanged；会继续进入分区位置更新。建议只通知实际变化的字段与分区，同时保持原生恢复和首帧检查。
4. **区分界面首用成本和长期内存。** 菜单现在每次创建 ContextMenu，但仅 4 个项目；代码中没有菜单打开前同步读盘或 Shell 枚举的明确证据。先测输入排队、构建和首帧分别耗时，再决定是否复用菜单。内存下一轮应拆分空进程、单分区、多分区、图标加载、反复折叠/展开后的私有工作集及提交量；已有列表虚拟化、独立图标 STA，不重复建设。若基础绘制成本确实主导，再用单分区原生绘制原型比较，而非直接重写产品。

前三项是本次代码检查找到的格序优化机会，不是已经证实的小智内部实现。本轮只增加诊断证据和建议文档，没有修改或重新发布产品代码。

WPF 官方依据：保持 UI 线程工作短小可提高输入响应，见 [Threading Model](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/threading-model)；冻结资源及避免无用对象存活见 [Optimizing Performance: Object Behavior](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/optimizing-performance-object-behavior)。
