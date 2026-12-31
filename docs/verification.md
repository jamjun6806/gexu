# 智能划分预览单一呈现修复（2026-12-31）

针对实机反馈「把系统图标拖回桌面后打开智能划分预览，桌面和待整理预览列表同时出现重复图标」完成修复，确保预览期间同样遵循单一呈现契约：

- `SmartPartitionPreviewViewModel` 维护 `_rowIds` / `ContainsItem`；`WorkspaceViewModel` 提供 `PresentedItemIds()` 与 `IsPresentedInPanel()`，`NativePanelSession.Groups()` 与 `SurfaceWindow.SyncItems()` 统一复用，预览打开/取消/调整设置时同步派发 `LayoutChanged`。
- `PanelControl.xaml` 的 `SmartPreviewList` 行模板补齐 `Item.IsNativePending` 透明与禁点触发器（位于 `IsSkipped` 之后，优先级正确），确保原生侧完成收起确认前不双份渲染。
- 经本机 Codex CLI 独立审查并修复关键边界：
  - `P1-1`：`PanelViewModel.FinishDragCollection(commit: true)` 统一处理离开待整理时取消预览并同步 `NotifyInboxState()`，避免拖拽悬停切签后残留隐藏桌面图标的预览状态。
  - `P2-1`：`NativeShellItems.ApplyAsync` 改用旧新集合并集预写恢复日志，仅在 `_bridge.Reconcile(desired)` 成功后提交 `_groups = desired` 并收缩日志，避免 Explorer 返回 `busy` 时目录补读名单提前失真。
  - `P2-4`：`DesktopCatalog.Enumerate` 区分 `S_FALSE` 与失败 HRESULT，失败时抛异常放弃半份快照。
  - `P3-1`：`PanelViewModel.ToggleCollapsed` 与 `RefreshInboxSuggestions` 在宿主折叠时取消预览，防止折叠后预览内容与桌面图标同时不可见。
- 未专项改动（已在文档中如实注明）：`P2-2`（托管 `path:` 回退身份与 NativeBridge `file:` 协议对齐，涉及 C++ 协议变更）与 `P2-3`（预览开启期间回收站行暂不提供直接打开/拖放入口，取消或确认后即恢复）。
- 回归与构建：Release `scripts/build.ps1`（0 警告 0 错误）与 Debug `scripts/test.ps1 -UI`（exit 0、0 警告，新增 `SessionLifecycleChecks` 覆盖预览 `IsNativePending` 门控、收起不写正式归属、取消还原、保持原位确认还原、拖拽悬停切签取消与折叠取消，未切换用户输入桌面）。
- 双机同步结果（`Organizer.dll` SHA-256 `A90209A20D41B847A5BB1DF73472A4B21561CE06B30CAC7EF95FDBE6F29BAA99`、`Organizer.Windows.dll` SHA-256 `EF2F553AFD3D97E7F6884009C4271C6D59ABBBD117B7629E24892FE8EE7D0273`）：
  - 二号机（独立包）：`Organizer` PID `44284`、`Organizer.Recovery` PID `33172`、`explorer` PID `13880` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`，无 `organizer.log` 错误。
  - 初号机（轻量包 7 文件完整同步）：`Organizer` PID `23568`、`Organizer.Recovery` PID `37816`、`explorer` PID `13660` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`（3 分区 8 分类完整保留）；临时私密 Gist 已删除并核实不存在。

# 智能划分分区内去向预览（2026-12-31）

将「智能划分」由直接移动图标改为**分区内预览确认制**：点击「待整理」顶栏 `智能划分 (N)`、分区菜单「智能划分桌面」或托盘/快捷菜单「智能划分桌面」后，在「待整理」分区内展开 `SmartPreviewBar` 与 `SmartPreviewBody`（与 `ItemBody` 同级），按目标分区顺序预先展示每一项的预计去向胶囊（`→ 系统 / → 开发 / → 软件 / → 文件`、`留待整理 ▾`、低把握 `猜:某某`）以及顶部去向筛选胶囊；确认前不改动任何桌面图标归属，支持逐行改选目标分类、留在待整理（系统对象除外）或「保持原位」，点击「确认划分 (M)」才批量归入并记住手动改选习惯。

- 经本机 Codex CLI 独立只读审查，发现 1 个 P1、6 个 P2、4 个 P3，已修复全部 P1/P2 及 P3-01/P3-03：
  - `P1-01`：预览态下窗口级（`PanelWindow` / `SurfaceWindow`）隔离 `Enter / F2 / Delete / Ctrl+A / Ctrl+C / Ctrl+V`，防止快捷键误操作隐藏 `ItemBody` 中的真实文件。
  - `P2-01`：窗口级优先处理 `Esc` 取消预览并标记 `Handled`。
  - `P2-02`：仅在当前面板承载预览（`IsSmartPreviewActive`）且切往非待整理标签时取消预览，切换其他分区标签不再误关预览。
  - `P2-03`：`TryAutoSweep` 在入口与异步读取后均判断 `HasSmartPartitionPreview`，预览期间暂停定时自动收拢。
  - `P2-04`：`WorkspaceViewModel.Dispose()` 最终保存前清理未确认直接退出残留的临时空待整理面板。
  - `P2-05`：`PanelDropFeedback` 与 `PanelControl.OnDrop` 在预览正文区统一拒绝普通文件拖放，避免预览期误改归属或创建快捷方式。
  - `P2-06`：筛选胶囊栏加 `ScrollViewer (MaxHeight=56)` 保护 `260×200` 窄面板列表空间，限制低把握提示文案与按钮文字最大宽度并省略号裁剪。
  - `P3-01` / `P3-03`：订阅预览 `FooterSummaryText` 实时同步底部 `ItemCount`；预览期间禁用搜索按钮并在点击时守卫。
- 构建与回归：Release `scripts/build.ps1`（0 警告、0 错误）与 Debug `scripts/test.ps1 -UI`（exit 0、0 警告，全部单元/原生/隔离 UI 回归含预览、筛选、改选、跳过、取消清理、确认学习习惯、撤销、`Delete` 拦截、`Esc` 取消、跨面板切标签保活、底栏实时同步与禁用搜索用例全绿，未切换用户输入桌面）。
- 双机同步结果（`Organizer.dll` SHA-256 `EE29E04F8A5172F92569782E33AEECC28C34BEBA9EA340EBA8703429421C7E2B`、`Organizer.Core.dll` SHA-256 `A5357EA1AEB8CA3D0DEDA3F5EAEAF9DAC27463174E411092C541BC00BE4881A3`）：
  - 二号机（独立包）：`Organizer` PID `44320`、`Organizer.Recovery` PID `12088`、`explorer` PID `13880` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`（2 分区 5 分类完整保留），无 `organizer.log` 错误。
  - 初号机（轻量包 7 文件完整同步）：`Organizer` PID `46128`、`Organizer.Recovery` PID `31072`、`explorer` PID `13660` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`（3 分区 8 分类完整保留），`organizer.log` 无新增错误；临时私密 Gist 已删除并核实不存在。
- 未覆盖范围：暂未专项优化 P3-02（大量冷缓存图标确认交接时改为可见行按需租约并延迟释放以规避潜在闪烁）与 P3-04（撤销时精确还原待整理内部原行序）；尚未在 `260×200` 及 125%/150% 非整数缩放实机肉眼验收长分类名换行效果。

# 分区智能划分与两级置信度归类（2026-12-30）

新增一键「智能划分」能力，支持按语义角色（`系统 / 开发 / 软件 / 文件`）将桌面散落项与「待整理」内项目做两级置信度分流：高把握项直分正式分区（如 `此电脑 / 回收站 / 电脑管家` → 系统，`Antigravity / VS Code / Docker / Claude / 微信开发者工具` → 开发，`微信 / Chrome / 腾讯会议` → 软件，唯一文档分类下的办公文档与图片 → 文件），拿不准项（陌生快捷方式、普通文件夹、压缩包、竞争文档）放入「待整理」交用户决定并记录归一化词干习惯（`stem:*`），跳过 `~$*`、`desktop.ini`、`.DS_Store`。

- 经本机 Codex CLI 独立审查并修复全部发现：编译可见性（`CategoryRole` 设为 `internal`、移除跨程序集 `index.Candidates`）、分类名优先于包含系统项判定、过滤 `chrome_proxy` 通用启动器词、跨角色中文重叠词总分封顶、ASCII 分类名整词边界匹配、`.lnk` 缓存按修改时间校验与 FIFO 淘汰、`TryReadShortcutHint` 补充容错、撤销时回收自动创建且仍为空的收件箱、`InboxBar` 改用 `WrapPanel` 防窄窗口挤压、`Ctrl+Z` 守卫改为 `TextBoxBase`、`includeSystemItems=false` 统一覆盖 `UserProfile`。
- 构建与回归：Release `scripts/build.ps1` 与 Debug `scripts/test.ps1 -UI` 均通过（0 警告、0 错误；全部单元测试、95 项隔离原生测试与全部隔离 UI 测试含新增智能划分端到端与撤销用例全绿，未切换用户输入桌面）。
- 双机同步结果（`Organizer.dll` SHA-256 `5C9DAF00EFBBB0F580E38DD50890261F50CDEDE6DADFBAD5A5DC5EC26464ED16`）：
  - 二号机（独立包）已热更新并脱离重启就绪：`Organizer` PID `37612`、`Organizer.Recovery` PID `35308`、`explorer` PID `13880` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`，双屏窗口尺寸 `待整理 (3020,0,880×1704)` 与 `文件 (3900,0,900×1704)` 精准匹配（DPI `192`），未改动用户既有分区归属。
  - 初号机（轻量包）已通过 `pending-update` 同步更新并正常重启就绪：`Organizer` PID `12296`、`Organizer.Recovery` PID `40100`、`explorer` PID `13660` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`（3 个分区、8 个分类完整保留）；临时私密 Gist 校验后已删除。
- 未覆盖范围：尚未在用户真实点击「智能划分」后验收每项分类主观满意度，也未在网络重定向桌面或云占位 `.lnk` 场景实测 `IPersistFile.Load` 耗时。

# 多显示器与混合 DPI 分区尺寸修复（2026-12-29）

在二号机（`JAM`）真实双屏混合 DPI 环境中复现用户反馈问题：拓展屏 `MONITOR\AOC2401\{...}\0002`（`\\.\DISPLAY2`，主屏，1920×1080 @ 96 DPI）+ 本机屏 `MONITOR\LEN9123\{...}\0001`（`\\.\DISPLAY1`，1920..4800 @ 192 DPI）。旧版在创建 HWND 前按目标屏自身 DPI 换算 `Left`/`Top`，导致 `待整理`（`X=550, Y=0, Width=440, Height=480`）初始落入 96 DPI 主屏，随后 `SetWindowPos` 跨屏移入 192 DPI 本机屏时触发 `WM_DPICHANGED` 二次放大，分层渲染表面膨胀为 `1760×1920` 并垫在 `文件` 下方。

本轮完成以下修复并通过独立 Codex CLI 审查（2 P1 + 5 P2 + 2 P3 发现全部修复）：
- `Organizer.Core`：新增 `DisplayInfo.Aliases`、`Panel.PreferredMonitorId/PreferredBounds`（`WhenWritingNull`，`FormatVersion` 保持 `1`），实现 `MatchDisplay`、非破坏性 `ClampToDisplays` 首选布局记忆与恢复、复制模式首启暂缓 GDI 永久升级、折叠展开不覆盖首选布局、`Validate` 校验。
- `Organizer.Windows`：`DisplayService.Read` 读取活动 PnP 硬件 `DeviceID` 并跨屏过滤重复硬件 ID；`WindowPlacement.SetBoundsDpiSafe` 实现跨 DPI 两阶段预缩放定位（预定位成功且清除 `SWP_NOMOVE`）；`DesktopHost` 统一复用。
- `Organizer.App`：未建窗前按主屏 DPI 换算 `Left`/`Top`；`SyncNativeAndLogicalBounds` 四步校准与 `OnDpiChanged` 同步（仅在屏幕/工作区变化时刷新窗口框，避免缩放回调重入）；纯移动期间锁定 `_moveLogicalOrigin` 宽高快照，取消拖动还原完整快照与绑定，无位移不清空 `Preferred*`；`WM_MOVING` 跨屏统一抓取点缩放基准；`NativePanelSession` 对 `DisplaySettingsChanged` 与本窗 DPI 变更执行 250 ms 防抖原地刷新并在锁内复查交互状态。
- 回归测试：`tests/Organizer.Tests/Program.cs` 新增 `RunMultiMonitorTests`；`SessionLifecycleChecks.cs` 新增 `CheckMixedDpiDisplaysAsync`；`UiLiveResizeChecks.cs` 水平缩放步长按 DPI 比例归一化；`scripts/test.ps1` 清理白名单补加 `mixed-dpi`。

构建、测试与双机同步结果：
- Release `scripts/build.ps1` 与 Debug `scripts/test.ps1 -UI` 均通过（0 警告、0 错误；全部 Core / 持久化 / 多屏单元测试、95 项隔离原生测试与全部隔离 UI 测试含 `mixed-dpi` 全绿，未切换用户输入桌面）。
- 二号机（独立包，`Organizer.dll` SHA-256 `9D839DA641C569A01A69423A86F225E332B3CB6A8A163166E40734C2393AF876`）正常退出并脱离重启就绪：`Organizer` PID `13688`、`Organizer.Recovery` PID `45544`、`explorer` PID `13880` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`，无 `organizer.log` 错误。真实双屏实测：
  - `待整理`（`0x80a64`）：`win=(3020,0,880x960)`、`client=(0,0,880x960)`、`dwm=(3020,0,880x960)`、`dpi=192`、`PrintWindow` 像素边界精确 `880×960`；UIAutomation 按钮严格位于 `待整理` 右边界内；数据库已平滑升级至 `MONITOR\LEN9123\{4d36e96e-e325-11ce-bfc1-08002be10318}\0001`，逻辑尺寸 `(550,0,440,480)` 不变。
  - `文件`（`0x770d48`）：`win=(3900,0,900x1704)`、`client=(0,0,900x1704)`、`dwm=(3900,0,900x1704)`、`dpi=192`、`PrintWindow` 像素边界精确 `900×1704`；数据库逻辑尺寸 `(990,0,450,852)` 不变。
- 初号机（轻量包，同 `Organizer.dll` SHA-256）通过 `pending-update` 同步更新并正常重启就绪：`Organizer` PID `33728`、`Organizer.Recovery` PID `34144`、`explorer` PID `13660` 未变，`pending-update` 已清空，`session-ready.json` 全 `true`，`workspace.db` `PRAGMA quick_check = ok`，两个分区已平滑升级至 `MONITOR\EDO4503\{4d36e96e-e325-11ce-bfc1-08002be10318}\0002`（尺寸 `(1222,0,338,992)` 与 `(862,0,360,992)` 不变）。
- 未覆盖范围：尚未在物理鼠标慢速拖拽跨 100% ↔ 200% 边界及实机热插拔 HDMI/DP 线缆时做连续肉眼帧率验收，也未实测三屏或非整数缩放（125%/150%/175%）环境。

# 电脑 2 独立版更新（2026-12-13）

Windows 11 x64 build 26300，电脑 2 从 `desktop-startup-20261128` 更新至 `gexu-20261213-034436`。使用自带 .NET 10.0.13 的版本。主程序 SHA-256 为 `2BCE3CEA7B6EDF3413191DAB82B900B9755D41628E4EEF1746EE345E16AA3D31`。更新前在临时目录验证，安装后复核 477 个文件，均与本次发布清单一致。保留 455 个哈希相同的文件，用启动器更新应用及配套文件。电脑 1 正式安装未变。

两台电脑在私有桌面使用同一独立版和默认渲染器。电脑 1 通过 405 项检查，电脑 2 通过 406 项。复测修正了两项测试环境假设。

- 电脑 2 将测试窗口高度限制为 915 DIP，原测试固定要求 992 DIP 下的 26 行全部可见且无滚动。先验证受限窗口中的列表滚动范围，再按 992 DIP 排版测试控件。连续切换 12 次，216 项在选择时和首次排版时均无空图标，顺序、图像对应和复用检查通过。选择到 WPF 空闲中位数 12.58 ms，最大 18.16 ms。
- 电脑 2 未注册 Windows 聚焦对象，Shell 解析返回 0x80070057。用系统实际支持的“此电脑”构造原生拖放数据，保留混合项目拒绝、分组和无文件移动等断言。电脑 1 验证了聚焦对象。未在电脑 2 上验证聚焦对象。

正式桌面经正常退出和启动器切换，主进程、恢复进程、分区材质、场景及原生图标接入均就绪。SQLite 快速检查通过，工作区内容一致，保留 1 个分区、4 个分类（13、15、5、7 项）及开机启动设置。原生接管前后为相同 32 项，其中 8 项的原生恢复坐标变化，退出格序后在 Windows 桌面的位置可能不同。已核对“新建分区”静态菜单命令。未测真实鼠标切换、拖放、拉伸和右键端到端延迟，未重启系统验证自启动。

# 多分类图标切换（2026-12-12）

本机当前安装 `gexu-20261212-101345`。旧版最后一个控件卸载时清空项目的 Icon，未显示的分类只能在新控件加载时取得图标。针对这个问题，增加了有总量限制的多分类首屏缓存，简化列表行模板，并让短列表在切换时复用已有控件。普通单分类和超出缓存的项目继续按需获取图标。

在私有桌面按 338 × 992 DIP、三个分类分别 26、18、10 项建立模拟分区，循环切换 12 次。测试统计从执行选择到 WPF 空闲的耗时，包括首次排版和检查控件的时间。旧版等当前页图标完成，新版等后台准备完成。每次切换都在等待界面空闲之前检查图像源。数据位于 `artifacts/tab-icons/` 各轮的 `tab-icons.json`。

| 测试 | 首次排版空图标次数 | 中位耗时 | 最大耗时 |
|---|---:|---:|---:|
| 旧版 before | 216 / 216 | 40.06 ms | 54.14 ms |
| 仅首屏缓存 cache | 0 / 216 | 33.71 ms | 58.02 ms |
| 缓存和短列表复用 slots | 0 / 216 | 8.55 ms | 27.88 ms |
| 最终安装包 sample1，日常渲染设置 | 0 / 216 | 6.97 ms | 28.95 ms |

上述空图标次数代表控件在检查时缺少图像源，不能等同于屏幕上可见闪烁的帧数。校验了每次切换的可见文件顺序、图像与项目对应关系、空位和滚动范围。切换未触发目录读取或额外原生接管，移出分组、筛选、切换网格以及退出释放图标均通过。未测程序刚启动就点击、慢速 Shell 提取、超过首屏预算的所有分类和真实鼠标到屏幕总延迟。

`scripts/test.ps1 -UI` 通过 90 项基础、10 项更新、2 项清理与包校验、95 项原生、405 项界面检查。锁定备份用例按预期产生警告。Release 构建零警告、零错误。最终包另通过 405 项界面检查。轻量 ZIP 为 954297 字节，SHA-256 为 `592F1A21361FE56C15F5AA385AC7366F979A8F4CE1B3C925193ED25E13623F0F`。

10:14:34 原启动器应用更新并就绪。主进程 35664，恢复进程 41444，Explorer 保持 14700，原生租约 79 项。安装目录程序与 ZIP 逐文件一致，更新前后数据库 quick_check 通过，工作区字段全部一致，保留 2 个分区、7 个分类和 95 条归属。实机仅核对安装、接管和工作区，未操作用户实际分类。

# 左右拉伸跟手性（2026-12-12）

该轮版本 `gexu-20261212-065005`。原问题集中在快速左右拖动后按住不动的阶段。用 200% 缩放、338 × 992 的三分类分区和 10 个模拟项目回放，其中 4 个设为 38 字长名。排查中看到分区宽度从 338 变为 358 DIP、行宽属性目标为 330 DIP 时，实际行宽仍为 310 DIP。修复行宽后测试在拉到 380 DIP 处停住，发现隐藏的 WPF 根窗口还会引入 338 DIP 的旧布局裁剪。仅在拉伸期间改用当前分区尺寸限定画面，交还时恢复默认裁剪。

两侧各连续回放 15 次变宽、变窄及反向操作，每次检查可见窗口位置和文件行宽。左侧停在 380 DIP，右侧停在 314 DIP。到达目标后重复发送同尺寸通知并等待 80 ms，两个方向均无追加画面，和目标尺寸完整重绘的差异均为 0 像素。松手后没有额外提交或位置跳动。另测了按下点偏移和对边固定。证据在 `artifacts/edge-check/` 下的 `before`、`trial12` 和 `sample1`。

| 单次更新（毫秒） | 窄列表中位 | 窄列表最大 | 超过 16.67 ms | 宽列表中位 |
|---|---:|---:|---:|---:|
| 修改前发布构建 | 13.96 | 35.41 | 7/30 | 7.02 |
| 修改后发布构建 | 14.97 | 17.65 | 4/30 | 7.02 |
| 最终安装包，默认渲染 | 14.95 | 20.50 | 6/30 | 7.05 |

前两行使用隔离测试器的默认测试配置，旧版最后一步回原位，新版停在不同宽度。最后一行使用日常渲染设置。此次改善主要是保证画面和目标宽度同步。样本中窄列表中位耗时略有增加，不能保证每帧都能在 16.67 ms 内完成。私有桌面回放使用 WM_SIZING 和真实窗口定位，没有注入物理鼠标操作，未直接测量鼠标到屏幕的总延迟。

`scripts/test.ps1 -UI` 通过 90 项基础、10 项更新、2 项清理与包校验、95 项原生和 399 项界面检查。锁定备份场景有预期警告。Release 构建零警告、零错误。轻量包 946600 字节，SHA-256 为 `D48E57C191330942D12AE5570E44F6F131152D246590B4989BC90395655C0F8D`，安装包单独跑完 399 项界面检查。

06:50:56 通过原启动器应用更新后就绪。主进程 4132、恢复进程 18716 正常响应，Explorer 仍为 14700，原生租约 79 项。逐文件比对安装目录与 ZIP 通过。更新前后数据库 quick_check 通过，工作区全部字段一致，包括 2 个分区、7 个分类、95 条归属。保留用户锁定状态，未在用户桌面上解锁或拖动分区。

# 列表缩放、菜单和图标按需加载（2026-12-12）

该轮版本为 `gexu-20261212-061706`，下文 `053916` 是该轮对照版本。运行 `scripts/test.ps1 -UI`，90 项基础、10 项更新、2 项清理与包校验、95 项原生、390 项界面检查通过。锁定备份用例出现预期的轮换警告。Release 构建零警告、零错误。离线轻量 ZIP 为 941606 字节，SHA-256 为 `A838EBE1A9FD7568D4BB35EAD89A302BE3B27F2A8621AC25AEF61CCF4541EDFC`。

通过 stage-update 和本机原启动器更新。旧会话正常退出后备份数据库。06:19:56 新会话就绪，主进程 19696、恢复进程 51628，Explorer 仍为 14700。分区画面、材质和原生接入信号均已就绪，桌面租约含 79 项。更新前后数据库 quick_check 通过，工作区全部字段一致，保留 2 个分区、7 个分类和 95 条归属记录。安装文件与 ZIP 逐一比对通过，本次更新产生的 18 个回退文件与旧包一致。未移动或删除桌面文件。验证后清理本轮生成的测试库、截图、展开目录及可还原的构建工具，保留时序和报告于 `artifacts/perf-upgrade/`。

## 同机交互对照

用私有桌面测试器以默认渲染运行最终发布文件，三轮各通过 390 项。下表单位为毫秒。各行独立计时，缩放两行有重叠。

| 操作 | 样本数 | 旧版中位 | 新版中位 | 新版 P95 | 新版最大 |
|---|---:|---:|---:|---:|---:|
| 180 项列表单图标插入至 WPF 空闲 | 18 | 4.049 | 3.883 | 5.331 | 5.331 |
| 内存目录无变化刷新 | 24 | 0.065 | 0.050 | 0.872 | 1.320 |
| 分区操作菜单打开至调度空闲 | 24 | 25.894 | 16.340 | 24.296 | 25.110 |
| 左边框尺寸更新调用 | 24 | 30.861 | 6.918 | 11.257 | 13.732 |
| 原生位置生效至新画面提交 | 24 | 18.926 | 5.598 | 10.215 | 12.620 |

200% 缩放下，尺寸更新超过 16.67 ms 的次数从 24/24 降到 0/24。760 次标题栏位置观测最大偏差为 0。横向缩小和放大、338 × 992 窄长列表纵向缩小和放大与完整重绘逐像素一致。长文件名和滚动溢出场景验证回退。每轮 8 次刷新及菜单操作合计分配从约 650 万字节降到约 150 万字节。插入测试不包含鼠标、OLE、Explorer 和原生交接。未测显示器实际帧率。

## 真实桌面与资源

两扇分区窗口交替接收 600 次 WM_NULL，中位 0.815 ms，P95 为 1.423 ms，最长 2.350 ms，零超时。此项只测消息响应。另用 6 个独立 STA 进程只读构建 Explorer 经典背景菜单，每轮 7 次，42 次均只有一个格序入口。各轮首次查询分别为 324.39、15.62、21.44、94.08、16.81、20.43 ms。后续 36 次中位 15.61 ms，另计绑定中位 7.33 ms。首次存在长尾。本次沿用格序静态命令，未改其他 Shell 扩展。未测 Windows 11 第一层菜单从物理右击到可见的耗时，尚不能确定首次慢的原因。

真实会话另采样 90 秒，CPU 按 16 个逻辑处理器归一。主程序平均占用 0.0163%，约一秒采样最高 0.194%，恢复进程无可测增量。两进程合计专用工作集 121.70 → 122.29 MiB，私有提交量 156.09 → 156.93 MiB，末次含共享页的工作集简单相加约 273 MiB。旧版同口径末次专用工作集 145.17 MiB、平均 CPU 0.0152%。两次采样距启动时间不同，无法据此判定长期内存或 CPU 改善。

隔离密集界面测试每 200 ms 采样，三轮平均整机 CPU 占比 5.88%～6.08%，私有提交量最高 387.5 MiB，总工作集最高 525.6 MiB。峰值高于旧版，新套件增加了逐像素完整参考帧等检查，负载不同。未验证长时间运行、多屏及不同 DPI 之间切换时的实际体感。

# 轻量版交互及资源复查（2026-12-12）

复查对象为本机安装的 `gexu-20261212-053916`。正式会话始终是主进程 33640、恢复进程 60996。未重启应用或 Explorer，未操作用户文件或修改桌面配置。原始时序和汇总见 `artifacts/performance-1212/`。同日早先的构建与切换过程另见下文。

## 日常会话

未主动施加交互的 90 秒内每秒采样 CPU、工作集、提交量和句柄，每约 15 秒取一次专用工作集。CPU 按进程 CPU 时间增量除以经过时间和 16 个逻辑处理器计算，限格序与独立恢复进程，不包含 DWM 或 Explorer。

| 进程 | 平均 CPU | 约一秒采样最高 CPU | 专用工作集起止（MiB） | 私有提交量起止（MiB） | 句柄起止 |
|---|---:|---:|---:|---:|---:|
| 格序 | 0.0152% | 0.194% | 143.69 → 140.99 | 177.99 → 178.73 | 1263 → 1241 |
| 恢复进程 | 无可测增量 | 无可测增量 | 4.20 → 4.18 | 6.62 → 6.57 | 212 → 212 |

短样本内未见持续增长。末次两个工作集直接相加约 319 MiB，包含共享页及可能重复计数的页。另在两扇可见分区窗口间交替发送 600 次 WM_NULL，每隔约 100 ms 发送一次。中位数 0.864 ms，P95 为 1.502 ms，最长 2.731 ms，无超时。采样结束时两进程合计专用工作集约 143 MiB。该指标只看消息循环响应，不能说明操作已经绘制完成。未覆盖长时间运行、多显示器、高频切换或大量不同图标的长期缓存行为。

## 交互

用项目的私有桌面测试器启动当前安装程序的默认渲染模拟模式，以独立数据运行三轮，每轮 373 项通过。测试器增加了 200 ms 间隔的进程采样。每轮约 18 秒，平均整机 CPU 占比 6.26%～6.34%，私有提交量最高约 358 MiB，总工作集采样最高约 491 MiB。这组数据包含启动、密集渲染、截图和检查的开销，不代表常驻或单次拖动占用。

| 操作 | 样本 | 中位耗时 | 最大耗时 |
|---|---:|---:|---:|
| 180 项列表单图标插入至 WPF 空闲 | 18 | 4.05 ms | 5.50 ms |
| 内存目录无变化刷新 | 24 | 0.065 ms | 4.69 ms |
| 分区操作菜单打开至调度空闲 | 24 | 25.89 ms | 37.18 ms |
| 左边框尺寸更新调用 | 24 | 30.86 ms | 39.39 ms |
| 位置生效至新画面提交 | 24 | 18.93 ms | 23.34 ms |

200% 缩放下，24 次尺寸更新均超过 16.67 ms，其中 7 次超过 33.33 ms。最后两行有重叠，不能相加。查看 `LiveResizePresentation.Present`，含起始帧的 27 次画面提交中，布局测量、排列和位图绘制合计占呈现耗时约 81.8%。750 次标题栏位置观测最大偏移为 0。优先检查连续缩放中的整区重复绘制，保留边框、文字、按钮和画面同步要求。上述数据并非显示器实测帧率。

在三个新 STA 探针进程中复用项目的桌面视图查询代码，每轮只读构建 7 次当前 Explorer 的经典背景菜单。首次 QueryContextMenu 分别为 87.38、89.58、103.06 ms。后续 18 次的中位数 17.52 ms，另计绑定中位数 9.00 ms。每次仅有一个格序新建分区入口。未调用菜单命令，未测 Windows 11 第一层菜单、弹出动画、真实鼠标到显示总时间或真实文件拖入的 OLE 与 Explorer 交接。独立探针的首次调用不等同于 Explorer 内每次右键，未确定具体扩展的耗时归属。

# 轻量发布、离线恢复与本机切换（2026-12-12）

默认包 `artifacts/Gexu-0.1.0-win-x64.zip` 为 928,044 字节，SHA256 为 `DEEC88C02A5C6068CEF0FDE8402CF2A47F08003F163D4EC5225403C4761D8506`。轻量安装需要 x64 .NET 10 桌面运行时。独立包可用 `scripts/package.ps1 -SelfContained -Offline` 按需重建，不随工作区保留第二份运行时。

## 冷启动构建和测试

- 暂存原工具后，从本机离线归档自动还原 .NET SDK 10.0.402 和 Zig 0.15.2。校验归档 SHA256、相对路径及每个文件的 SHA256，再执行 `scripts/test.ps1 -UI`。90 项常规、10 项更新、2 项清理与恢复、95 项原生和 373 项 WPF 检查均通过，共 570 项。成功后本轮临时样本已自动清理。
- 更新测试包括部分复制失败时还原原程序、锁定旧备份、硬链接、目录联接和陌生文件保护。锁定文件测试预期会输出一次轮换警告。Release 构建 0 警告、0 错误。临时目录安装轻量包后使用默认渲染模式再跑 373 项界面检查，全部通过。180 项列表的 6 次重新插入中位数为 2.96 ms，仅计至 WPF 空闲，不包含实际鼠标、Explorer 交接及屏幕合成。
- 验证了轻量包和独立包之间的增量更新会被拒绝。轻量包从 ZIP 恢复后在模拟安装目录执行更新，18 个文件与实际安装目录一致。独立包离线重建后，与前版比对的 454 个运行时文件全部一致。临时包和展开目录均已清理。
- 本机离线索引位于 `.tools/cache.json`。保留其中引用的六个文件即可离线恢复开发工具及独立打包依赖。诊断工具可用 `. ./scripts/tool-cache.ps1` 后执行 `Restore-CachedTool diagnostics` 恢复。检查日志见 `artifacts/lean-*.log`。

## 本机结果与回退

原程序正常退出并释放租约后备份数据库。只替换已核对的程序文件，保留原路径、便携模式、数据和桌面入口。新进程 33640 和恢复进程 60996 均加载系统 .NET 10.0.16，Explorer 14700 未重启。分区材质、首帧、原生交接就绪，79 个有效图标已接管。切换前后 SQLite 快速检查正常，完整工作区内容一致，包含 2 个分区、7 个分类、95 条归属和开机启动设置。证据、切换前数据库及界面样本见 `artifacts/lean-1212/`。

安装目录 `update-backups` 中保留的两份旧版程序均使用自带运行时。若需手动恢复，先在空目录重建同版本的独立包并核对运行时，再用目标备份的 18 个文件覆盖该独立包的 app 目录。确认独立环境能启动后，等原进程正常退出并释放租约，再切换程序。保留原数据目录和启动配置，禁止用测试数据库覆盖个人布局。切换运行模式不能直接套用增量更新。本轮未演练真实桌面回滚、重启 Explorer、重启 Windows 或多显示器切换，也未在使用者的文件上模拟拖放。

## 历史资料

本轮移除了先前归档的 9,741 个旧测试样本及临时日志。另将 158 组带测试报告的验收资料按原路径归入 `artifacts/history/evidence-1212.tar.xz`，8,450 个文件逐项校验通过，清单见同目录 `evidence-1212.json.gz`。下文历史记录中的原路径可能已收进该归档。查阅时先用 `Get-FileHash` 对照 `evidence-1212.sha256`，再用 `tar -xf artifacts/history/evidence-1212.tar.xz -C <新建的空目录>` 解压。

# 首轮工作区清理和可恢复性（2026-12-12）

本轮只调整工程脚本、文档和本机存储。清理前记录了 739 个文件的 SHA256，复核时仅 6 个原有脚本发生预期变化。应用源码、安装程序、已安装程序文件和独立 Git 副本均保留。格序、恢复进程、Explorer 均响应，当前安装目录没有待应用更新。未重装、重启或在用户桌面操作图标。

## 验证范围

- 清空编译缓存后运行 `scripts/test.ps1 -UI`，常规检查 90 项、更新 3 项、清理与恢复 2 项、隔离原生界面 95 项、隔离 WPF 界面 373 项通过。清理与恢复脚本另在 Windows PowerShell 5 和 PowerShell 7 验证。脚本默认预览，测试覆盖同大小文件修改、保留仓库、拒绝错误校验值和按需解压。
- `scripts/build.ps1 -Configuration Release` 完成，0 警告、0 错误。曾出现编译服务器持有临时文件的情况，现已对构建与发布禁用共享编译，原生构建及测试退出时还原 TEMP 和 TMP。
- 清除展开的运行时依赖后，通过 `scripts/package.ps1 -Offline -OutputDirectory artifacts/cleanup-verify-1212` 在独立目录打包。ZIP 校验通过，构建清单中的程序和原生桥哈希匹配。与现有包比较，app 下 476 个文件中 474 个内容一致，差异为新构建清单和原生桥的时间戳及构建标识。复测用发布副本已清理。
- 首轮清理时的独立包 SHA256 为 `23F77B116F09B0331F70D1D9146FF92F4D6C05EA16C1876697F00417648A62BE`。修正了旧校验文件。删除已验证的展开副本后，在模拟安装目录准备更新，自动解压得到的 18 个更新文件与 `artifacts/interaction-live-1212/ready.json` 一致。后续已切换为本文开头的轻量包。

日志位于 `artifacts/cleanup-1212-final.log`、`artifacts/cleanup-1212-release.log`、`artifacts/cleanup-1212-offline.log`。开发工具目录启用 NTFS 透明压缩。空间快照按文件长度和 Windows GetCompressedFileSizeW 统计，不含目录和文件系统元数据。

按用户要求，首轮历史归档中的 58 份更早的更新备份（1,039 个文件）已删除。

# 桌面拖入与空白处右键（2026-12-12）

本机已应用 `desktop-interactions-20261212`。格序正常退出、旧租约释放后备份数据库，再由原启动器更新。18 个文件与清单哈希一致，Explorer 进程未重启，格序和独立恢复进程均响应，首次交接 79 个有效图标后生成就绪记录。对比更新前后及临时文件测试后的数据库，2 个分区的布局、7 个分类、95 条已保存的归属及开机启动设置一致。比较结果在 `artifacts/interaction-live-1212/comparison.json`，备份在同目录的 `before.db`。

## 分区插入

同一私有桌面测试在 180 项列表中移出第 6 项，再插回原位置，重复 6 次。记录从调用 Assign 到 WPF 调度队列进入 ContextIdle 的耗时。统计通知次数时包含移出和插回，计时时只统计插回。改动前后的 Debug 样本都使用软件渲染。

| 样本 | 列表通知 | 标签通知 | 插入中位数 |
| --- | ---: | ---: | ---: |
| 改动前 | 2166 | 24 | 33.57 ms |
| 改动后 | 12 | 0 | 4.39 ms |
| 发布包默认渲染 | 12 | 0 | 3.45 ms |

样本依次在 `artifacts/interaction-before-1212/`、`artifacts/ui-test-4b9973a4556e4b99bb0ac3966121c00e/`、`artifacts/interaction-package-ui-1212/` 的 `ui-single-insert.json`。计时不包含鼠标输入、OLE、Explorer 交接或最终屏幕合成。连续 32 次同目标悬停只查 4 次格式、读取 0 次载荷，改变允许操作和离开后重新进入均重新判定。

在当前用户桌面创建一个自动清理的临时文件，用安装版程序集读取实际目录和 Shell 文件拖放数据，在独立内存工作区完成 6 次导入和移出。核对文件身份、大小及临时文件清理，结果见 `artifacts/interaction-live-1212/import-result.json`。没有向真实分区注入鼠标事件。桌面操作工具未列出原生桌面和分区窗口，未测量实际松手到正式分区显示图标的总延迟。

## 桌面空白处的系统菜单

通过 `Organizer.Tests.exe --menu-readonly --timing` 获取当前真实桌面的背景菜单，每轮重新启动探针并连续构建 7 次。仅统计 QueryContextMenu，不含定位桌面、获取接口、弹出或菜单动画。更新前一轮的首次调用 217.29 ms，后 6 次中位数 15.22 ms。更新后四轮首次调用依次为 116.74、93.72、17.04、16.50 ms，其余 24 次中位数 16.11 ms。缓存和负载有波动，无法据此认定连续右键提速或将首次差异归因于单项修改。原始数据为 `artifacts/menu-before-1212.jsonl`、`artifacts/menu-after-1212.jsonl` 和 `artifacts/interaction-live-1212/menu-repeat-*.jsonl`。

已确认旧格序动态菜单关联退出，静态命令指向当前安装及原数据目录。经典菜单有且只有一个“新建分区”，原有查看、排序、刷新、显示设置等仍在。未点击该命令、未测 Windows 11 第一层菜单和物理右键到菜单可见的总耗时，未更改第三方菜单、系统动画或资源管理器设置。

## 回归

首次回归发现直接由服务创建分区再赋予图标时，新增分区未进入显示集合。已修正同步逻辑并完整重跑。`scripts/test.ps1 -UI` 通过 90 项规则与系统检查、3 项更新检查、95 项私有原生检查和 373 项界面检查。Release 默认渲染与独立发布包默认渲染均通过 373 项界面检查。见 `artifacts/interaction-final-1212.log`、`artifacts/native-test-84a2fe09ab5e4ee59ed0120e743e4876/native-probe.json` 和 `artifacts/interaction-package-ui-1212/smoke.json`。没有执行完整卸载或在其他 Windows 设备上测试。

---

# 分区启动时窗口定位被拒绝（2026-11-28）

本机 00:46 和 01:02 两次启动均在 `DesktopHost.Attach` 的 `SetWindowPos` 调用收到 Win32 错误 5，未进入图标交接。同一桌面上的隐藏窗口探针验证了部分参照窗口会返回错误 5，并确认用 `HWND_BOTTOM` 可以将自己的窗口放在 `Progman` 正上方。原日志未记录当时使用的参照窗口。

首次定位遇到错误 5 时，用 `HWND_BOTTOM` 重试并检查分区确实紧邻桌面上方。重试失败或层级不符时结束会话并保留原生桌面。`scripts/test.ps1 -UI` 通过，规则与存储 84 项、更新 3 项、隔离原生 95 项、隔离 UI 364 项。

通过原安装启动器应用 `desktop-startup-20261128`，18 个文件与更新清单一致。01:20 真实桌面报告就绪，72 个当前有效分组图标完成交接，两个分区窗口在原生桌面上方，原生图标窗口保持可见。恢复进程在运行，Explorer 未重启，错误日志未新增记录。2 个分区、7 个分类和 84 条保存的归属与更新前一致。数据库备份和验证结果位于 `artifacts/desktop-startup-20261128-012018/`。未在发布版启动时强制构造被拒绝的参照窗口，亦未扩大至其他桌面配置。

同日 11:57（北京时间）在第二台 Windows x64 设备 `Jam` 首次安装此版本。局域网传输后核对了压缩包和安装后的 Windows 适配器哈希。首次运行报告真实桌面就绪，独立恢复进程在运行。该机的快捷方式接口直接保存中文文件名时失败，改用英文临时文件名保存后改名，并核对「格序」快捷方式指向刚安装的程序。使用该设备的新配置，未迁移其他设备的分组数据。

---

# v9 右键与改名延迟排查（2026-11-18）

用户确认 v9 可以改名，但右键菜单出现和提交新名称都慢。代码核查发现原生右键会经过 NM_RCLICK，而 v9 只覆盖 WM_CONTEXTMENU；编辑结束后的待处理过滤也可能依赖 500 ms 看护再次唤醒。v10 补齐右键通知栈保护、在编辑控件销毁后重新唤醒过滤，并在完整可见 PIDL 集合未变化时跳过文件身份扫描。目录数据源不再对不在原生视图内的对象查询 Explorer 位置。

`scripts/test.ps1 -UI` 通过，原生 94 项（`artifacts/native-test-1782bc582e234ab6821a3aff62c31efb/native-probe.json`）、UI 364 项（`artifacts/ui-test-79ace5eca4fa4992833474ef1f547411/smoke.json`）。补充相同数量但 PIDL 因改名变化时仍核验身份的检查后，原生 95 项通过（`artifacts/rename-latency-native-final/native-probe.json`）。覆盖右键通知中的嵌套消息循环不修改模型、结构通知风暴在 PIDL 集合不变时不扫描文件，以及关闭 500 ms 看护后实际输入改名仍提交并恢复已过滤画面。

真实桌面只读计时：73 个分组身份，75 个有效目录项目，三次新目录读取为 187.30/14.38/12.61 ms；旧数据源循环中 87 次不存在的图标位置查询合计 10.52 ms（`artifacts/rename-latency-catalog.json`）。这部分冗余开销不足以单独解释用户的明显等待，不将其当作已证实的全部原因。私有视图改名提交至绘制的样本从 53.60 到 194.75 ms 有波动，不用这些小样本宣称实机端到端提速比例。尚未执行用户真实文件改名或测得真实菜单从点击到出现的延迟，实机手感仍需确认。

发布版独立 UI 校验第一次在原有 45 秒上限结束，截止前仍产出渲染及交互结果且无错误记录；整套 UI 校验上限改为 90 秒、原生套件保持 45 秒后复测通过 364 项（`artifacts/rename-latency-release-retry/smoke.json`），不将首次超时算作通过。正常停止旧进程并备份数据库后更新启动：主进程 61864、恢复进程 62676，Explorer 62088 中确认 v10 broker；18 个更新文件哈希一致，2 个分区、7 个分类元数据前后相同。证据见 `artifacts/rename-latency-delivery.json`、`artifacts/rename-latency-native-live.json`、`artifacts/rename-latency-metadata.json`，备份为 `artifacts/rename-latency-before-install/workspace.db`。

---

# v8 改名提交与图标闪现回归（2026-11-18）

用户反馈 v8 下右键延迟、改名时分组图标闪回原生桌面，名称未成功提交。v8 在编辑框存在时不执行过滤，但仍允许未过滤的原生模型绘制，留下可见回归；编辑框关闭后也没有覆盖 Shell 改名通知栈。现 v9 将自动扫描移出 WM_PAINT，待过滤时保留已过滤画面，在 Shell 改名和菜单处理回调返回后再处理原生模型。

新增私有视图回归：编辑框打开时重新加入已分组图标，验证不绘制该未过滤帧，输入新名称并发送回车到私有编辑控件，检查真实文件名称和内容，再覆盖原有直接 Shell 改名回归。原生 89 项通过（`artifacts/native-test-ed02c28536de4454889967914ac8d759/native-probe.json`）。同轮 UI 检查超时，单独重试通过（`artifacts/rename-frame-ui-retry/smoke.json`）；不把首次超时当作通过。真实用户右键菜单延迟及桌面效果需用户再次确认。

补测时发现私有 Shell 相对 PIDL 被当作桌面绝对路径，误将一个 `unchanged-1` 测试文件放到桌面；已核对创建时间、内容及长度后删除，测试改为仅在其自身目录还原文件。

发布版隔离 UI 364 项通过（`artifacts/rename-frame-release-default/smoke.json`）。安装后进程 60772、恢复进程 61204 就绪，Explorer PID 62088 中确认 v9 broker，18 个更新文件哈希核对通过；2 个分区、7 个分类的元数据在重启前后相同（`artifacts/rename-frame-delivery.json`、`artifacts/rename-frame-metadata.json`）。未执行用户真实桌面文件改名。

---

# 未分组文件改名引发桌面挂起排查（2026-11-17）

Windows 在 20:55 至 20:56 记录 Explorer 的 AppHangTransient/AppHangB1；格序随后在 20:56:15 和 20:59:02 的桌面对象发现处报空引用，原生恢复报连接失效并退出。可以确认 Explorer 挂起及重启后连接失效的顺序；挂起转储目录无读取权限，未取得故障线程栈，不能把具体死锁栈视为已证实。代码中 NAMECHANGE 会使原生桥接层在 WM_PAINT 期间全量扫描并可能修改 Shell 模型，存在与行内改名处理重入的风险。

v8 忽略图标数量不变的纯名称通知，Shell 改名编辑框存在时推迟原生模型变更；同时修复 Explorer 重建期间桌面浏览器返回空对象造成的空引用。私有 Shell 视图中验证 100 次纯名称通知不扫描、行内编辑期间同步返回 busy、绘制保留编辑框、结束编辑后恢复，以及 8 次未分组文件的真实 Shell 改名保持内容和分组过滤；继续验证已分组文件改名和还原。测试没有改名用户桌面文件或重启用户 Explorer。

最终 `scripts/test.ps1 -UI` 通过：原生检查 88 项（`artifacts/native-test-2849e88ecf404181a4a8cafc2a1916e0/native-probe.json`），UI 检查 364 项（`artifacts/ui-test-aced9727d5c648b18b84660d56a56e53/smoke.json`）。实际用户环境是否完全消除原挂起仍需实机验证。

发布版隔离 UI 检查 364 项通过（`artifacts/desktop-rename-release-default/smoke.json`）。正式安装启动后进程 46600 与恢复进程 20440 就绪，实际 Explorer PID 62088 中确认有 v8 broker，18 个更新文件与清单一致；2 分区、7 分类、80 条保存归属在更新前后保持一致（`artifacts/desktop-rename-delivery.json`、`artifacts/desktop-rename-metadata.json`）。没有操作真实桌面文件改名或重启用户 Explorer。

---

# 拖动悬停分类标题（2026-11-08）

文件或系统图标悬停分类标题约 600 ms 后切换临时预览，取消或离开分区恢复原分类，成功放置后保存目标分类。隔离检查覆盖延迟前不切换、标题命中、连续切换、保存状态和文件归属不变、释放取消、移动出分区、分类标题拖动排除、异步放置期间保持预览、失败回退及成功放入；输入由测试模拟处理逻辑，不向用户桌面注入鼠标。`scripts/test.ps1 -UI` 通过，隔离 UI 364 项（`artifacts/ui-test-9396d1c3f0ce4c6ea760acb1b8ed6416/smoke.json`），实际 Explorer/触控板拖放仍需实机确认。

发布版隔离 UI 检查 364 项通过（`artifacts/drag-tab-hover-release-default/smoke.json`）；正式安装正常重启，进程 2988 和恢复进程 47112 就绪，18 个更新文件与清单一致，分区数据库重启前后哈希一致（`artifacts/drag-tab-hover-delivery.json`）。

---

# 替换后的桌面快捷方式拖入（2026-11-08）

用户报告 Docker Desktop 快捷方式不能加入分区。只读 Shell 探针确认当前路径和拖放数据使用身份 `file:500F435B:005500000003E86E:01DD6F0A85E57C35`；数据中同一路径另有两条失效旧身份仍属于分类。旧代码仅按路径取第一条记录，可能把拖放分配给失效身份而不显示当前文件。现匹配路径时重新查询当前文件身份，只选有效且身份一致的记录；身份尚未进入目录快照时按当前身份接入，保留原元数据，异步拖放在等待前回报安全的 Link/Copy。隔离检查覆盖刷新前替换、刷新后旧身份失效、文件内容保留及拖放顺序；不自动改动用户的分类，仍需用户再次拖放验证。

初次运行回归时，旧测试将同一真实文件路径与虚构身份混用，意外创建了一个记事本测试快捷方式；已核对创建时间、目标和长度后删除。后续测试改用真实文件身份和不写用户桌面的 Shell 替身。最终 `scripts/test.ps1 -UI` 通过，351 项隔离 UI 检查（`artifacts/ui-test-61eba201ddff484584cd54b902d9119c/smoke.json`），84 项常规检查通过。

发布版隔离 UI 检查 351 项通过（`artifacts/replaced-shortcut-release-default/smoke.json`）；正式安装正常重启，进程 38080 和恢复进程 43428 就绪，18 个更新文件与清单一致，数据库重启前后哈希一致（`artifacts/replaced-shortcut-delivery.json`）。未在用户桌面自动拖动 Docker 图标。

---

# 异常退出排查（2026-11-04）

用户报告格序消失；排查时原进程 44196 和恢复进程均不存在，`session-ready.json` 与桌面恢复日志仍在，最后一次会话记录为 20:53:44，最后一次标题交互为 20:55:35。Windows 应用日志未发现对应 Organizer 崩溃报告，系统未在期间重启。Codex 沙箱服务 20:57:51 收到停止请求、20:58:37 再次启动，时间邻近但不足以证明因果，也无法排除其他外部终止。通过资源管理器启动格序，应用先恢复上次桌面日志后重新接入，分区与独立恢复进程就绪。

此前非 UI 线程的致命异常处理没有记录异常，现增加记录后再尝试桌面恢复；该修改提升下次诊断能力，并不能证明本次异常的根因已修复。隔离回归使用 `scripts/test.ps1 -UI`，真实长时间稳定性及服务退出后的存续仍需观察。

更新过程中另一次启动在校验安装文件时因 PowerShell 找不到 `Get-FileHash` 而失败；启动脚本现使用 .NET SHA-256，`scripts/test-update.ps1` 的更新、损坏包拒绝和启动检查通过。修复脚本后通过资源管理器启动，格序进程 55232、独立恢复进程 30300 就绪；18 个更新文件与清单一致，分区数据库重启前后哈希一致（`artifacts/unexpected-exit-delivery.json`）。发布版隔离 UI 检查 349 项通过（`artifacts/unexpected-exit-release-default/smoke.json`）。这一启动脚本问题发生在本次排查中，不能当作先前意外退出的已证实原因。

---

# 回收站空满图标刷新（2026-11-03）

后续按用户要求移除每两秒轮询：初始化、桌面项目变更、格序内删除操作结束或关闭项目系统菜单后查询，重叠请求合并补查；外部程序单独操作回收站不保证立即刷新。空、满图标切换仍使用缓存和后台查询。

执行 `scripts/test.ps1 -UI` 和发布版隔离 UI 检查通过（349 项 UI 检查，见 `artifacts/recycle-event-release-default/smoke.json`）。安装版已正常重启为进程 44196，18 个更新文件与清单一致，分区数据库哈希重启前后相同，见 `artifacts/recycle-event-delivery.json`。没有执行真实回收站清空，实际操作效果需用户确认。

用户指出回收站为空时仍显示满回收站图标。原图标按位置长期缓存，目录快照相同的刷新不会重新加载；回收站内容变化也不改变桌面项目身份。现后台查询系统回收站状态并分别取 Windows 的空、满系统图标，启动和每两秒核对，状态变化时更新视图。测试读取两种图标并在隔离视图中验证空、满、空切换，未创建、删除或清空回收站文件；使用 `scripts/test.ps1 -UI` 的隔离回归通过。实际用户回收站空满切换需实机确认。

发布版默认渲染器隔离 UI 检查 349 项通过（`artifacts/recycle-icon-release-default/smoke.json`）。安装版正常重启为进程 40712，场景和原生项目就绪，18 个更新文件哈希一致，重启前后分区数据库哈希相同，见 `artifacts/recycle-icon-delivery.json`。

---

# 回收站清空菜单置灰排查（2026-10-31）

用户报告格序的回收站右键菜单中“清空回收站”持续置灰，资源管理器的回收站中仍可见文件。只读检查时 Windows 的 `SHQueryRecycleBinW` 返回成功，C 盘有 1 项、1057 字节，D 盘为 0；格序和 Explorer 进程均响应。独立进程使用与格序相同的 `IContextMenu` 获取回收站菜单，`empty` 命令在菜单查询后和 `WM_INITMENUPOPUP` 后均为禁用状态（`0x3`）。仅能确认系统向这种菜单获取路径返回了禁用状态，尚不能据此排除格序获取菜单方式与 Explorer 原生视图的差异，也不能断定系统清理任务正在运行。没有执行清空或修改回收站文件；等待对比资源管理器回收站工具栏状态。

用户确认资源管理器内可正常点击和删除。针对单独选中的回收站，如果 Windows 菜单的 `empty` 命令禁用、且 `SHQueryRecycleBinW` 成功确认存在项目，启用该菜单项并在点击时调用 `SHEmptyRecycleBinW`，保留系统确认和进度；空回收站、读取失败、其他菜单及系统原本启用的命令均不改变。测试使用构造菜单，不调用清空；实机只读复核时回收站已为空，因此尚未实机验证非空状态下点击后的确认与完成。`scripts/test.ps1 -UI` 首次隔离原生绘制检查失败（`artifacts/native-test-e53d6044d3ee45eea792ac4d177b38a1/native-probe.json`），重试完整回归通过；没有将首次失败隐去。

发布版隔离 UI 检查 348 项通过（`artifacts/recycle-fix-release-default/smoke.json`）。正式安装已正常重启，新进程 38268 就绪，18 个更新文件与清单一致，分区数据库重启前后哈希一致；见 `artifacts/recycle-fix-delivery.json`。

---

# 拖出分类的指针和尺寸（2026-10-27）

合并分区原始高度被直接复制到拆出的窗口，在靠近工作区边缘时初始位置被约束，导致标题与指针相距较远。现将拆出尺寸限制到 420 × 440 DIP 以内（较小分区保持原尺寸），并在原生拖动前将窗口标题锚定到当前指针；长标题的锚点限制在新标题可见区。拖动可临时超出工作区，松开后由现有几何约束放回工作区。隔离回归覆盖满高分区、边缘指针、长标题、尺寸、原分区位置及释放后的边界，并沿用取消、合并、分类归属等检查。实体触控板手势未由隔离测试覆盖，需用户实机确认。

执行 `scripts/test.ps1 -UI` 和发布版默认渲染器隔离检查，均通过 348 项 UI 检查，结果位于 `artifacts/ui-test-70d0f229c5254526a7ae5c2b1208c43c/smoke.json` 和 `artifacts/detach-anchor-release-default/smoke.json`。正式安装正常重启，进程 19840 的场景、原生项目和材质均就绪；18 个更新文件哈希与清单一致，分区数据库哈希在重启前后相同。交付证据见 `artifacts/detach-anchor-delivery.json`。

---

# 合并分区内分类标题左右排序（2026-10-27）

用户希望在合并分区内双击按住某个分类标题后左右调整位置。此前标题拖动超过阈值即调用原生 `TryDragTab`，会直接拆出分类，没有区内排序分支。现标题栏内拖动显示竖向落位线，松手按间隙重排；超过标题栏边界时继续原来的拆分或跨分区转移。标题过多时靠近边缘会横向滚动，Esc、丢失鼠标捕获、锁定均不提交排序。保留活动分类、文件归属和分区几何，不移动文件。

隔离检查验证向左、向右、一格移动、取消、锁定、插入提示、标题过多时自动滚动以及排序前后文件归属；原有分类拆出/合并和窗口移动回归继续通过。触控板实际输入未向用户桌面注入，隔离检查通过程序化事件和同一排序处理逻辑完成，仍需用户实机确认。

执行 `scripts/test.ps1 -UI`，隔离 UI 检查 344 项通过；发布版默认渲染器隔离检查 344 项通过，结果分别位于 `artifacts/ui-test-364a64b2fcce470281839205844e9d28/smoke.json` 和 `artifacts/tab-reorder-release-default/smoke.json`。正式安装正常退出并重启，新进程 44924 的场景、原生项目和材质均就绪；475 个安装文件与发布包一致，数据库哈希在重启前后相同。交付证据见 `artifacts/tab-reorder-delivery.json`。

---

# 标题栏空白拖动与双击改名（2026-10-27）

用户要求空白标题栏拖动整个分区，合并分区的标题拖出对应子分类，只有一个分类时双击标题改名。原版多分类标题默认带整区，空白处鼠标按下即进入系统移动循环，且单标题双击改名被移除。现为标题栏保留 40 DIP 可命中的空白拖动区域，手柄按下后等待系统移动阈值再移动；单标题双击松手才进入改名，移动或捕获丢失取消；合并标题拖动恢复原有拆分/转移流程。触控板先前日志中拖动可能报告 `clicks=1`，所以分类拖动不强行依赖双击次数。右键及菜单改名入口保留。

隔离检查覆盖空白区域命中手柄、按下不立即移动、越过阈值移动整区、单标题双击改名及保存、合并标题点击不误改名、移动取消待改名、分类拆出/合并及锁定和按钮位置。WPF 测试环境无法构造带自定义 ClickCount 的真实鼠标事件，双击通过相同的手势处理函数验证；不把程序化检查宣称为实体触控板验收。

- `scripts/test.ps1 -UI` 通过 79 项规则/Shell 查询、3 项更新器、77 项隔离原生、330 项界面检查，0 警告/错误；自包含发布包默认渲染同样通过 330 项。证据 `artifacts/header-gesture-tests.log`、`artifacts/ui-test-a12fd2ef9bef41499205469ff66d67e4/smoke.json`、`artifacts/native-test-59524dbf4e9345498ee1b8ca7fe05e3a/native-probe.json`、`artifacts/header-gesture-release-default/smoke.json`。
- 按此前用户直接重启授权，旧进程 4980 正常退出，新版本 `header-gesture-20261027` 的进程 21096 于 20:15 就绪，18 文件哈希一致，待更新目录清除，重启前后布局数据库哈希一致。证据 `artifacts/header-gesture-delivery.json`。

---

# 图标直接打开 Windows 系统右键菜单（2026-10-27）

用户明确要求右键图标直接打开系统菜单，不要应用自定义的“打开”“移出分组”等中间菜单。现在右键按下只处理选择，松开即在指针处调用 Windows Shell `IContextMenu`；原中间菜单已移除。菜单为 Windows 经典系统菜单，并转发扩展菜单消息。菜单打开期间保护选中状态，关闭后刷新目录，不修改分组或真实文件。

同 Shell 父目录的多选项目可一起取得系统菜单；不同父目录不能由同一个 `IShellFolder.GetUIObjectOf` 安全表示，因此先取消其他项目的高亮，只对被右键项目打开系统菜单，并提示来源不同。如此避免显示多项选中而系统命令只操作一项。回收站、此电脑、Spotlight 等系统对象仍使用其 Shell 身份。

真实 Shell 的只读探针构建并查询了文件、目录、`.url`、`.lnk`、同目录双文件、回收站、此电脑和 Spotlight 的菜单，未显示或调用菜单命令，并验证测试文件内容未变；不同父目录返回不支持批量。隔离界面测试验证一次右键松手直接调用 Shell 菜单，同目录多选及不同目录安全回退，不改变项目归属。没有在用户桌面注入右键，也未执行删除等系统菜单命令，实际第三方扩展及 Win11 现代菜单外观未覆盖。

- `scripts/test.ps1 -UI` 通过 79 项规则和 Shell 查询、3 项更新器、77 项隔离原生、322 项界面检查，0 警告/错误；发布包默认渲染通过 322 项。证据 `artifacts/direct-shell-menu-tests.log`、`artifacts/ui-test-e9f045d9766c462daf18c00634119429/smoke.json`、`artifacts/native-test-a9cbe1148b844f5ab4b20498e18f5eff/native-probe.json`、`artifacts/direct-shell-menu-release-default/smoke.json`。首轮发现 `ILCloneFull` 并非本机 shell32 导出，已换用可用的 `ILClone` 并全部重新通过。
- 沿用用户此前直接重启授权，旧进程 53280 正常退出，`direct-shell-menu-20261027` 的新进程 4980 于 19:40 就绪。18 文件哈希一致，待更新目录清除，重启前后布局数据库哈希一致；证据 `artifacts/direct-shell-menu-delivery.json`。

---

# 分区内容框选（2026-10-27）

用户希望通过框选一次选中多个文件。分区原先只有点击及 Ctrl 多选，只有预览桌面散放区域存在框选。现分区内容左侧新增 10 DIP 空白入口，列表中文字右侧空白可起框，图标/文件名区域仍保留点击与拖文件；画出半透明矩形，列表和图标网格选中相交项目，Ctrl 可追加，Esc 或意外丢失鼠标捕获恢复开始前选择。拖到内容上下边缘自动滚动，使用虚拟列表行坐标覆盖已经离开视口的项目；每次移动只更新选中状态改变的项目。空白点击、单项点击、多选拖动保护和右键批量操作继续保留。

- `scripts/test.ps1 -UI` 通过 69 项规则、3 项更新器、77 项私有原生、319 项界面检查，0 警告/错误。新增检查覆盖列表及图标网格范围、Ctrl 追加、Esc 恢复、空白与文件区域判定、自动滚动、180 项虚拟列表跨视口连续范围、原有文件多选行为。证据 `artifacts/marquee-selection-tests.log`、`artifacts/ui-test-f9ebeeecc67f41feadcd46ccec8a92e2/smoke.json`、`artifacts/native-test-42398078748747669594b987db081c35/native-probe.json`。
- 私有非输入桌面上程序化的按键事件显示 `LeftButton=Released`，系统拒绝鼠标捕获；已确认此时不会启动框选或泄漏选择保护。实际鼠标按下与捕获只能在真实交互式桌面验收；范围与自动滚动通过直接调用同一框选逻辑验证，不能将其等同真实手势已通过。真实捕获失败时只记录非敏感诊断，不改变文件或分类。
- 自包含发布包默认渲染通过同样 319 项：`artifacts/marquee-selection-release-default/smoke.json`。按用户此前直接重启授权，旧进程 32984 正常退出，新版本 `marquee-selection-20261027` 的进程 53280 于 18:54 就绪；18 个安装文件哈希一致，待更新目录清除，重启前后布局数据库哈希一致。证据 `artifacts/marquee-selection-delivery.json`。

---

# 分区多选标记无法清除（2026-10-27）

用户截图中多个分区项目保留选中背景，点击其他地方无法取消。代码检查发现项目选择保存在工作区，分区窗口没有失焦清理，点击分区空白也没有清理；非 Ctrl 点击已选项目时直接返回，因而保留了整组多选。截图中的虚线还可能是键盘焦点框，与项目的选中背景分别处理。

现点击分区内非项目位置清除选择并移开旧项目键盘焦点，滚动条操作保留选择；分区失去激活时延迟清除失焦前选中的项，不清除之后新选中的项目。单击已选项目时按下保留多选以便批量拖动，未拖动、普通松手后只保留该项。项目右键菜单和拖动期间保护选择，并在菜单打开时固定操作对象，避免菜单或文件夹选择对话框切换焦点后批量命令目标改变。项目键盘焦点提示仍保留。

- `scripts/test.ps1 -UI` 通过 69 项规则、3 项更新器、77 项隔离原生、310 项界面检查，0 警告/错误。新增检查覆盖按下保留多选、普通松手收敛到单项、点击空白取消、实际私有窗口失焦事件取消、拖动/菜单期间保护、延迟清理不影响新选择、右键菜单保留最初批量操作对象。证据 `artifacts/selection-clear-tests.log`、`artifacts/ui-test-9622f3e7c1b44940a2a94d3c90dae53d/smoke.json`、`artifacts/native-test-8ed82ef816a740e3a6baa42465603a76/native-probe.json`。私有桌面通过程序化 WPF 事件和真实私有窗口激活验证，没有向用户桌面注入鼠标输入，用户实机操作仍需确认。
- 自包含发布包默认渲染通过 310 项：`artifacts/selection-clear-release-default/smoke.json`。旧进程 54856 正常退出，修复版 `selection-clear-20261027` 的进程 32984 于 17:39 就绪，18 文件哈希匹配，待更新目录清除，重启前后布局数据库哈希一致。证据 `artifacts/selection-clear-delivery.json`。

---

# 已合并分区整体拖动（2026-10-27）

用户反馈两个分区合并后，拖标题只会带出一个分类。原实现对多分类标题固定调用 `TryDragTab`，因此会拆出该分类，未进入整个窗口移动路径。用户设备的 `title-interaction.log` 显示触控板操作会出现 `clicks=1`，不能仅按“双击次数”区分整个分区移动与拆分。

现正式窗口中拖任何分类标题默认移动整个分区，包括已合并的全部分类；多分类时按住 Ctrl 再拖标题才走原有单分类拆分/转移路径，单分类即使按 Ctrl 仍移动整个分区。保留锁定、移动阈值和原生窗口移动循环。提示与 README 已注明新的拆分手势；未改动分组内容或真实文件。

- `scripts/test.ps1 -UI` 通过 69 项规则、3 项更新器、77 项私有原生、300 项界面检查，0 警告/错误；发布包默认渲染同样通过 300 项。新增检查覆盖不同修饰键下的路径选择和两个分类的窗口移动，确认分类顺序、文件归属和 Shell 交接次数不变，既有分类拆出/合并回归仍通过。证据 `artifacts/merged-title-move-tests.log`、`artifacts/ui-test-0b27b0af8ca04b878b830b1a18963a22/smoke.json`、`artifacts/native-test-fdf954db87d646c7bbc804026a8af491/native-probe.json`、`artifacts/merged-title-move-release-default/smoke.json`。
- 沿用用户重启授权，旧进程 7740 正常退出，新版本 `merged-title-move-20261027` 的进程 54856 于 16:31 就绪；18 文件与清单哈希一致，待更新目录清除，重启前后布局数据库哈希一致。证据 `artifacts/merged-title-move-delivery.json`。没有向用户桌面注入真实触控板输入，用户实机手感仍需确认。

---

# 标题拖动与改名恢复（2026-10-27）

用户反馈上一版不仅拖不动、分区也无法改名。此前为双击拖动将单分类标题按下直接送入原生移动循环，并移除双击改名，入口仅剩标题右键和 F2；未用真实触控板及菜单焦点覆盖验证。当前配置只读检查的六个分区均未锁定，因此锁定不是这次拖动失败的解释。只观察到用户症状和代码存在的手势/菜单焦点风险，未取得用户触控板事件序列，不能断言唯一根因。

撤回单分类按下即进入系统移动循环的改动，先让标题按钮完成按下/捕获，达到系统拖动阈值才调用原生移动；多分类拖动维持拆分路径，双击不再触发编辑。标题右键改为按下时阻止父菜单、松手时打开标题菜单；菜单动作在关闭后再激活窗口与编辑器，避免弹出菜单焦点干扰。右上「···」新增明确的“重命名当前分类”，保留其他四项。增加 `title-interaction.log`，只记点击次数、按钮状态、分类数、锁定、焦点、捕获和移动入口，不记录名称/路径或屏幕内容，以便继续排查实体设备事件。

- `scripts/test.ps1 -UI` 通过 69 项规则、3 项更新器、77 项隔离原生、298 项隔离界面，0 警告/错误。新增检查实际打开并关闭设置菜单，验证延迟编辑器取得键盘焦点并能保存；还验证单分类鼠标按下未立即进入移动或编辑。证据 `artifacts/title-recovery-tests.log`、`artifacts/ui-test-3d27d9e3292744a4b42c72bd256e2a8a/smoke.json`、`artifacts/native-test-c6a4bfa2737b437fba50f0d3b3465a3f/native-probe.json`。
- 私有桌面不能模拟实体触控板驱动；系统移动循环此前在私有 HWND 验证过，但这次没有向用户桌面注入真实触控板或鼠标，不能把程序化事件等同于用户实机拖动成功。用户实机结果与新增日志仍是关键验证。
- 发布版默认渲染同样通过 298 项：`artifacts/title-recovery-release-default/smoke.json`。旧进程 56544 正常退出，新版本 `title-interaction-recovery-20261027` 的进程 7740 于 12:56 就绪；18 个安装文件与清单哈希一致，待更新目录清除，重启前后布局数据库哈希一致。证据 `artifacts/title-recovery-delivery.json`。没有声称用户实体拖动已经成功。

---

# 原生桌面初始化超时（2026-10-27）

用户截图显示 `0x800705B4，阶段 0`。本机 `organizer.log` 在 10:03:51 记录堆栈来自 `NativeBridgeClient.Connect`，`session-lifecycle.log` 显示已有会话先 stopped、再 preparing，约 1.6 秒后 stopped；这与原生 bootstrap 的 1.5 秒等待上限吻合。阶段 0 表示该次未记录到更具体的绑定阶段，不能证明唯一原因是唤醒、显示设置变化或 Explorer 忙碌；进程响应状态不能反推当时桌面视图线程状态。此次没有遗留桌面恢复租约，运行中的格序进程仍存在但会话未就绪；原生桌面被保留，配置未因这条异常主动清空。

针对短暂不可用，现仅对明确的初始化超时增加 0.5、1.5、3 秒延时及最多三次重试；每次重新选择当前视图，记录失败阶段。重试期间可取消，失败耗尽仍按原有流程还原并报告，非超时错误不重试。并未改变单次 1.5 秒超时和原生钩子的过期令牌保护，也未重启 Explorer。

- 最终 `scripts/test.ps1 -UI` 通过：69 项规则/存储、3 项更新器、77 项隔离原生、296 项隔离界面，0 警告/错误。新增检查覆盖两次超时后成功、四次超时有界失败且不接管桌面、其他错误直接报告、重试等待期间停止不发生迟到接管。原生回归保留超时撤销钩子和过期消息不得迟到绑定的检查。证据 `artifacts/native-init-retry-tests.log`、`artifacts/ui-test-cd8a7ea0c8b54ee4b2a35487c2ffb77a/smoke.json`、`artifacts/native-test-4e71581c005b41269cc0ea357ec12bb1/native-probe.json`。
- 本轮隔离测试通过注入失败验证重试路径，没有实机制造 Explorer 挂起、睡眠恢复或切换屏幕；无法保证所有造成相同超时的环境问题都会自动恢复。
- 发布包默认渲染通过同样 296 项：`artifacts/native-init-retry-release-default/smoke.json`。此前用户授权直接重启：旧进程 45936 正常退出，恢复租约不存在；新版本 `native-init-retry-20261027` 的进程 56544 于 10:23:44 报告就绪，三项就绪标记 true，18 文件哈希一致，待更新目录清除。重启前后数据库哈希一致。本次启动日志没有记录初始化重试，说明正常连接成功；无法据此证明真实超时再次发生时一定恢复。证据 `artifacts/native-init-retry-delivery.json`。

---

# 标题拖动优先，改名单独入口（2026-10-27）

用户实机反馈：双击后移动仍进入改名，进入改名后再拖动反而能动。此前延后至 MouseUp 的改名策略仍占用触控板手势；上一轮纯状态机检查不能代替实体触控板验收。现取消标题双击改名，所有标题鼠标松手只清理拖动状态，不打开编辑框。单分类正式窗口标题 MouseDown 直接复用 MoveGrip 的原生窗口移动入口，并标记 Handled，绕开 ButtonBase 的点击捕获路径；多分类保持点击选择、超过阈值拖动拆分/合并。锁定限制保持。

改名从标题右键「重命名」或聚焦标题后按 F2 进入，保留 Enter 保存、Esc 取消及失焦处理。右键在标题 PreviewMouseRightButtonDown 接收，防止父窗口先弹分区菜单；窗口键盘预览对标题 F2 放行，避免此前选中的文件进入重命名。README 和操作契约同步更新。

- 最终 `scripts/test.ps1 -UI` 通过 69 项规则、3 项更新器、77 项原生、292 项界面检查，0 警告/错误。新增标题路由事件检查覆盖连续按下/松手不改名、单分类 MouseDown 被移动入口接收、标题菜单改名、保留文件选择时 F2 进入标题编辑。原有真实 HWND 移动/缩放、合并拆分、锁定、取消和 Spotlight 接入检查保留。
- 证据 `artifacts/title-drag-priority-tests.log`、`artifacts/ui-test-584cf1c2662d492ab239fe116124cf7b/smoke.json`、`artifacts/native-test-98415f1041bb4e81b896d18bf408b2ba/native-probe.json`。首轮新增测试把带多个分类的示例误当成单分类，已移到独立单分类窗口检查；没有据此改动产品的多分类规则。
- 此轮为私有桌面程序化路由及原有 HWND 移动回归，没有注入用户桌面鼠标，也没有模拟实体触控板驱动。改名触发已从双击路径移除，最终手势手感仍需要用户实机确认。
- 发布包默认渲染同样通过 292 项：`artifacts/title-drag-priority-release-default/smoke.json`。已正常重启并安装 `title-drag-priority-20261027`：旧进程 45296 正常退出，新进程 45936 于 02:59 就绪，三项就绪标记 true，18 文件哈希与更新清单一致、pending-update 清除。重启前后 workspace.db 哈希一致，未重排布局或改动分类。交付证据 `artifacts/title-drag-priority-delivery.json`。

---

# Spotlight 仅 Move 拖入接入（2026-10-27）

用户确认“仍放不进去，但提示线会消失”。实际 `drag-feedback.log` 在 02:18 连续记录 `over allowed=Move accepted=None shell=True files=False internal=False`，没有进入 Drop。前轮仅根据 Shell 属性和 Preferred DropEffect 无法确定实际允许效果，本轮日志明确暴露了仅 Move 被统一拒绝的入口问题。

现仅对无 FileDrop/内部文件格式的 Shell IDList 放行悬停，Drop 必须完整解析且所有 ID 都是当前目录有效的 System 对象。成功仅修改分类归属，完成效果明确返回 None；不向原生来源报告文件 Move。普通文件仅 Move 仍拒绝；混合/未知/失效数据整批拒绝，不按部分解析结果分组。PIDL 合成失败同样不返回部分 ID。悬停仍不解析载荷、不扫描桌面，原有离开/松手提示清理保留。

新增隔离验证通过 SHCreateDataObject 创建原生 Spotlight Shell 数据对象，经真实 WPF 包装进入接收逻辑，验证身份匹配、实际加入可见行、无额外目录扫描、完成效果 None、未知混合项/文件/缺失对象拒绝。测试过程中发现 WPF 托管 SetData 未透传到 COM 来源，COM 接口包装调用又返回 NotImplemented，因此最终不采用附加回执方案，不宣称“Performed DropEffect 已送达”。依据 [IDropTarget::Drop](https://learn.microsoft.com/en-us/windows/win32/api/oleidl/nf-oleidl-idroptarget-drop)，完成效果用于通知来源进行后续处理；本功能是本地元数据分组，返回 None 表示未执行 Shell 数据移动。

- `scripts/test.ps1 -UI` 最终通过：69 项规则、3 项更新器、77 项原生、287 项界面，0 警告/错误。日志 `artifacts/spotlight-move-tests.log`；界面 `artifacts/ui-test-69fee33f988749f1820cae7addbfd357/smoke.json`；原生 `artifacts/native-test-9e7ee7ba893f470d98855b21634cdfae/native-probe.json`。
- 本轮隔离验证没有向用户桌面注入真实 OLE 拖动，也没有强制改变 Spotlight 的当前分组。测试确认的是原生数据包装与接收路径，实际 Explorer 拖放、收起与重启恢复仍需用户操作确认。
- 自包含发布包默认渲染同样通过 287 项，`artifacts/spotlight-move-release-default/smoke.json`。修复版 `spotlight-move-20261027` 已沿用用户重启授权安装：旧进程 23084 正常退出、恢复租约清除后使用原隐藏启动器启动，新进程 45296 于 02:39 就绪，三项就绪标记均 true。18 文件哈希正确、待更新目录清除；重启前后 workspace.db 的 SHA256 一致，未重新排列用户布局或改动分组。证据 `artifacts/spotlight-move-delivery.json`、`artifacts/spotlight-move-update-manifest.json`。读取配置使用共享只读方式，未关闭 SQLite 或干扰写入。

---

# 触控板标题拖动、目录越界与重叠布局恢复（2026-10-26）

确认标题手势冲突：`OnTabDown` 原先在第二次按下时立即进入改名并释放鼠标捕获，抢占触控板双击按住拖动。现由 `TitlePressGesture` 区分移动与松手：超过系统拖动阈值进入原有移动/拆分路径；只有未移动的双击松手进入改名，丢失捕获或卸载取消待改名状态。保留单击选择、锁定限制和多分类拆分契约。

真实旧日志在 10:25、19:54 留有 `0x8000000B`，但旧 `Error` 事件只传递消息，App 用 `new Exception(message)` 记录，原始调用栈已丢失，不能证明历史每次报错的唯一来源。代码存在 `IFolderView.ItemCount` 后按旧索引读取、Explorer 同时修改列表的竞争窗口。现仅对该 HRESULT 最多重读 3 次，每次间隔 40 ms；未完成的枚举取消暂存，不更新原生恢复快照。运行中连续失败保留现有行和归属，并安排最多两轮 350 ms 重试，之后由正常变更通知/周期检查继续；首次启动若仍无法获取完整目录则退出启动流程，不能拿空目录交接原生桌面。其他错误照常上报。新增完整异常与内部异常日志，临时目录变化单独记录，不弹阻塞对话框。

- `scripts/build.ps1` 成功，0 警告/错误。`scripts/test.ps1 -UI` 通过 69 项规则/存储/图标/事件、3 项更新器、77 项私有原生、279 项界面检查。证据：`artifacts/ui-test-905e51abf8b9471da2f1d9782e74b6d5/smoke.json`、`artifacts/native-test-5dabf12831944fa2b05be0df8a164ea4/native-probe.json`。新增检查覆盖按住移动不改名、松手改名、取消捕获、有限重试、原始异常保留、其他错误不吞掉、目录暂时失败不清空内容及自动重试。
- 发布包默认渲染通过同样 279 项：`artifacts/touchpad-release-default/smoke.json`；构建日志 `artifacts/touchpad-package.log`。这些检查没有切换用户输入桌面，未进行实体触控板手势验收，也未在用户桌面强制制造历史越界故障。
- 当前 5 个分区均未锁定。离线恢复工具 `PanelLayoutRepair` 在应用正常退出、恢复租约清除后备份数据库，只调整窗口几何；校验全部分区位于工作区内且彼此不重叠，反向还原几何后序列化逐字验证其余元数据完全一致，再保存并重新读取核对。本次保留原尺寸，排列为上三下二；6 个分类、180 条分组记录不变，真实文件未修改。修复报告 `artifacts/touchpad-layout-repair.json`，恢复前备份 `artifacts/touchpad-layout-repair.json.before.db`。
- 延续用户直接重启的授权，旧进程 43772 正常退出，新进程 23084 于 20:58 就绪，NativeItemsApplied、PanelMaterialReady、ScenePresented 均 true。18 个安装文件与发布清单哈希一致，待更新目录已清除。证据 `artifacts/touchpad-delivery.json`、`artifacts/touchpad-update-manifest.json`。新版本 `touchpad-catalog-20261026` 启动后未新增 organizer.log 错误；这是当次启动证据，不代表间歇故障长期复现已排除。

---

# 外部拖动反馈残留与 Spotlight 诊断（2026-10-26）

用户截图中的“了解有关此图片的信息”为 Windows Spotlight Shell 对象 `::{2CC5CA98-6485-489A-920E-B3E88A6CCCE3}`。只读诊断 `artifacts/spotlight-drag-readonly.json` 确认：非文件系统对象，CanCopy/CanMove/CanLink 均 false；提供 Shell IDList Array、Preferred DropEffect（值 4，即 Link）。PIDL 解析出的稳定 ID 与真实目录枚举一致，不是按名称无法识别。属性与首选方式并不等同于真实拖动的 AllowedEffects，不能仅凭属性 false 宣称绝对无法接入；本轮没有注入用户输入去复现该对象的真实拖放。

代码确认两个问题：外部拖入一律回报 Link，未与源允许操作协商；DragLeave 使用可能仍在分区内部的最后坐标，外部来源又不会执行内部拖动的 finally，因此取消/离开时可能残留线条。现按 AllowedEffects 选择 Link 或 Copy，拒绝 None 和仅 Move 的外部文件操作；标签仍用 Move。离开立即清理、切换分区清理前一目标，仅反馈存在时每 100 ms 读取物理按键/坐标，松手、Esc、越界或卸载均清理，不模拟鼠标。新增去重的 `data/Desktop/drag-feedback.log`，记录实际效果和格式、已知 Shell 项数量及 Spotlight 标识，不记录路径/文件内容，以支持后续实机定位。

- 最终完整 `scripts/test.ps1 -UI` 通过：65 项规则/存储/图标/事件、3 项更新器、77 项私有原生、273 项界面检查；日志 `artifacts/drag-lifecycle-tests.log`，界面 `artifacts/ui-test-da5d8f84f13a44ea9b02428d71f190c3/smoke.json`，原生 `artifacts/native-test-3462e55b26ee44a38633f512a41db252/native-probe.json`。
- 自包含发布包默认渲染通过 273 项，`artifacts/drag-lifecycle-release-default/smoke.json`。新增检查覆盖无权限/仅 Move 拒绝、安全效果协商、正常拖动保持提示、没有 Drop 时松手清理、Esc、坐标越界与实际看护计时器回收。首轮界面测试发现卸载时 DataContext 为断开标记导致转换错误，已改用保存的模型/安全类型检查并重新通过；诊断程序首次编译使用过时 DataObject.GetData，已改为 TryGetData 后通过。
- 沿用用户此前“直接帮我重启”的授权，旧进程 17868 正常退出并清除恢复租约后由原隐藏启动器应用更新；未强制终止。`drag-lifecycle-20261026` 新进程 43772 于 20:31 就绪，三项就绪标记均 true，18 个安装文件哈希与更新清单一致，待更新目录清除。证据 `artifacts/drag-lifecycle-delivery.json`。启动子进程使用 Windows PowerShell 原生模块路径，不修改系统环境。

普通拖动与取消场景已在私有桌面验证，Spotlight 对象的真实接入结果仍等待用户重试。官方效果协商依据：[IDropTarget::DragEnter](https://learn.microsoft.com/en-us/windows/win32/api/oleidl/nf-oleidl-idroptarget-dragenter)。

---

# 原生文件拖入插入线（2026-10-26）

用户随后明确要求直接重启：旧进程 26980 通过 `--quit` 正常退出，日志记录 stopped、恢复租约清除后才启动。首次启动器因工具继承的 PowerShell 模块路径无法加载 Get-FileHash，未应用更新；仅为启动子进程恢复 Windows PowerShell 原生模块路径后重试成功，未修改系统环境。19:00 新进程 17868 报告 NativeItemsApplied、PanelMaterialReady、ScenePresented 均为 true，安装版本 `native-insertion-20261026`，18 文件哈希与待更新清单一致，pending-update 已清除。证据 `artifacts/native-insertion-restart-result.json`。这确认更新启动就绪，不替代用户真实拖放体验验收。

用户反馈拖入时用于提示落位的下划线消失。代码核对：插入线控件仍在，但 OnDragOver 仅对内部 ItemFormat 调用 PreviewInsertion，原生 FileDrop 和 Shell IDList 分支隐藏提示；对应 Drop 分支直接追加末尾。这是原生入口遗漏，不能以旧的内部拖动检查通过说明该场景正常，也没有证据将其归因于透明度调整。

现统一三种文件格式的悬停落点计算，原生路径经 DropFilesAsync/ImportAsync 传递索引，已知 Shell ID 经 DropItems 插入；外部源文件仍不移动，保持原有创建快捷方式契约。空可见列表显示顶部线，指示线改为 3 DIP 白线加细暗边，以适应透明背景。悬停不解析 Shell 数据、不读取文件。

- `scripts/test.ps1 -UI` 通过：0 警告/错误，65 项规则/存储/图标/事件、3 项更新器、77 项私有原生、266 项界面检查。日志 `artifacts/native-insertion-tests.log`；原生 `artifacts/native-test-c2a1df78f17e4de480562da674e5334d/native-probe.json`；界面 `artifacts/ui-test-1450e274cd89446b8e39c871fdd8a2e0/smoke.json`。
- 自包含发布包默认渲染同样通过 266 项，`artifacts/native-insertion-release-default/smoke.json`；已核对该目录 `partition-native-file-insertion.png`。新增 5 项检查覆盖 FileDrop 预览、按预览顺序放置已知桌面文件且不额外扫描、Shell IDList 悬停不解析载荷、不支持格式清除提示，以及只有失效记录的空列表提示。既有内部重排、取消清理、缩放和生命周期检查保留。
- `native-insertion-20261026` 的 18 个更新文件已暂存，逐一与清单和发布包哈希核对。交付记录 `artifacts/native-insertion-delivery.json`。没有停止或启动应用、注入用户鼠标输入、操作真实文件或写入真实分组数据库。下次正常启动格序时生效。

验证在私有桌面执行，未进行用户桌面上的真实 OLE 鼠标拖放验收；不能把程序化格式/落位验证描述为实机已确认。

---

# 格序专属图标（2026-10-26）

新增蓝绿渐变圆角底和三个分区块的矢量图标，源码 `src/Organizer.App/Assets/gexu.svg`；`scripts/build-icon.ps1` 用相同几何导出透明 PNG 和含 16/20/24/32/40/48/64/128/256 九种尺寸的 ICO。Windows 应用嵌入该图标，托盘读取程序图标并使用“格序 · 桌面分区”提示，安装脚本为快捷方式指定独立 `Gexu.ico`。

已检查 256 像素预览和从最终发布 EXE 提取的 32 像素图标。Release 构建 0 警告/错误；`scripts/test.ps1` 的 65 项规则/存储/图标/事件、3 项更新器检查通过，日志 `artifacts/gexu-icon-tests.log`。首次检查启动遇到自动审批超时，重试成功。此图标改动没有重跑整套私有桌面界面测试，上一轮功能基线仍为 261 项。

现有 `C:/Users/Jam/Desktop/桌面整理工具.lnk` 已指定新图标，保留原名称、TargetPath、Arguments 和 WorkingDirectory，仅通知 Shell 更新该快捷方式。修改前副本 `artifacts/gexu-icon-shortcut-before.lnk`；核验 `artifacts/gexu-icon-shortcut-delivery.json`、`artifacts/gexu-icon-verification.json`。程序版本 `gexu-icon-20261026` 的 18 个待更新文件已逐一核对哈希，交付记录 `artifacts/gexu-icon-delivery.json`；没有启动/停止应用或写入分组数据库，程序及托盘图标在下次正常启动时更新。

---

# 通透背景、共享图标与即时事件响应（2026-10-26）

根据用户提供的透明分区截图，将正式纯色填充 alpha 从 166 调整为 96（约 38% 遮盖），文字和图标保持原不透明度。仍由系统合成，不新增模糊、壁纸取样或背景截图；保留原有透明圆角、移动和实时逐帧缩放。App 层按相同图标字节弱引用共享后台解码后的冻结图像。目录快照不变时跳过布局/预热/保存调度；首个空闲桌面变化立即排队，连续事件合并，读取期间的通知触发后续刷新，保留 30 秒核对。

- `scripts/test.ps1 -UI` 通过：构建 0 警告、0 错误，65 项规则/存储/图标/事件检查、3 项更新器、77 项私有原生、261 项界面检查。日志 `artifacts/clear-panels-tests.log`；原生 `artifacts/native-test-efebe2644fb943f0a982a96b182b9a38/native-probe.json`；界面 `artifacts/ui-test-ed72cdfd34454e9f96574e802643fff5/smoke.json`。初次编译因未显式丢弃异步 DispatcherOperation 被 warnings-as-errors 拒绝，修正后全套通过。
- 自包含最终发布包默认渲染通过相同 261 项界面检查，见 `artifacts/clear-panels-release-default/smoke.json`。已检查 `partition-clear-preview.png`：实际分区控件渲染在程序化明亮条纹背景上，纹理可透过填充，文件图标和文字不整体变淡；该图片仅为测试预览，不是用户真实桌面截图。既有连续移动、八方向缩放、首帧/恢复和失效文件检查通过。
- 新检查确认 180 个 `.txt` 文件引用同一张冻结的已解码图片；连续 8 次无变化刷新，分区通知和 LayoutChanged 均为 0。事件测试确认连续 100 个通知不会重叠执行回调、处理中的新事件合并为一次后续回调、释放后不再处理事件。不会以引用数量直接推算整机内存节省。
- 最终私有界面基准见 `ui-refresh-menu-timing.json`：8 次刷新范围 0.056–10.763 ms、菜单 24.660–38.512 ms；目录来自内存，包含调度波动，不是实机 Shell 刷新或输入到显示的完整耗时，不宣称所有操作零延迟。
- `clear-panels-20261026` 的 18 个更新文件已暂存并逐一与发布包/清单核对 SHA256，原生桥 DLL 哈希与已安装版本相同；交付记录 `artifacts/clear-panels-delivery.json`。读取时原安装已是 `batch-availability-20261026`，格序未运行，小智 PID 51476 运行中。本轮没有启动、停止任何桌面整理应用，没有写真实分组数据库，也没有修改小智。下次从原快捷方式启动格序时应用更新。

本轮没有测量新版真实桌面内存、连续操作体感、混合 DPI 或长期运行；不将私有测试结果解释为小智同等实机表现。完整 Shell 目录增量读取和逐项图形内存归因尚未实现。

---

# 小智开启后的只读对照（2026-10-26）

小智 4.1.0.6 主进程五次采样私有工作集平均 96.33 MiB、总工作集 180.73 MiB；确认加载 DuiLib 等原生界面模块。本轮格序已退出，因此不构成同时同场景 A/B。窗口工具未列出小智分区，尝试获取目标窗口时授权超时，未完成菜单、搜索、折叠、刷新和拖入交互实测。未修改产品代码或小智设置。测量口径、原始数据与三项代码优化机会见 [小智运行对照](xiaozhi-comparison-20261026.md)。

---

# 批量拖入延迟、内存诊断与隐藏失效文件（2026-10-26）

实机只读核对：主程序 PID 34536，实际 Organizer.dll SHA256 为 `4E39A452EB98B8310F392E66F31A398E1248F951EA2AD4B6B821C773D05A4707`，匹配 10 月 25 日 simple-panels 安装清单；安装内旧 build-info 文件并未准确反映版本。此前标题栏/搜索更新仍处于待更新状态，本轮发布包含该改动。

内存采样 `artifacts/drop-performance-live-before.json`：主程序私有工作集平均 206.9 MiB，总工作集 358.8 MiB；恢复进程分别 4.1/25.9 MiB。系统可用物理内存约 4.94 GiB。小智主界面没有运行，只有 XZDesktopSvr，不能拿该服务与主程序直接比较。微软 dotnet-counters 15 秒采样记录在 `artifacts/drop-runtime-before.json`，汇总 `drop-runtime-before-summary.json`：上次 GC 后各堆合计约 17.5 MiB、GC 提交约 34.2 MiB，采样期间 GC 次数/停顿均为 0；这只是当前空闲窗口，不能排除其他交互或长时间运行中的问题。工具位于 `.tools/diagnostics`，没有抓取文件内容或进程内存转储。

只读配置统计 `artifacts/drop-workspace-before.json`：5 分区、6 分类、178 条归属记录，其中 69 条非系统路径已不存在。真实日志汇总 `artifacts/drop-live-handoff-summary.json`：10:24 三次新增 46/34/29 项分别进行了 46/34/29 次原生调用，投影到 presented 为 1283/546/477 ms，排队累计仅 5.28/3.91/7.03 ms。主要耗时在 bridge。代码确认逐项调用重复完整归属快照、恢复日志、跨进程调用及原生绘制；desired 含不存在 ID 时增量验证失败，每一轮退回完整扫描。

修改后同一批次只交接一次，缺失项目从展示行、计数、搜索、选择、预热及原生请求排除；保留元数据，同一身份恢复后重新显示，不按同名或同路径认领新文件。未改变 NativeBridge DLL、已确认的缩放呈现方案或首帧/恢复保护。相同目录结果不再逐项发出重复通知；SQLite 相同状态不再重复同步提交，避免周期刷新增加 UI 写盘工作。

- `scripts/test.ps1 -UI`：构建 0 警告、0 错误；61 项规则/存储、3 项更新器、77 项私有原生、259 项界面检查通过。日志 `artifacts/batch-availability-tests.log`；界面 `artifacts/ui-test-15e01ec478c943c79cfac1e84f36ab18/smoke.json`。
- 同一 203 文件私有 Shell 视图，新增相同 34 项，三轮测量：逐项且含失效 ID 平均 762.01 ms（384.24–1365.63，每轮 34 次全扫描）；逐项但无失效 ID 平均 116.52 ms（101.41–141.21，无全扫描）；有效 ID 一次批量平均 6.47 ms（4.86–8.44，一次请求、无全扫描）。每轮恢复全部 203 文件后再运行下一种方式，结果为 `artifacts/native-test-30ce087b74a44e2ca3cccaa714e77984/native-probe.json` 的 BatchTimings。这是原生交接基准，不是完整实机输入延迟。
- 发布包默认渲染的 259 项检查通过，最终包复验在 `artifacts/batch-availability-release-final/smoke.json`；已核对该目录 `partition-valid-items.png`，只显示有效文件并保留左侧折叠/锁定、右侧搜索。新增检查覆盖无效项隐藏、计数、搜索、撤销选择、图标释放、原归属保留、相同身份恢复、不同身份拒绝认领，以及有效集合交接和单次批量确认。保留交接中退出与陈旧回复隔离检查。
- 私有界面内存目录基准的菜单打开约 18–39 ms，首次约 70 ms；无变化刷新布局约 0.5–1.1 ms，首次约 4.7 ms。见发布报告目录 `ui-refresh-menu-timing.json`。该基准没有真实 Shell 目录或用户输入，不能宣称真实桌面菜单/刷新已达到这些数值，也没有用其估算新版本的实机内存占用。

交付版本 `batch-availability-20261026`：18 个更新文件与发布包和待更新清单逐一 SHA256 校验一致，原生组件哈希不变。此前标题栏更新包保留在 `installed/staged-update-backups/header-search-20261026-134332`。交付记录 `artifacts/batch-availability-delivery.json`。主程序 PID 34536、恢复进程 PID 43208 仍在运行，本轮未停止或重启它们，未写入真实分组数据库；退出后从原快捷方式启动应用更新。

所有界面与原生验证均在私有桌面进行，没有切换输入桌面或操作用户鼠标。新版本真实批量拖入体感、原生刷新及长期内存仍待应用更新后验证；不宣称内存已经降至小智的 80 MB。

参考内存指标口径：[Microsoft Working Set](https://learn.microsoft.com/en-us/windows/win32/memory/working-set)；采样工具：[dotnet-counters](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-counters)。

---

# 左侧折叠锁定与右侧搜索（2026-10-26）

参考用户提供的小智桌面截图，将标题栏调整为左侧折叠、锁定，中间分类标题，右侧搜索、更多。保留现有半透明材质、原位标题编辑与实时缩放方案。搜索框在标题下方展开，只按名称筛选当前分类；忽略大小写与前后空白，保留项目顺序，显示匹配数量及无结果提示。Esc、关闭、再次点击搜索或折叠清除筛选，锁定时仍可搜索。筛选不修改归属或真实文件，也不参与原生接入集合。

- `scripts/test.ps1 -UI`：Debug 构建 0 警告、0 错误，61 项规则/存储/图标、3 项更新器、59 项私有原生、249 项界面检查通过。日志 `artifacts/header-search-tests.log`，界面报告 `artifacts/ui-test-f28f9ce56a5e46f399973abf9365ba4c/smoke.json`。
- 新增 14 项界面检查覆盖实时匹配、清除选择、刷新保留关键词、计数、无结果、Esc/关闭/折叠复原、折叠后进入搜索、锁定搜索、最小宽度和元数据完整性。既有缩放检查同时跟踪四个按钮的左右锚点，未放宽像素误差；标题合并测试更新到实际标题区域，左侧按钮同样排除在合并区之外。
- 最终自包含发布包使用默认渲染，在私有桌面同样通过 249 项界面检查。报告 `artifacts/header-search-release-default/smoke.json`；正常与搜索效果分别为同目录的 `partition.png`、`partition-search.png`、`partition-search-narrow.png`，已检查实际渲染图。
- 18 个更新文件已暂存到现有安装的 `pending-update`，逐个校验 SHA256，原生组件与现有安装哈希一致。交付记录 `artifacts/header-search-delivery.json`。实际主程序 34536 仍在运行，没有停止、重启或替换运行中的程序，没有打开或写入分组数据库；用户退出后通过原快捷方式启动时应用更新。受限进程查询曾未显示实际进程，发现数据库占用后在执行更新前停止，随后使用获准的只读查询确认运行状态。
- 受限环境首轮在隐藏脚本启动检查处失败；获准的后台环境中通过。两次中间界面回归发现旧测试仍将新左侧按钮坐标当作标题合并区，修正测试落点后全部通过，没有恢复按钮上的合并命中。

本轮未切换输入桌面、注入鼠标键盘或操作真实 Explorer。实际搜索输入、鼠标点击及混合 DPI/多屏体验尚未实机验收，不能以隔离结果代替。

---

# 精简菜单、标题编辑与半透明分区（2026-10-25，已安装）

按用户要求，分区菜单只保留“新建分区、增加分类、解散分区、解散分类”。增加分类直接生成待命名分类；双击分类标题在标题原位编辑，Enter 保存、Esc 取消，失焦保存有效名称，空白/超过 80 字符不覆盖原名。单分类标题超过拖动阈值才进入移动，以避免首次按下吞掉双击。文本编辑时窗口的文件快捷键让行，避免 Delete/Enter 操作选中的文件。顶部锁定、折叠按钮保留。

背景改为 alpha 166/255 的半透明纯色，文字/图标不整体变淡。继续使用现有 per-pixel 窗口及实时逐帧提交组件；没有重新启用壁纸取样、毛玻璃缓存或旧缩放策略。SurfaceBackground 替代不透明背景属性，首帧和原生交接保护检查也遵循新材质。

真实日志显示上一版两次拖入归属由 56→61、61→69，原生阶段分别 152.74ms、215.18ms，排队分别 0.14ms、0.49ms。因此没有再改等待计时器；运行中批量新增改为逐项提交阶段归属快照，每项得到原生确认后立即显示。首次启动保持整批接入。没有承诺 Shell 操作本身变为零耗时。

- `scripts/test.ps1 -UI`：61 项规则/存储/图标、3 项更新器、59 项私有原生、235 项界面检查通过；日志 `artifacts/simple-panels-tests.log`，界面报告 `artifacts/ui-test-76c03ac9b5714e00a973f0e963d01e44/smoke.json`。
- 新检查验证精确四项菜单、内联名称提交/空名拒绝/取消、临时缩放表面保留半透明 alpha、批量首项在最后一项交接前可见。原有固定边、按钮像素位置、八方向、关闭恢复及连续拆合回归继续通过。
- 最终自包含发布包默认和软件绘制各 235 项通过：`artifacts/simple-panels-release-default/smoke.json`、`artifacts/simple-panels-release-software/smoke.json`。测试使用私有桌面，没有操作用户鼠标或切换输入桌面。
- 已安装 `simple-translucent-panels-20261025`，原生仍 v7，18 个程序文件与发布清单一致。原启动器自动重启，主程序 67820、恢复进程 37224 就绪，Material=Translucent。Explorer 67188 的启动时间未变。
- 安装前后 3 分区、4 分类、69 项归属及布局/分类/归属哈希一致。备份 `artifacts/simple-panels-before-install/workspace.db`，交付证据 `artifacts/simple-panels-delivery.json`、`artifacts/simple-panels-installed-manifest.json`。没有移动文件或恢复历史布局。

尚未获得用户对本版真实双击操作、半透明连续视觉及拖入体感的反馈；隔离像素和时序检查不等同于已验证所有显示环境下的实际观感。

---
# 增量交接与图标预加载（2026-10-25，已安装，实际拖入观感待确认）

用户继续反馈拖入等待、向下滚动时先出现棋盘状占位符再显示图标。上一版运行日志中 18:33:19.170 开始交接，18:33:19.872 完成显示，约 702ms；不能将上一版隔离时序通过解释为实际延迟已解决。

本次定位并改动：

- DesktopChangeMonitor 原来监听 0x8000–0x800C 全范围，焦点、选择、位置事件也会排队扫描目录；现在过滤为创建、删除、重排、名称，保留文件系统变化与周期校验。纯内部分组拖动不再额外刷新目录。
- 原生 v7 缓存视图自身的稳定身份和 PIDL，在数量、变化标志及上次结果均允许时只处理本次增量，逐个验证新增文件身份并读取当前位置；有变更或缓存失效回到完整校验。恢复兼容 v5/v6。仍先写恢复日志，原生完成过滤绘制再显示新增项。
- 原图标只在 ItemTile.Loaded 时加载，缓存命中也要排队到 STA。现在后台提前加载最多 512 项，已分组项优先、一次一个提取请求；缓存命中立即返回、相同请求合并。复用行 DataContext 改变时加载当前项。图像保存在项目模型中，滚动不重新提取。棋盘占位符换为文档轮廓，未知/慢图标不会呈现棋盘块。首次从未加载过的文件类型或慢 Shell 扩展仍可能异步完成，不能承诺一切图标零等待。
- 新增交接分段耗时日志 queue/journal/bridge，避免下一轮继续凭观感推测。已确认正常的实时缩放实现没有修改。

小智参考：只读分析本机 `D:/APP/XZDesktop` 4.1.0.6 六个模块的 PE 导入/导出和 DuiLib 列表图标绘制函数局部反汇编。确认存在原生界面绘制及 CMMAsyncObject 异步任务入口，DrawItemIcon 从对象内现有图像描述取值后调用绘制辅助函数。安装目录没有源码，这些证据不足以还原整个图标缓存和拖入调度算法，不据此宣称完整复刻。可复查脚本 `scripts/inspect-xz-icons.py`，带文件 SHA256 的结果 `artifacts/xz-icon-binary-evidence.json`；没有运行、修改或注入小智进程。

- 同一私有 Shell 视图 203 个临时文件、连续 12 次新增单项：完整核验基线平均 25.98ms、最高 38.87ms，增量版平均 7.05ms、最高 8.68ms。基线 `artifacts/drop-baseline-native-fixed/native-probe.json`，新版 `artifacts/native-test-de77ced8e6664a35b35fd8621a9db1dd/native-probe.json`。这是隔离原生交接耗时，不是实机完整拖放延迟。
- `scripts/test.ps1 -UI` 通过 61 项规则/存储/图标、3 项更新器、59 项原生、228 项界面检查，日志 `artifacts/drop-warm-tests.log`。新增断言验证慢 Shell 工作中缓存图标立即可用、无窗口时图标已预热、输入事件不重扫目录、12 次增量不扫描 203 项、陈旧路径回退、重命名新 PIDL 发布后正确归组、全部测试文件恢复且源文件未移动。
- 首轮扩充测试曾对已被所有者退出恢复销毁的 broker 再发停止请求，已修正测试；另一次错误地假设 File.Move 后 Shell 已同步发布新 PIDL，已拆成立即验证缓存回退及等待 Shell 更新后的身份断言。失败候选未安装，未放松真实文件身份检查。
- 最终自包含包默认/软件渲染各 228 项通过：`artifacts/drop-warm-release-default/smoke.json`、`artifacts/drop-warm-release-software/smoke.json`。私有桌面测试没有切换用户输入桌面。
- 已安装 `incremental-drop-warm-icons-20261025` / 原生 v7，18 文件哈希一致并经原启动器重启。主程序 54280、恢复进程 31548 就绪；Explorer 67188 启动时间保持不变。证据 `artifacts/drop-warm-delivery.json`、`artifacts/drop-warm-installed-manifest.json`。
- 当前 2 分区、2 分类、56 项归属，安装前后布局/分类/归属哈希一致。备份 `artifacts/drop-warm-before-install/workspace.db`；没有恢复旧分组，没有移动用户文件。
- 新版真实启动时首次 56 项交接：排队 1.32ms、恢复日志 2.00ms、原生 511.63ms。首次启动仍需完整接入，不能拿增量测试的 7ms 描述启动耗时。尚未取得用户对新版实际拖入和滚动观感的反馈；多屏、混合 DPI 和长期兼容性没有新增验收结论。

---
# 文件拖入交接与锁状态（2026-10-25，已安装，实际拖入观感待确认）

用户反馈未锁定仍显示闭锁，拖入文件有延迟与桌面残留图标，往第二分区加入项目会让两个分区短暂空白。本轮没有修改已由用户确认“不跳动，跟手正常”的实时缩放代码。

确认原因：NativePanelSession.LayoutChanged 在任意归属集合变化时调用所有窗口 SetItemsPresented(false)；常规处理等待 150ms 心跳；ImportAsync 对已知桌面文件也重新读取整个目录；原生成功回复前仅失效绘制区域，未完成旧图标的移除绘制。

修复后只有新增且尚未确认原生收起的项目暂时透明，不接受点击，已有内容持续显示。串行队列立即发起对账，较晚到达的项目必须等待自己的确认。已分组项目跨分区转移不触发原生扫描，已知桌面文件拖入不重扫目录。原生 v6 在当前视图线程完成过滤后的绘制再回复，保留嵌套调用、退出与恢复保护；恢复路径兼容 v5。锁按钮使用两种轮廓：未锁定为开锁，锁定为闭锁。

首轮隔离回归发现即时对账可能遇到刚拆出且首帧未完成的窗口；已补充首帧等待并重跑，失败候选未安装。没有修改缩放呈现方案或放宽其回归断言。

- `artifacts/item-handoff-tests.log`：56 项规则/存储、3 项更新器、43 项私有原生检查、227 项界面检查通过。原生证据 `artifacts/native-test-2593169cab1444f4bec958bf45e0040e/native-probe.json`；界面证据 `artifacts/ui-test-bac173c5f4064aabb2a32a36d9eb57a6/smoke.json`。
- 新检查覆盖回复前原生绘制、两区已有内容持续可见、新到项目单独等待且不可点击、连续拖入的陈旧回复隔离、无心跳即时处理、已知文件不重扫、跨分区无需原生对账及交接中退出恢复。锁按钮开合轮廓和既有八方向实时缩放也通过。
- 最终自包含发布包默认与软件渲染各 227 项通过：`artifacts/item-handoff-release-default/smoke.json`、`artifacts/item-handoff-release-software/smoke.json`。测试在私有桌面进行，没有切换用户输入桌面或注入鼠标。
- 已安装 `item-handoff-20261025` / NativeBridge v6，18 文件哈希与发布清单一致，原启动器自动重启。主程序 54616、恢复进程 40980 就绪；Explorer 67188 的启动时间保持 2026-10-25 06:21:43。证据 `artifacts/item-handoff-delivery.json`、`artifacts/item-handoff-installed-manifest.json`。
- 安装前后均为 2 分区、2 分类、38 项归属，Panels/Collections/Membership 哈希一致。备份 `artifacts/item-handoff-before-install/workspace.db`，核对 `artifacts/item-handoff-after-install/snapshot.json`。未恢复旧布局、未移动或删除用户文件。

原生绘制与界面交接时序已由隔离测试验证；尚未获得用户对本版真实拖入延迟及重复图标观感的确认，不宣称已在所有显示环境下消除瞬时残影。没有扩展多屏、混合 DPI 或长时间兼容性结论。

---
# 实时缩放延迟优化（2026-10-25，已安装，用户实测通过）

用户已明确确认上一轮逐帧提交版本“不再跳动，但拖动有延迟”。因此保留已被实机确认的防跳动方案，只调整绘制调度和隐藏表面的重复处理。

真实证据 `artifacts/actual-resize-live-submit.json`：11.32 秒中 539 个呈现帧，约 47.6 次/秒；单帧重绘与提交平均 3.81ms，峰值 11.83ms。绘图自身开销不能解释全部等待。原流程在 WM_SIZE 的 WPF per-pixel CompleteRender 后才执行队列中的可见表面提交。

新的路径在已接管缩放期间直接处理自身窗口的 SIZE_RESTORED，立即按实际客户区布局并提交唯一可见表面；隐藏 WPF 根窗口在交还时统一同步尺寸。临时显式内容宽高与左上对齐防止旧根布局居中，松手后还原为自动宽高及原对齐方式。其他尺寸状态和未接管窗口仍使用原 WPF 路径。没有反射、WPF 私有字段修改或跳过最终窗口状态恢复。

中间候选曾省略隐藏根布局但没有固定内容对齐，隔离测试发现按钮偏移，未安装；已通过临时左上对齐解决。随后增加了不同最终尺寸下 Window.Width、ActualWidth、自动内容宽高与对齐复原检查。测试自身新增场景最初没有复原元数据，造成后续最小尺寸断言失败；已修正测试清理，没有放宽断言。

隔离小样本证据：`artifacts/resize-fast-probe/live-resize-presentation.json` 为保留隐藏绘制等待的 8 次尺寸变化，`artifacts/resize-single-pass/live-resize-presentation.json` 为省略等待后的对应 8 次。平均原生调用处理时间约 32ms 降至 19ms，可见帧提交约 12–16ms；小样本与实际设备负载有关，不是普遍帧率保证。

- 完整回归 `artifacts/resize-latency-verified.log`：56 项规则/存储、3 项更新器、42 项私有原生检查和 219 项界面检查通过。最终自带运行时发布包默认/软件渲染均通过 219 项：`artifacts/resize-latency-release-default/smoke.json`、`artifacts/resize-latency-release-software/smoke.json`。新断言验证不同最终尺寸下的 WPF Width/ActualWidth、自动内容宽高和对齐恢复；保留固定边、像素位置、八方向、取消和中途关闭检查。
- 发布包 55 项小样本平均原生调用时间分别 19.15ms/13.12ms，位置应用到像素提交分别 13.46ms/11.18ms。这不是整个输入到显示链路的延迟测量；实际手势日志现单独保存这段提交耗时，供后续用户反馈核对。
- 已安装 `live-resize-low-latency-20261025`，18 个文件哈希一致，并通过原启动器重启。主程序 37292、恢复进程 55132 就绪，Explorer 67188 的启动时间未变。见 `artifacts/resize-latency-delivery.json`、`resize-latency-installed-manifest.json`。
- 当前 1 分区、1 分类、0 项归属；安装前后 Panels/Collections/Membership 哈希一致，备份 `artifacts/resize-latency-before-install/workspace.db`，核对 `artifacts/resize-latency-after-install/snapshot.json`。没有恢复旧分组，没有重启 Explorer 或操作办公窗口。

2026-10-25 用户对已安装的 live-resize-low-latency-20261025 从左边框来回拉伸后明确反馈：“不跳动，跟手正常”。本次左边框拉伸的跳动与跟手问题据此验收通过，保留该版本作为后续回归基线。本结论限于用户此次实际操作，不扩展为混合 DPI、多屏或长时间使用均已验证。

---

# 实时逐帧缩放提交（2026-10-25，已安装，实机视觉待确认）

用户确认上一版“有所改善，但仍跳动”。真实记录 `artifacts/actual-left-resize-layered.json`：15.28 秒、892 次实际定位、固定右边和渲染后按钮偏差均为 0；定位通知仍有上一布局的中间偏差。该证据没有录制显示器像素，不能唯一证明肉眼现象，但确认单独改为 layered 仍不够。

候选实现让缩放期间可见的表面只在新布局像素完整就绪后，由一次 UpdateLayeredWindow 改变位置、尺寸和内容。交互 WPF 窗口透明但继续处理本来的原生缩放循环；临时表面没有任务栏、置顶、激活或鼠标输入能力。松手、取消及关闭恢复交互窗口，交接依据 WPF per-pixel OnResize 的同步呈现，不依赖计时器。

- 私有测试验证：先移动/缩放交互 HWND 而不提交新像素时，呈现 HWND 保持原位置；提交后 HWND 与新像素同时对应目标矩形，按钮屏幕像素位置固定。这与此前仅检查最终 WPF 布局不同。直接取自本应用的渲染缓冲，不截取桌面或其他程序。
- 原型已验证当前布局的真实内容会重新绘制；性能分段测量后取消纯色分区文字模糊阴影，复用缓冲并直接向 DIB 复制。最终 Debug 的 55 项、200% 场景有 16 个统计帧，平均 11.01ms、最大 17.01ms；此小样本不等于所有设备的帧率承诺。
- `scripts/test.ps1 -UI` 通过：56 项规则/存储、3 项更新器、42 项私有原生检查、218 项界面检查；日志 `artifacts/live-resize-handoff-regression.log`，界面报告 `artifacts/ui-test-f034a0616d294dd9b0448f86794d3406/smoke.json`。覆盖八方向、取消恢复、实时队列、无任务栏/输入/置顶、松手即销毁、原有标签拆合及退出恢复。没有切换用户输入桌面。

- 最终发布包默认/软件渲染均 218 项通过，补测原生缩放中直接关闭也销毁临时 HWND：`artifacts/live-submit-final-default/smoke.json`、`artifacts/live-submit-final-software/smoke.json`。55 项样本的 16 帧平均分别 11.56ms/10.42ms，峰值 29.35ms/17.11ms；并未声称没有掉帧。发布日志 `artifacts/live-resize-package-final.log`。
- 已安装 `live-resize-submit-20261025`，18 个文件哈希与已测发布包相符。主程序 21820、恢复进程 26280 就绪，Explorer 67188 的启动时间不变。安装记录 `artifacts/live-submit-delivery.json`、`live-submit-installed-manifest.json`。
- 更新前后仍为 1 分区、1 分类、0 项归属，Panels/Collections/Membership 三份 SHA256 完全一致。停止后的备份 `artifacts/live-submit-before-install/workspace.db`；更新后 `artifacts/live-submit-after-install/snapshot.json`。没有恢复先前被用户清空的分组，未操控办公窗口。

已经请求用户实际拉伸确认跳动与延迟。真实桌面连续观感尚未确认，不能宣称闪烁彻底解决。

---

# Layered 实时呈现修订（2026-10-25，已安装，实机视觉待确认）

用户确认 screen-pixel-preservation 版本仍跳动，并明确拒绝边框预览/松手更新。本轮保留内容实时缩放。真实手势证据 `artifacts/actual-left-resize-screen-preservation.json` 显示旧策略执行 107 次、固定右边偏差和最终渲染按钮偏差均为 0；这些几何检查没有覆盖用户看到的闪烁，旧策略不能视为成功修复。

对本机 `D:/APP/XZDesktop` 4.1.0.6 做只读 PE 导入、导出和局部反汇编检查，未运行或修改小智程序，未破解加密资源。确认其实现引用原生 DuiLib/DUIThink；库中有离屏缓冲、UpdateLayeredWindow、OnSize/ReleasePaintScene 等路径。证据 `artifacts/xz-window-binary-evidence.json`、`xz-window-disassembly.json`。安装文件没有源码；导入表不能证明每个分区实际采用哪条路径，不宣称完整还原小智实现。

正式分区改用 WPF per-pixel layered 表面，默认渲染，移除旧像素保留/强制软件呈现补丁；当前背景仍纯色。分区尺寸、标题交互、文件归属和原生桥接协议不变。私有测试增加请求客户区绘图后按钮实际像素位置的检查；`PrintWindow` 在定位消息中强制取图可能画出旧布局，不能将这种主动绘图称为屏幕已呈现帧。因此只在定位返回及后续布局后做像素断言，并明确不替代真实屏幕连续验收。

- `scripts/test.ps1 -UI`：构建零警告、零错误；56 项规则/存储、3 项更新器、42 项私有原生检查及 216 项界面检查通过，`artifacts/layered-regression.log`。
- 最终自带运行时发布包默认渲染、软件渲染各通过 216 项界面检查：`artifacts/layered-release-default/smoke.json`、`artifacts/layered-release-software/smoke.json`。客户区绘图 `client-render-resize.json` 的 17 个采样都能找到按钮，右侧像素偏差为 0；源自 PrintWindow 请求绘图，不是屏幕视频。两个版本的 UsesPerPixelOpacity 均为 true；几何日志固定右侧和渲染后按钮偏差为 0。
- `layered-realtime-20261025` 已装入原 D 盘安装目录，并用原 Launch.vbs 重启：主进程 6228、恢复进程 36648，新的 session-ready 标记确认场景及原生接入就绪。18 个文件逐一核对哈希，原生桥接仍为 v5。Explorer 67188 的启动时间保持不变。见 `artifacts/layered-delivery.json` 和 `layered-installed-manifest.json`。
- 当前 1 分区、1 分类、0 项归属；更新前后 Panels、Collections 和 Membership 的 SHA256 完全一致。备份 `artifacts/layered-before-install/workspace.db`，更新后核对 `artifacts/layered-after-install/snapshot.json`。没有恢复用户主动清空的旧布局，没有创建任务栏测试窗口。

已请求用户实际左侧拉伸确认。测试工具的可控窗口列表中找不到正式 TOOLWINDOW，未改变窗口样式来绕过这一限制，也没有操作办公窗口。此前不同版本的用户失败反馈全部保留；当前不能宣称实际连续闪烁已消失。

---

# 缩放旧画面保留策略（2026-10-25，已安装，实机观感待确认）

用户已明确确认：完整客户区版、随后安装的固定 SoftwareOnly 呈现版均仍跳动。此前几轮私有窗口检查通过，不能用来宣称真实桌面连续缩放已经解决。

本轮读取两次真实左侧拉伸记录。默认呈现记录 `artifacts/actual-left-resize-before.json` 有 1141 个采样，软件呈现记录 `artifacts/actual-left-resize-software.json` 有 479 个采样；两次原生固定右边缘偏差、渲染完成后按钮偏差均为 0，但定位通知时内容仍可能是上一尺寸，软件记录最大中间偏差 181 物理像素。它们是几何日志，不是显示器像素录像；这只排除了实际右边缘持续往返及软件呈现单独有效的假设。

检查到完整客户区的 WM_NCCALCSIZE(TRUE) 原来直接返回 0。[Microsoft 的消息文档](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-nccalcsize) 规定这会将旧客户区画面按新客户区左上角对齐；原生右边缘固定并不能禁止这次旧图像平移。有效参数的私有窗口基线 `artifacts/pixel-copy-valid-baseline/client-pixel-preservation.json` 确认旧策略返回 0，并在新增断言失败；初次探针遗漏 WINDOWPOS 指针，已纠正，该初次失败不作为旧行为的证据。

现仅在原生缩放期间返回 WVR_VALIDRECTS，来源和目的取相同屏幕坐标的客户区重叠区域，同时移除该次定位的 SWP_NOCOPYBITS。未修改吸附、固定对边规则、分组数据或原生桥接代码。维持上个版本的窗口 SoftwareOnly 用于单变量比较，不将软件呈现本身视为修复。

- `scripts/test.ps1 -UI` 通过：Debug 构建零警告、零错误，56 项规则/存储、3 项更新器、42 项私有原生检查；完整日志 `artifacts/screen-pixels-regression-final.log`。
- 最终自带运行时发布包软件/默认进程呈现各通过 182 项界面检查：`artifacts/screen-pixels-release-software/smoke.json`、`artifacts/screen-pixels-release-default/smoke.json`。有效探针实际返回 1024，来源/目的矩形相同；实际 SetWindowPos 产生的 NCCALCSIZE 同样记录该策略，最终手势各有 2 次调用、0 次来源/目的平移。原四边缩放、最小尺寸、锁定、折叠、标签拆分合并、普通关闭保留布局、恢复协调检查继续通过。私有桌面从未切到用户输入桌面。
- `screen-pixel-preservation-20261025` 已安装至项目 D 盘，并通过原有 Launch.vbs 直接重启。主进程 5048、看护 18224，就绪标记确认展示、材质和原生接入；18 个文件哈希一致，原生桥接仍为 v5，Explorer 67188 未重启。交付 `artifacts/screen-pixels-delivery.json`、`screen-pixels-installed-manifest.json`。
- 当前 1 分区、1 分类、0 项归属，正常退出前后与安装后的完整分区及归属哈希一致；停止后的备份 `artifacts/screen-pixels-before-install/workspace.db`，对比 `artifacts/screen-pixels-after-install/snapshot.json`。保留用户当前布局，没有恢复先前清空的分组，没有创建任务栏测试窗口或操作办公应用。

已请求用户正常从左边框连续拉伸。当前仍不能宣称实机跳动已消除；混合 DPI、多屏、长时间交互也没有新增通过证据。下方为历史记录。

---

# 完整客户区框架与实际拖拽记录（2026-10-25，已安装）

用户确认纯色仍跳动，本轮不再改背景。审查发现原先测试主要比较布局/渲染完成后的矩形，没有检查原生裁剪区域及定位调用返回时的客户区。WindowChromeWorker 在 WM_WINDOWPOSCHANGED 后执行 _SetRoundingRegion；当前旧版实际存在独立 GDI 窗口区域。新增无独立裁剪区域断言在旧版失败，证据 `artifacts/frame-clip-baseline/native-frame-clipping.json`、同目录 organizer.log。该证据证明路径存在，不单独证明它是用户全部画面跳动的唯一原因。

正式窗口现不附加 WindowChrome，由 Windows.WindowFrame 提供完整客户区、原生边缘命中和非客户区处理；不创建 GDI 区域，不再运行 Worker 的区域重设路径。保留 WPF 单一不透明内容表面、系统缩放、Core 固定对边/吸附、无任务栏窗口。实现依据 [WindowChromeWorker 源码](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Shell/WindowChromeWorker.cs) 与 [HwndSource 的布局/渲染顺序](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/InterOp/HwndSource.cs)；没有把旧 issue 中的可见性描述直接当成本机根因。

- Debug 构建零警告、零错误；56 项规则/存储、3 项更新器、42 项私有原生检查通过，最终日志 `artifacts/full-client-verified.log`。最终发布包软件与默认渲染分别 179 项通过，报告 `artifacts/full-client-release-software/smoke.json`、`artifacts/full-client-release-default/smoke.json`。原生桥接 DLL 未修改。
- 新窗口 GetWindowRgn 无自定义区域，客户区大小及屏幕原点与窗口一致；真实 WM_GETMINMAXINFO 返回 520×400 物理像素，与 200% 下的 260×200 DIP 一致。证据各发布验证目录 native-frame-clipping.json、native-minimum-tracking.json。
- 最小宽度往返的 8 个请求，在 SetWindowPos 刚返回时即验证无额外区域、固定右边缘和按钮坐标，而非仅等 Render。随后渲染检查继续验证同样坐标；证据 minimum-resize-frames.json 的 ImmediateButtonError、ImmediateClip 与渲染后字段。原来的四边命中、锁定、折叠、拆出/合并、退出恢复继续通过。
- 正式实际拖拽新增本工具窗口几何记录，不显示任务栏测试窗口，不注入输入。每分区最多保留 256 样本，松手后异步覆盖 resize-trace-<PanelId>.json；包含窗口、客户区、原点、区域、原生消息、按钮坐标及渲染采样，不含图像或文件名。私有运行报告 `resize-runtime-trace.json` 验证结构和写入；不能将该私有记录冒充用户手势。
- 已安装 full-client-frame-20261025 并通过原启动器重启，18 个文件与发布包一致。主进程 14728 就绪；当前 1 分区、1 分类、0 项归属及完整布局哈希在更新前后相同，备份 `artifacts/frame-before-install/workspace.db`，对比 `artifacts/frame-after-install/snapshot.json`。没有恢复旧布局、操作办公应用或启用任务栏模式。

已向用户请求一次正常左侧拉伸，用真实记录检查剩余现象。目前首次读取尚无完成的用户手势记录；不能宣称用户桌面跳动已消失。下方为历史记录。

---

# 纯色对照与最小尺寸固定对边（2026-10-25，已安装）

用户反馈左右缩放仍有右边框和顶部按钮跳动，建议移除毛玻璃。本轮正式分区改为不透明纯色，壁纸图层折叠且无背景刷子；不再创建壁纸读取器、模糊任务或定时更换纹理。背景颜色仍可设置，移除透明度滑块，已有 Opacity 和颜色配置不做迁移。预览保留历史演示材质，不能作为正式分区材质来源。

另外复现了独立的边界错误：原 ConstrainNativeResize 先调用通用 ClampPanel，左侧拖过最小宽度时增大 Width，却未相应收回 X，导致固定右边缘偏移。新增约束断言在旧代码上失败，证据 `artifacts/solid-minimum-baseline/organizer.log`。现原生手势保存开始矩形，Core.ResizeFromOrigin 固定对边，再约束被拖动边；四个方向均有最小尺寸规则检查。这证明该几何路径存在问题，不能据此断言用户所有视觉跳动都由此引起。

- Debug 构建零警告、零错误；56 项规则/存储、3 项更新器、42 项私有原生检查通过，日志 `artifacts/solid-surface-regression.log`。原生桥接代码未修改。
- 最终发布包软件与默认渲染各 168 项通过，报告 `artifacts/solid-surface-release-software/smoke.json`、`artifacts/solid-surface-release-default/smoke.json`。纯色首帧准备、取消启动、同步中停止、拆分合并、普通关窗保留布局、无任务栏窗口均继续通过。
- 新增最小尺寸往返测试：请求宽度 400、260、250、100、390、40、300、260 DIP，左侧实际窗口右边缘一直为 1680 物理像素，设置按钮屏幕 X 一直为 1604，偏差为 0；证据各发布验证目录 `minimum-resize-frames.json`。这些是隔离窗口中的实际矩形与渲染后按钮坐标，仍不能代替用户桌面连续呈现视频。
- 已安装 `solid-surface-fixed-edge-20261025` 并通过原启动器正常重启，18 个文件与发布包哈希一致。主程序 55156、看护 28036，session-ready 明确记录 Material=Solid；Explorer 67188 未在此次更新中重启。更新前后当前 1 个分区、1 个分类、0 项归属及布局哈希一致，备份 `artifacts/solid-before-install/workspace.db`，对比 `artifacts/solid-after-install/snapshot.json`。交付核对 `artifacts/solid-install-verification.json`。没有启用任务栏测试模式或操作办公应用。

当前是纯色对照版。已确认移除正式毛玻璃管线和修复可复现的最小尺寸固定边缘错误，不能将此前多轮静态检查或本轮隔离通过写成真实桌面闪烁已完全消失。下方为历史记录。

---

# 拖动背景冻结与几何更新顺序（2026-10-25，修复已安装，实机验收未完成）

用户指出移动时旧位置的壁纸跟随分区移动、松手后跳成新位置，左右缩放有不同部分延迟的感觉。代码确认：RunMoveGesture 设置整个 PanelControl 的 BitmapCache；PanelControl 在移动中跳过背景更新，模型位置也只在松手时改变。另一个明确问题是 WM_SIZING 在系统实际应用尺寸之前，提前调用 CommitGeometry，触发内部尺寸绑定和背景原点更新。此前回归甚至把“移动时不更新背景”作为通过条件，因此不能用旧通过记录证明体验正确。

先新增整窗缓存断言，在旧实现上失败，证据 `artifacts/live-geometry-baseline/organizer.log`。本轮移除移动整窗缓存和跳过背景更新的分支；移动、原生缩放只在 WM_WINDOWPOSCHANGED 读取实际物理矩形，发布模型及壁纸坐标，发布过程中禁止反向 SetWindowPos。WM_SIZING 仅返回约束矩形。缩放时禁止复制旧客户区像素；撤销上轮 SoftwareOnly 进入/退出切换，保持现有渲染模式。依据 [WM_WINDOWPOSCHANGED 文档](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-windowposchanged) 和 [WPF HwndTarget 同步实现](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/InterOp/HwndTarget.cs)，保留 WPF 自身的窗口/渲染同步链。

- 52 项核心/存储、3 项更新器、42 项私有原生检查通过，最终日志 `artifacts/live-geometry-final-regression.log`；原生代码和 v5 DLL 没有修改。最终发布包软件/默认渲染分别 158 项通过，报告 `artifacts/live-geometry-final-release-software/smoke.json`、`artifacts/live-geometry-final-release-default/smoke.json`。新增普通窗口关闭转发退出意图、分类与归属不删除，以及正式分区不显示于任务栏的检查。
- 新检查验证 120 次实际窗口位移分别发布一次位置；每一步背景 Viewport 跟随实际矩形，ImageSource 保持共享。12 个手势中的渲染帧以及松手后的固定桌面点背景像素一致，没有松手换取样；证据各发布验证目录 `live-moving-background.json`。WM_SIZING 回放不会改变内部模型或背景，随后实际应用矩形才更新；48 次四边缩放范围、按钮锚点、背景位置仍通过。默认渲染 Tier=2、进程/窗口模式均为 Default，225 次布局/渲染观察的顶部按钮最大偏差 0。私有渲染不等于真实显示器连续视频。
- 更新前在线备份取得当前 2 个分区、5 个分类、93 项归属，位于 `artifacts/live-geometry-before/workspace.db` 和同目录 JSON。退出旧版时检测到恢复超时及残留租约，随后 Explorer PID 从 29752 变成 67188；未主动重启 Explorer，未取得故障模块，不能归因为本轮界面修订或宣称此恢复异常已解决。确认租约属于旧进程后，由恢复程序确认返回成功才清理并安装。
- 中间候选通过 `--diagnostic-ui` 启动主进程 23492。准备实机画面捕获时接口报 `Direct3D11CaptureFramePool.CreateFreeThreaded / 0x887A0005 / GPU 设备已移除`。本轮未注入鼠标或按键。两个窗口随后消失，数据库变成空布局；询问后用户明确说明是因为任务栏出现窗口，自己关闭两个窗口而导致分区解散，并要求不能显示任务栏窗口。
- 自动审批曾因空布局来源未确认而拒绝重启，之后用户亲自确认清空行为与原因。按此最新说明保留空布局，未恢复备份。最终删除任务栏/置前诊断模式；普通窗口关闭改为请求应用正常退出，恢复原生桌面并保存原分组，只有明确删除菜单能解除分区。已正常更新并通过原启动器重启，主进程 73060 就绪；18 个文件哈希核对通过，版本 `live-geometry-no-taskbar-20261025`。用户确认后的空布局与最终配置哈希一致，证据 `artifacts/live-geometry-confirmed-empty/snapshot.json`、`artifacts/live-geometry-final/snapshot.json`。之前的 2 分区、93 项备份仍保留，但没有擅自恢复。

尚未完成本轮实机连续拖动/缩放画面验收；不能把捕获接口故障解释为用户电脑显卡故障。任务栏显示及普通关窗解散分区已依据用户反馈修正，未把修正后的实机连续画面写成已验证。下方为历史记录。

---

# 启动、合并崩溃与缩放稳定性审查（2026-10-25，已安装）

本轮先保留现场日志再复现，未从截图直接推断原因。运行日志中的 `WindowChromeWorker._ModifyStyle / _HandleSetTextOrIcon / OverflowException` 已在私有桌面上复现：此前桌面承载给 WPF 窗口强制写入正数 WS_POPUP 样式，标题更新触发 IntPtr.ToInt32 溢出。证据 `artifacts/ui-attachment-crash-baseline/organizer.log`。修复后保留 WPF 自己的顶层样式，并把正式接入的同一段样式配置纳入回归。此前只测未接入的窗口，漏掉了这条生产路径。

其他已改动：壁纸材质在创建窗口之前准备；原生分组同步完成前分区内容不显示；启动、投影、停止串行化，取消后的异步续段不能重开窗口或写就绪标记；合并、拆分和布局调整若没有改变已分组 ID 集合，不再调用 Explorer 投影。原生 v5 拒绝 COM 消息泵中的嵌套修改，窗口销毁后延迟释放 broker，避免外层回调仍在使用对象时释放。未取得上一次 Explorer 崩溃的 faulting module，不能把此风险修复写成已证实的 Explorer 故障归因。

缩放时仅当前分区的 HwndTarget 临时使用 SoftwareOnly，退出或关闭时恢复原渲染模式，避免缩放时 HWND 与 GPU 表面异步更新；没有修改全局渲染模式。普通移动保留原路径。这是本轮的缩放修订，不能凭静态截图认定所有设备的连续闪烁已消除。

- 最终 Debug 构建零警告、零错误；52 项规则/存储、3 项更新器、42 项私有原生 Shell 检查通过。日志 `artifacts/stability-verified-regression.log`，原生报告 `artifacts/native-test-bf43864eb3d2491795411946c2ebe0fa/native-probe.json`，包括嵌套关停拒绝、40 次连接释放、嵌套窗口销毁。
- 最终自带运行时发布包软件/默认渲染各 151 项通过：`artifacts/stability-verified-release-software/smoke.json`、`artifacts/stability-verified-release-default/smoke.json`。新增真实生命周期协调器检查覆盖材质延迟、首帧与投影交接、20 轮拆分合并、同步中停止、启动取消、投影失败回滚、恢复失败保留 watchdog；每条边缘验证渲染切换及恢复。隔离测试没有切换用户输入桌面。
- 经用户本轮明确授权，使用 computer-use 技能操作工具自身窗口。由于生产 TOOLWINDOW 不被测试接口列出，真实鼠标检查使用 `--diagnostic-ui`，只将工具分区显示到任务栏并置前，不操作办公应用。实际完成左边缘收缩、合并标签拖出成为独立分区、将分区拖到另一分区标题栏合并。主程序 71696 和 Explorer 29752 均未因这些动作退出，没有新增 organizer.log 异常。接口只提供动作后截图，未取得连续高帧率画面；不能据此证明快速往返时完全无闪烁，也不能用诊断层级替代正常桌面层级验收。
- 实机结束主程序 71160 后，恢复进程 18268 退出，租约自动清理；Explorer 29752 未重启。检查脚本未持有恢复进程的退出句柄，ExitCode 为 null，未把它写成退出码 0 的证明。正常 `--quit` 亦完成恢复并退出。
- 安装在 `D:/coding/桌面整理/installed/桌面整理工具`，版本 `session-stability-20261025`、原生 v5，18 个文件哈希与发布包一致。真实测试后仅还原测试改变的分区几何、ID 和标签排列，保留当前项目元数据；前后 3 个分区、5 个分类、93 项归属及分区状态哈希完全一致，证据 `artifacts/stability-before/snapshot.json`、`artifacts/stability-final/snapshot.json`。最终通过原 Launch.vbs 正常启动，已退出诊断模式，主进程 55040、恢复进程 37744；就绪标记同时确认投影、材质和展示。没有搬移或删除真实文件。
- 真实系统背景菜单只读组合检查保留系统项目，证据 `artifacts/stability-live-menu-readonly.json`；未显示/点击实际桌面菜单。原生刷新绘制排除分组项由私有 Shell 测试覆盖，不能算真实 Explorer 刷新录像验收。

仍未覆盖：快速缩放连续画面的完整闪烁验收、正常桌面层级下的长时间交互、真实桌面刷新连续帧、Explorer 主动重启、多屏插拔及混合 DPI。没有把这些项目标成通过。下方各段是旧版本历史，不能覆盖本轮结论。

---

# 原生缩放表面和标题栏合并（2026-10-24，已安装）

用户反馈上一版仍出现白框、背景脱离和按钮跳动，并要求先检查；同时要求合并只发生在目标标题栏。修改运行版前记录旧原生表面契约：清屏 alpha=0、窗口背景 alpha=0；新增不透明表面断言在旧代码上失败，证据 artifacts/ui-native-surface-baseline/native-surface-contract.json。此前只检查软件布局不能证明原生合成正常，该证据本身也不等于已经捕获真实白框画面。

本次移除整窗 DWM 玻璃扩展，窗口和清屏层改为不透明，保留壁纸毛玻璃；四边改用 WindowChrome 系统缩放，WM_SIZING 只约束矩形并更新元数据，不回调定位形成第二个控制链。合并区限定为标题左侧 6–32 DIP 高的条带，排除边缘及操作按钮；内容区和轻微接触不合并。

- Debug 构建 0 警告、0 错误；52 项规则、3 项更新器、39 项私有原生检查及 91 项界面检查通过，日志 artifacts/test-native-resize.log。最终自带运行时 Release 分别通过软件和默认渲染的 91 项界面检查，报告 artifacts/ui-native-resize-release/smoke.json、ui-native-resize-release-default/smoke.json。
- 原生 WM_NCHITTEST 实际返回四边系统缩放代码，锁定后返回客户区；原生 WM_SIZING 消息回放每种渲染各 48 次，窗口、客户区和内容范围一致，标题按钮最大偏差为 0，清屏 alpha 始终 255，固定桌面点背景未拉伸；取消恢复原矩形且解除交互暂停。证据各目录 native-surface-contract.json、native-sizing-frames.json。默认渲染报告 ProcessRenderMode=Default、Tier=2；测试桌面从未显示或切换。
- 合并回归覆盖目标标题条允许、内容区/边框/顶边/设置按钮区域拒绝，以及 OLE 标签内容区拒绝；既有拆分、回滚、拖放排序、折叠和布局持久化继续通过。
- 检查与双渲染发布包验证全部完成后才安装 native-resize-title-merge-20261024。18 个文件哈希一致，主程序 PID 54748、恢复 PID 36732，首次原生接入成功；未重启 Explorer、未修改 NativeBridge、未操作办公窗口或输入设备。
- 更新后仅以只读 API 检查四个实际分区的物理窗口与客户区尺寸全部一致，证据 artifacts/native-resize-live-extents.json。这是静态范围检查，未执行真实拖动。重启前后 4 个分区、5 个分类、93 项归属及分区状态哈希一致，备份 installed/backup-before-native-resize，交付 artifacts/native-resize-delivery.json。

真实显示器上快速缩放时是否仍有白框、画面脱离或闪烁，仍需用户复测。没有将私有渲染、消息回放或静态范围检查写成真实 GPU 合成观感已经通过；混合 DPI、多屏插拔和 Explorer 重启兼容性也未因此视为通过。

---
# 顶部按钮缩放中途回跳（2026-10-24，已安装）

用户再次确认左右缩放时，锁定、折叠和设置按钮仍会跳动。新增全过程位置跟踪后，旧代码在私有桌面重现：原生窗口仍为 790 DIP，内容提前排为 788 DIP，右侧按钮产生 -2 DIP 偏差；每次拖动都会出现同类中间布局。此前仅比较最终位置的检查没有覆盖这个问题，不能继续视为该交互已修复。基线证据 artifacts/ui-header-baseline/organizer.log、header-resize-frames.json。

本次移除生产内容独立的模型宽高绑定和提前 Measure/Arrange，内容只随实际原生客户区拉伸；预览 Canvas 保留原绑定。壁纸按桌面坐标裁切、既有缩放同步和标签拆合功能保持。

- Debug 0 警告、0 错误；52 项规则、3 项更新器、39 项私有原生检查、77 项界面检查通过，日志 artifacts/test-header-anchor.log。最终自带运行时 Release 同样通过 77 项界面检查，报告 artifacts/ui-header-anchor-release/smoke.json。
- Debug 记录 224 次、Release 记录 226 次布局和渲染过程，覆盖左右两边慢速收缩与各 20 次快速双向往返，三个顶部按钮相对实际原生右边缘的最大偏差均为 0 DIP。证据 artifacts/ui-header-anchor-release/header-resize-summary.json、header-resize-frames.json；私有桌面采用 200% DPI 与软件渲染。这仍不能代表真实 GPU 合成的最终观感。
- header-anchor-20261024 已安装并按既有授权直接重启，18 个文件校验一致，主程序 PID 34528、恢复进程 PID 47616，原生接入就绪标记成功。旧恢复成功后才应用更新；NativeBridge 未变，未重启 Explorer，也未操控办公窗口或输入设备。
- 重启前只读 SQLite 在线备份至 installed/backup-before-header-anchor。重启前后 3 个分区、5 个分类、93 项归属及完整分区状态哈希一致。交付 artifacts/header-anchor-delivery.json，配置对比 header-config-before.json、header-config-after.json。

真实显示环境下的慢速、快速拉伸观感仍待用户复测；未将硬件合成、多屏混合 DPI 或鼠标交互写成通过。

---
# 标签即时拆出与重叠窗口稳定性（2026-10-24，已安装）

正式标签拖动改为即时拆出独立窗口并沿用系统移动循环，松手留在桌面或合并到目标；取消或失败恢复原标签位置。修复后台将所有分区逐个插到桌面正上方导致的重叠窗口层级来回变化，创建和拖动时只提升当前分区。合并区域内暂停邻居吸附，避免与跟随鼠标相互干扰。

- Debug 构建 0 警告、0 错误；52 项规则、3 项更新器、39 项私有原生检查和 74 项界面检查通过，日志 artifacts/test-tab-gesture.log。最终发布包增加窗口创建失败回滚检查后通过 75 项界面检查，报告 artifacts/ui-tab-gesture-release/smoke.json。
- 私有顶层窗口连续 500 次维护不改变重叠前后顺序；提升当前窗口后连续 100 次维护仍保持顺序；打散的窗口组只修复一次。测试先移除了 WinForms 的隐式 owner 以匹配生产无 owner 窗口；此前失败的布局与生产拓扑不同，修正测试后通过，报告 artifacts/native-tab-gesture/native-probe.json 及最终 test-tab-gesture.log。
- 界面检查覆盖拖动尚未结束时独立窗口已出现、桌面任意落点保留、原分区位置不变、分类身份和项目归属不变、手势期间不枚举/保存、合并后临时窗口关闭、取消恢复顺序和选择、手势及窗口创建失败回滚。未切换输入桌面或注入实际鼠标键盘。
- tab-gesture-20261024 已安装并按既有授权重启，18 个程序文件哈希一致，主程序 PID 42052、恢复进程 PID 70320，首次原生接入标记成功。NativeBridge DLL 未变，未重启 Explorer。旧恢复多次返回 1，稍后再次执行返回 0 后才应用更新；未绕过恢复确认。
- 只读 SQLite 在线备份位于 installed/backup-before-tab-gesture。重启前后 3 个分区、5 个分类、93 项归属，以及全部分类内容与分区状态哈希一致。交付 artifacts/tab-gesture-delivery.json，配置对比 tab-config-before.json、tab-config-after.json。

真实鼠标拖动接续是否顺畅、快速拆出/合并、重叠视觉效果、混合 DPI 和多屏环境仍由用户复测。私有窗口层级与元数据回归不能代替上述真实交互验收。

---
# 缩放内容和毛玻璃闪烁（2026-10-24，已安装）

用户反馈上一版只稳定了外框，内容图标、顶部按钮和背景仍会跳动。本次补齐自定义缩放的 WPF 交互呈现同步，原生尺寸改变前准备内容布局，启用像素对齐；壁纸改为按显示器尺寸和桌面坐标裁切，避免拖动时拉伸旧取样、释放后再次跳变。Explorer 接入及原生 DLL 未修改。

- Debug 构建 0 警告、0 错误；52 项规则、3 项更新器、36 项私有原生和 66 项私有界面检查通过，日志 artifacts/test-resize-render.log。最后增加关闭缩放窗口的清理检查后，最终自带运行时 Release 通过 67 项界面检查，报告 artifacts/ui-resize-render-release/smoke.json。
- 新增检查逐帧核对：左边缩放保持右边缘；原生窗口通知前内容布局已准备；标题按钮贴右、文件图标边距固定；同一桌面位置的背景像素在缩放中和释放后不变；右边缩放复用同一纹理；呈现同步消息成对发送；关闭时释放交互状态。图像证据 partition-left-resizing.png 仅来自私有桌面的模拟分区。
- 已安装 resize-render-20261024 并按既有授权直接重启本工具，18 个文件校验一致，主程序 PID 42180、恢复进程 PID 72376，首次原生接入标记确认成功。更新前后 3 个分区、5 个分类、93 项归属及完整分区状态哈希一致。配置在线备份位于 installed/backup-before-resize-render；交付 artifacts/resize-render-delivery.json。
- 没有使用 computer-use、SwitchDesktop、输入注入或重启 Explorer；缩放生命周期消息仅发给本进程自己的窗口。真实鼠标快速往返拖动的观感、实际显示帧率和混合 DPI 环境仍由用户复测，不以静态渲染检查视为实机通过。

---
# 缩放、标题合并和拖放反馈（2026-10-23）

本次修正左侧收缩时的原生位置/尺寸应用顺序；标题直接合并、分类标签拖出拆分；文件排序插入线与向下移动索引补偿；菜单打开与桌面事件的重复扫描；顶部锁定按钮和菜单精简。

- Debug 构建 0 警告、0 错误；52 项规则/存储/拖放检查、3 项更新器检查通过。日志 artifacts/test-interaction-feedback.log。
- 私有原生 Shell 视图 36 项通过，报告 artifacts/native-test-6aaecf76f2bd4fbcaf2947007d8a2d8d/native-probe.json。200 次菜单查询共 2ms，未创建 broker 或扫描文件；焦点、选择、状态和位置通知不扫描；重复归属对账不扫描；刷新通知合并，刷新后绘制仍排除已分组项。这是私有控件结果，不能推算真实 Explorer 菜单总耗时。
- Debug 与自带运行时 Release 均通过 59 项私有界面检查；发布证据 artifacts/ui-interaction-feedback-release/smoke.json。新增逐次左侧缩放原生矩形检查，右边缘保持固定且列表行未替换；插入线位置与落点一致；取消清理；标题合并、拆分、再合并及锁定拒绝。partition-insertion.png 为实际分区控件渲染。
- 新版安装并通过原有启动器重启，18 个载荷文件与清单哈希一致。主程序 PID 71748、恢复进程 PID 52804；session-ready.json 确认首次原生投影成功。Native v4 DLL SHA256 为 95E204C971114589473A5A43B14BEE673653772000F2C7872B76F4374064AE2F。旧恢复程序首次返回 1，随后重试返回 0 并清理旧租约后才应用新版本；未重启 Explorer。
- 重启前通过只读 SQLite 在线备份至 installed/backup-before-interaction-feedback，重启前后 2 个分区、3 个分类、93 项归属，以及完整分区状态和分类内容哈希一致。证据 artifacts/interaction-config-before.json、interaction-config-after.json、interaction-session.json、interaction-installed-manifest.json。

没有使用 computer-use、SwitchDesktop、输入注入或操作办公窗口。真实鼠标拖动/拆分合并的手感、左右缩放视觉稳定性、原生菜单和刷新实际耗时由用户复测；混合 DPI、多屏插拔和 Explorer 重启兼容性没有因此视为通过。

---

# 分区交互与折叠（2026-10-23，已安装）

已安装 panel-usability-20261023 并按既有授权直接重启本工具。主程序 41256、恢复进程 27048；15:55 首次原生对账完成，15:57 复核就绪标记和看护仍存活。18 个更新文件逐个校验，原生组件 SHA256 与上一版一致，未重启 Explorer。现有 2 个分区、3 个分类、93 项归属及展开几何哈希均不变，桌面启动器指向当前安装目录。交付 artifacts/panel-usability-delivery.json；备份 installed/backup-before-panel-usability/20261023-154750/workspace.db。旧会话首次恢复确认未成功，复核重试成功后才应用更新。

- 49 项规则/存储/拖放检查、3 项更新检查、32 项私有 Shell 检查、47 项私有 WPF 检查通过，Debug 0 警告、0 错误。日志 artifacts/test-panel-usability.log；Release 发布包同样通过 47 项检查，artifacts/ui-panel-usability-release/smoke.json。
- 验证固定鼠标起点的吸附拉开，四边缩放对齐且保持对边，超出距离释放对齐，最小尺寸限制；实际底边手势经控件处理后对齐参考分区，继续拖动能够拉开。
- 验证单层分类标题，右键直接生成连续且不重复的“待命名分区”，折叠隐藏正文和计数、原生窗口缩为 38 DIP；折叠后移动到工作区底部、刷新、展开均保留高度和归属，展开收回可用区域，复用原列表行。SQLite 往返保留折叠状态和展开几何。
- 长列表实际滚动条占宽为 4 DIP，覆盖局部系统滚动条尺寸资源，不能只检查独立 ScrollBar 的 Style.Width。私有原生窗口按实际 DPI 构造，完整渲染单层标题和长列表，证据 artifacts/ui-panel-usability-release/partition.png、partition-long-list.png。

未使用 computer-use、输入注入或切换输入桌面；未进行真实鼠标拖动、缩放或菜单点击。实际跟手感、混合 DPI 和多屏仍由用户复测，私有消息/控件测试不能替代。

# 刷新绘制前过滤 v3（2026-10-23，已安装，交互待复测）

最终安装与重启已完成。主程序 47216、恢复进程 45000；首次完整原生对账完成后在 14:27 写入 session-ready.json，14:29 再次确认存活。实际 broker 与桌面视图同属 Explorer 12336 的线程 12360，Explorer 自 10 月 19 日启动，本轮没有重启。安装原生 DLL 的 SHA256 与实际载入版本一致。原有 2 个分区、3 个分类、93 项归属及分类内容哈希保持一致，桌面“桌面整理工具”启动器指向当前安装路径。交付记录 artifacts/refresh-v3-delivery.json；配置已在线备份至 installed/backup-before-refresh-v3/20261023-125031/workspace.db。

首次安装检查曾误把写入恢复租约当作操作完成，实际后续触发了 2 秒通信超时并恢复桌面。现改为只有首次对账及启动流程全部成功才写就绪标记，停止会话即删除。原生通信等待允许系统回调，能力探测上限 1 秒、元数据投影与恢复上限 10 秒。模型修改期间的重入 WM_PAINT 验证脏区，完成后重新失效，避免无限重复绘制；不隐藏原生窗口。最终启动已取得完整成功标记，而非仅看到进程或租约。

此前自动审批拒绝线程钩子方案后未执行；用户获知可能挂起或崩溃 Explorer 的风险，并在本轮明确回复“允许”，才实现和验证 v3。测试不切换输入桌面、不注入输入、不重启 Explorer、不操作办公窗口。

私有 Shell 检查新增：不同 STA 初始化时 broker 与 ListView 在同一线程；视图线程停止派发时 1500ms 初始化请求超时撤销，迟到消息不改动模型；连续 10 次刷新逐帧进入原生绘制时未包含分组项；同步退出完成后再回复，随后可重连。普通文件、重命名、移出和主进程异常结束恢复检查保留。生产 DLL 不导出私有测试入口。

私有测试中的 Thread.Join 会派发 STA 消息，不能模拟线程繁忙；现用不派发消息的 kernel wait，只包住绑定返回，随后恢复消息循环让测试自己的 COM 引用正常释放。该检查不意味着所有 Shell COM 调用都有超时。

启动换载诊断发现：只修改菜单 CLSID 或注册名称，再查询背景菜单，当前 Explorer 仍未加载新版 DLL。已改为独立启动握手。同步钩子内调用 Shell COM 返回 RPC_E_CANTCALLOUT_ININPUTSYNCCALL (0x8001010D)，因此钩子只建立临时消息窗口并投递任务，返回后才初始化 COM 视图。真实后台空连接初始化成功，没有刷新桌面或修改项目。

测试中由另一个进程首次将测试 DLL 载入私有视图线程，检查 broker 与视图线程一致，然后恢复退出；跨进程超时撤销和非桌面窗口拒绝同样通过。此私有入口及属性解析仅存在于 Test.dll，生产 DLL 不导出私有初始化入口。最终 32 项私有 Shell 检查、39 项规则、3 项更新及 37 项 WPF 检查通过。证据 artifacts/test-refresh-v3-final.log。真实鼠标刷新与拖动仍由用户复测，不能据此认定实机无闪现或保证帧率。

真实 Explorer 的加载结果、用户实际刷新效果和拖动帧率需分开记录；私有绘制检查不能直接认定实机无闪现。

# 吸附、四边缩放、合成与刷新过滤（2026-10-23）

后台回归：39 项规则/存储/拖放检查、3 项更新检查、19 项私有原生 Shell 检查、37 项私有界面检查通过。绘制前过滤试验在私有视图中通过，但实机发现线程条件不符；线程钩子方案被自动审批拒绝，本次已撤回并恢复原生 v1 适配器。刷新闪现尚未修复。吸附验证工作区四边、分区相邻/对齐及超出距离不吸附。界面验证非 layered 展示、四边 grips 和细滚动条。最终交付回归日志 artifacts/test-snap-edges-safe.log。

系统合成的实际拖动帧率、真实 Explorer 刷新及鼠标边缘操作仍待用户复测；私有测试不等同于这些实际交互。

# 分区拖动响应修复（2026-10-22）

用户确认基础分区已经可用，并反馈拖动整个分区不跟手。本次只修改分区交互、几何更新和后台工作调度，不改变分组身份、文件操作或原生图标接入协议。

用户随后授权直接重启：先以 SQLite 只读连接在线备份，再结束旧工具并等待其恢复进程完成恢复，应用并校验 18 个更新文件，通过原启动器启动新版。新主程序 PID 45472、看护 PID 59944；恢复租约包含 93 个原生项目。重启前后 2 个分区、3 个分类、93 项归属及分类内容哈希一致。未重启 Explorer 或其他应用，未使用输入注入。交付见 artifacts/drag-restart-delivery.json 与 artifacts/drag-config-after-restart.json。新版 Release 同样通过 34 项私有界面检查，实际鼠标跟随手感仍待用户反馈。

- 正式标题拖动改用 Window.DragMove 的系统移动循环。拖动中保留背景取样并缓存内容，松手一次提交位置；删除每次坐标通知重复移动窗口的链路。
- 移动/缩放期间延后目录刷新、SQLite 保存、原生同步及壁纸应用。释放后合并一次待处理刷新。列表缩放复用已有行，屏幕坐标以固定起点计算，避免控件移动导致相对增量反馈。
- 最终 Debug 构建 0 警告、0 错误；35 项规则/存储/拖放检查、3 项假目录更新检查、19 项私有 Shell 检查、34 项私有界面检查通过，日志 artifacts/test-drag-performance.log。
- 新增 10 项交互检查使用 55 项列表：120 次窗口位置变化期间元数据不变、壁纸刷子不变、无目录读取或保存、无列表行替换；释放只提交一次坐标并合并刷新；缩放 30 次仍保留行，检查物理尺寸与 WPF 逻辑尺寸一致；无位移和异常路径释放交互状态及缓存。
- 私有桌面按窗口实际 DPI 检查物理/逻辑坐标。程序内移动和模拟消息循环不能证明真实鼠标跟随帧率；系统 DragMove 的实际手感由用户复测。不使用 computer-use、SwitchDesktop 或输入注入。

# 当前状态：原生桌面分区重构（2026-10-22）

正式路径已改成 Explorer 原生桌面 + 独立分区窗口。没有重画散放图标，没有全局隐藏原生图标窗口。用户确认自行测试真实桌面后，候选版已安装到 installed/桌面整理工具；17 个程序文件与已测发布包哈希一致，workspace.db 安装前后 SHA256 一致。原桌面快捷方式已核对并更新，旧版程序由更新器备份，配置另存 installed/backup-before-native-refactor/20261022-214439-131。安装时工具未运行，未启动新程序、未注册或加载真实 Explorer 扩展，未操作办公窗口。交付记录 artifacts/native-install-delivery.json。

## 已验证

- Debug 构建 0 警告、0 错误；日志 artifacts/test-native-refactor.log。
- 自带运行时 Release 候选包完成；发布包同样通过 24 项私有界面检查（artifacts/ui-native-release/smoke.json），原生 DLL 哈希与通过隔离测试的产物一致。portable.mode 保证候选程序的数据留在 D 盘。未暂存自动更新。
- 35 项 Core、SQLite、菜单组合、材质迁移、Shell 拖放格式检查通过。包括 CIDA 的数量、偏移、终止校验，以及解析稳定身份后源文件内容不变。
- 更新脚本 3 项在假安装目录通过，包括 Windows PowerShell 5 更新、损坏载荷拒绝和隐藏脚本启动，不启动实际应用。
- 私有桌面原生 Shell 视图 19 项通过。真实 owner-data ListView、逐项移除、视图计数和选择计数一致、文件未删除、刷新恢复，以及通过原生 DLL 仅发送 ID 的收起、刷新后保持分组、重命名身份保持、移出恢复、模拟主进程被结束后自动恢复。报告 artifacts/native-test-dbddb18a7ee34b3ca6e5e7131ffd36b3/native-probe.json。
- 私有桌面 WPF 24 项通过。正式 PanelWindow 尺寸等于分区且只包含一个 PanelControl；无变化刷新保留行与标签；验证列表、灰色材质、壁纸取样、元数据合并拆分、删除释放和存储。其余 SurfaceWindow 检查仅适用于预览，不能作为正常桌面兼容证据。报告 artifacts/ui-test-d5ae31c9d51a4726814e51ee2448d38d/smoke.json；partition.png 是实际分区控件渲染，preview.png 是模拟全景。
- 前期真实桌面只读查询获得 164 个项目，用时 113ms；旧接口跨进程 QueryInterface 不可用。证据 artifacts/native-overlay-capability.json。此探针未修改桌面，不能证明新原生组件可以在真实 Explorer 中加载。

## 尚未验证，不能认定可用

- 真实 Explorer 的 COM 扩展加载，以及旧逐项接口在实际桌面进程的可用性。
- 用户鼠标从真实桌面拖入/拖出分区、背景菜单位置及原有系统选项。
- 真桌面刷新、Win+D、回收站操作、主程序异常退出、Explorer 重启后的全链路恢复。
- 混合 DPI、多屏插拔、虚拟桌面、第三方桌面软件与动态壁纸、大量图标和长时间运行。

用户办公期间不执行这些实机动作。只读查询、私有 Shell 视图和 WPF 检查不能替代上述验收。生产 DLL 不含测试绑定入口；隔离测试使用单独 Test.dll，且不注册实际 Explorer。候选版已直接安装，待更新目录已清空；真实桌面由用户自行测试，安装过程不自动启动。

---

# 历史记录：下述旧架构证据不能代替当前实机验收

# 验收记录

## 系统右键与灰色毛玻璃修订：2026-10-22

- 背景菜单改为实际桌面 Shell 菜单，保留系统命令和扩展，只追加工具入口。程序读取 Shell 的图标尺寸、间距、显示状态，并在用户执行菜单命令后同步散放图标实际排序变化。
- 默认分区为 #1E1E1E、深浅 0.60，壁纸后台取样并模糊，文字和图标不模糊。旧默认蓝色经备份后迁移，自定义颜色保留。无效的壁纸显示器记录按项跳过，壁纸 API 不可用时使用静态壁纸读取接口回退。
- Debug 构建 0 警告、0 错误；31 项规则、数据库、菜单命令保留和模糊检查通过。隔离 WPF 的 21 项检查通过，新增材质对齐、移动后取样、灰色透明、显示状态、尺寸缩放、排序同步及自定义位置保留，证据为 `artifacts/ui-gray-glass-final/smoke.json` 和同目录的 `preview.png`（只含模拟内容）。
- 当前会话后台只读菜单检查：系统提供 18 项（含分隔线），追加后为 21 项，原有查看、排序、刷新、新建、显示设置、个性化及扩展均在；实际尺寸读取为 48，间距为 156×198。没有显示弹出菜单或调用菜单命令。证据为 `artifacts/native-menu-gray-glass.json`。
- 壁纸后台只读检查：两个屏幕分别生成 780×496、960×516 的模糊帧，使用了两屏的壁纸文件，未截屏。证据为 `artifacts/wallpaper-gray-glass.json`。
- 更新脚本在 Windows PowerShell 5 的独立假安装目录验证正常更新且配置不变、损坏载荷在替换前拒绝、隐藏启动脚本能够运行且不启动应用，共 3 项通过。脚本宿主在受限沙箱中无法启动子脚本，在获准的后台环境中通过。更新只在用户退出后下次启动应用，不能在办公期间强行停止现有进程。
- Release 发布包通过相同的 21 项私有桌面检查，证据为 `artifacts/ui-gray-glass-release/smoke.json` 及同目录模拟预览图。16 个更新文件已暂存到 D 盘安装目录的 `pending-update`，并逐个校验哈希；原桌面快捷方式已改用隐藏启动入口。暂存前后实际主程序 PID 同为 65104，没有停止或重启。运行中数据库保持打开，未能直接比较原库哈希；暂存脚本不写 workspace.db。交付记录为 `artifacts/gray-glass-delivery.json`。

尚未进行真实菜单的点击、扩展动态子菜单、系统尺寸/显示切换、混合 DPI 多屏视觉对齐、Explorer 重启及接管恢复的交互验收；只读枚举和隔离测试不能据此标为实机通过。当前工具仍在运行，交付采取暂存更新，保持当前会话不变。

## 本次修订：2026-10-22

用户反馈原版本隐藏系统图标后展示不可见，且管理窗口不符合直接整理桌面的预期。本次删除管理窗口，改为桌面右键直接创建分区；展示窗口保持顶层桌面层级，不再跨进程成为 Explorer 子窗口。增加首帧、展示覆盖、窗口可见性和恢复进程检查后才交接图标层；空白处增加最小 alpha 以接收右键。

用户要求办公期间不再使用 computer-use 或接管当前桌面测试。测试实例已停止，执行恢复命令返回 0；修订版更新后保持停止，不自动启动。

## 本次已验证

- Debug 构建：0 警告、0 错误。
- Core / SQLite：21 项检查，覆盖单一归属、合并拆分、删除释放、重命名、配置校验、显示器丢失后校正、源文件路径与内容不变、数据库往返和备份导入。
- 隔离 WPF：14 项检查通过，使用 12 个模拟图标、独立配置和私有 Windows 桌面。验证正常展示层已有散放图标、无管理工具栏、空白像素 alpha 与 WPF 命中测试、右键菜单直接创建分区、连续默认名称不重复，以及原有的唯一呈现、合并拆分、列表模板、删除释放、源位置保持和保存重读。
- 测试入口：`scripts/test.ps1 -UI`。私有桌面启动器只创建和关闭自己的桌面，不切换输入桌面、不注入输入、不调用桌面承载器。受限沙箱创建私有桌面返回拒绝访问，测试直接失败；在获准的后台进程中运行通过，没有退回用户桌面。
- 本次隔离报告：`artifacts/ui-isolated-desktop-fix/smoke.json`。
- 自带运行时的 Release 发布包通过相同的隔离检查，报告为 `artifacts/ui-isolated-release/smoke.json`。后台更新到 `installed/桌面整理工具` 后，主程序、Windows 适配器和恢复进程文件哈希与已测发布包一致；原有 `workspace.db` 更新前后哈希一致，`portable.mode` 保留，未自动启动。旧二进制备份在 `installed/backup-before-desktop-fix/binaries-*`。
- 实机开关拦截已验证：未添加 `-AllowInteractiveDesktop` 的 `-Native` 请求在构建和测试启动之前报错退出。

这些界面检查使用渲染和程序内事件，不等同于真实鼠标右键和 Explorer 承载验收。

## 本次尚未验证

用户办公期间不进行真实桌面测试。修订后的正常桌面右键、窗口层级、Win+D、回收站操作、强制结束及 Explorer 重启恢复均待用户空闲时验收，不能以之前版本的通过记录替代。

仍需覆盖不同 Windows 11 版本、100%/150%/200% 及混合 DPI、多屏插拔、长时间运行、其他 Shell 扩展菜单、外部拖放与剪贴板、回收及永久删除提示、500 项压力场景。发布仍为 0.1 测试版。

## 历史证据的范围

之前版本曾通过原生宿主与恢复进程的 6 项检查、Shell 临时文件的 6 项检查、WPF 的 8 项检查，并在演示中检查过鼠标拖放。但这些未能发现用户正常桌面展示不可见的问题；历史 WPF 自动断言不能据此认定正常桌面已可用。桌面承载实现已改动，对应实机验收需重新执行。

需要真实会话的命令为 `scripts/test.ps1 -Native -Shell -AllowInteractiveDesktop`，仅在用户明确同意当前测试时机后执行。普通构建与隔离回归不需要操作用户窗口。

最终恢复与交付：撤回原生 subclass / 线程钩子后，交付原生 v1 加非 layered 合成、吸附、四边缩放和细暗滚动条。新版启动 PID 55944、恢复进程 29308，分类归属通过只读对比。失败启动遗留租约已由自带恢复程序成功恢复后清理。刷新闪现未解决；自动审批拒绝进入 Explorer UI 线程的钩子方案，未执行，不得标为完成。
