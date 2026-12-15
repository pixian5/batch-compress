# 批量压缩解压工具

[![CI](https://github.com/pixian5/batch-compress/actions/workflows/ci.yml/badge.svg)](https://github.com/pixian5/batch-compress/actions/workflows/ci.yml)

跨平台桌面批处理工具，使用 Avalonia UI 和 .NET 11 构建。应用通过 RAR/WinRAR 与官方 7-Zip 命令行程序执行压缩和解压，界面与业务逻辑均可运行于 Windows、macOS 和 Linux。

当前版本为 `0.8.52`。版本号由根目录 `VERSION` 文件统一维护。

Windows64本机打包：`pwsh -File scripts/package-windows.ps1`；验收：`pwsh -File scripts/verify-windows.ps1`；最终包边界验收：`pwsh -File scripts/verify-windows-boundaries.ps1`；解压内容与备用流验收：`pwsh -File scripts/verify-windows-extraction-proof.ps1`；扩展数据与权限验收：`pwsh -File scripts/verify-windows-full-data.ps1`。产物位于 `.artifacts/dist/`，附带SHA-256（文件摘要）。

## 当前开发进度

**0.8.52** 修复了服务器普通用户在扩展数据模式下压缩和解压只读文件、目录时的权限问题。使用 TAR（归档格式）时，程序会复核用户扩展属性和访问控制列表。若来源目录禁止删除子项，程序会保留原件和已生成的归档，报告后处理失败。

0.8.52 服务器补测覆盖 72 组分卷。60 组异常均被实际解压拒绝，其中 42 组通过预检。并发耗尽句柄时，6 组保留项改为单路重试后完成。扩展权限模式在提交时也需要足够的文件句柄。[当前开发进度](docs/20261215-1534-当前开发进度-GPT-6.md) · [下一步待实现](docs/20261215-1534-下一步待实现-GPT-6.md) · [服务器补测](docs/20261215-1534-服务器分卷预检与句柄上限及租约补测-GPT-6.md)

[0.8.52 双平台验收](docs/20261215-1439-服务器只读权限修复与扩展验收-GPT-6.md)中，两端各回归 187 项，Windows x64（本机 64 位）179 通过、8 跳过，Linux x64（服务器 64 位）184 通过、3 跳过，均为 0 失败。无窗口界面各 10 项通过。本机发布包 101 项、服务器发布包权限 15 项和读写属性对照 12 组全部通过。服务器另完成 10 组真实低空间与恢复测试。

[0.8.51 的来源恢复与中断重试](docs/20261215-1313-来源按缺失成员恢复与中断重试验收-GPT-6.md)支持复用已核验的隔离成员，只补齐缺失的文件和子目录。不能安全复用时仍可能需要一份完整副本的空间。

[0.8.49 的扩展数据权限与性能观测](docs/20261215-0332-扩展数据权限支持与性能观测及双平台验收-GPT-6.md)记录了扩展 WIM（映像归档）和 TAR（归档格式）的数据与权限范围。扩展模式要求新成员目标，不支持密码、更新、分卷或附件。现有性能样本尚未证明整体提速。

恢复管理位于“开始”页，损坏和未知记录只读保留，合法非活动任务确认后恢复，扫描和恢复复制支持取消。上一轮七项数据保护与恢复修复见[0.8.48报告](docs/20261214-2038-七项数据保护与恢复问题修复及双平台验收-GPT-6.md)。

**默认仍测win64，服务器Linux测试已获明确授权；WSL（Linux子系统）禁止。** 用户已允许本机短暂前台交互；实际目录选择器、路径回填和关窗退出通过，用户设置已恢复。工具未暴露可控通知区入口，托盘未完成验收；多档系统DPI（显示缩放）未切换。Mac和ARM64不扩展。

2026-12-12 的上一轮实现见 [解压中断恢复与 RAR 弹窗修复](docs/20261212-2034-解压中断恢复与RAR弹窗修复-GPT-6.md)。

`0.8.41`（2026-12-12）修复并发解压误删输出、覆盖解压失败破坏原文件、压缩中断误删备份和并发报告来源串位。Windows 发布配置构建以及实际归档往返、文件占用和严格解压验证均通过。[归档事务修复及验证](docs/20261212-1926-归档事务修复及验证-GPT-6.md)

`0.8.40`（2026-12-07）：完成批次 50——① 在 `ArchiveProcessRunner` 中新增 `BoundedTextCapture` 头尾有界字符缓冲（默认单流上限 4 MiB），统一 `stdout` 与 `stderr` 分块流式采集并防止超大规模输出触发无界内存峰值，同时确保逐行子进度回调与坏块提前终止探测完全无损；② 扩展 `scripts/package-linux.sh` 支持 `--arch x64|arm64`（`arm64` 复用 `tools/7zip/linux-arm64/7zz` 且不纳入 x64 专用的 `tools/rarLinux`，修正 `tools/rarLinux` 11 文件注释笔误），并在 `scripts/package-all.sh --check` 中纳入 `--arch arm64 --check`；③ 将 `经验/README.md` 及相关专题文档基线刷新至 `0.8.40`；④ 新增第 `128` 项单元测试 `TestArchiveProcessRunnerBoundedOutputAndLinuxArm64Script`；Release 编译 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 128 项单元测试**，Linux ARM64 打包自检与 `.tar.gz` 产物结构核验通过，43 项经验实测、158 项端到端夹具、5 项冒烟检查及 4 项界面冒烟全过，macOS 应用 `0.8.40` 已安装并在后台运行。详见 [v0.8.40 完成报告](docs/20261207-0134-v0.8.40进程有界输出LinuxARM64打包与经验库刷新完成报告-Gemini-4-Neon.md)。

`0.8.39`（2026-12-05）：完成批次 49——① 新增 `RefreshDebounceCoordinator` 为 `MainWindowViewModel` 路径刷新提供可取消代次防抖并在 `Dispose` 释放，并将输出目录大小统计 `UpdateOutputSizeAsync` 移至后台线程（目录为空或不存在时重置为 `0.0GB`）；② 在 `App.axaml.cs` 的 `StopMacStatusBarHelper` 补齐 `Process.Dispose()` 句柄回收，并在 `StatusBarHelper.swift` 与主进程间建立无缓冲标准输出管道指令（`toggle` / `show` / `quit`），彻底消除隐身托盘显隐错位与退出绕过关窗确认保护；③ 新增第 `127` 项单元测试 `TestRefreshDebounceAndStatusBarWiring`；Release 编译 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 127 项单元测试**，43 项经验实测、158 项端到端夹具、5 项冒烟检查及 4 项界面冒烟全过，macOS 应用 `0.8.39` 已安装并在后台运行。详见 [v0.8.39 完成报告](docs/20261205-0051-v0.8.39GUI防抖异步统计与macOS状态栏联动修复完成报告-Gemini-4-Neon.md)。

`0.8.38`（2026-12-05）：完成批次 48——① 修复 `NdjsonOutputWriter` 在 `phase="start"` 分支未对消息脱敏的漏洞，实现全部 NDJSON 阶段事件统一凭据脱敏；② 将 `FileLoggerService`（9 处）、`EnclosureConfigService`（2 处）与 `BatchOperationService`（1 处）告警统一迁往 `Console.Error`，并通过 `HeadlessBatchRunner` 将 `HeadlessSystemIntegration.ShowNotification` 与 `--export-diagnostics` 路由至 `WriteLine`，保障 `--output-format json` 与 `--quiet` 下 `stdout` 零污染；③ 新增第 `126` 项单元测试 `TestStdoutZeroPollutionInJsonAndQuietModes` 与 `Core/` 禁止直写 `Console.Out` 架构守护；Release 编译 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 126 项单元测试**，43 项经验实测、158 项端到端夹具、5 项冒烟检查及 4 项界面冒烟全过，macOS 应用 `0.8.38` 已安装并在后台运行。详见 [v0.8.38 完成报告](docs/20261205-0039-v0.8.38NDJSON脱敏补漏与stdout零污染收口完成报告-Gemini-4-Neon.md)。

`0.8.37`（2026-11-27）：完成批次 47——① 新增 `BatchPreflightService.InspectDecompressionPath` 统一单条目解压预检并由 `GuiPreflightService`、`DecompressionItemAdapter` 与 `HeadlessBatchRunner.RunDryRun()` 共用，使 CLI `extract --dry-run` 准确拦截缺卷/缺首卷/重复编号/歧义（退出码 `2` 且零目录创建）；② 收口 `ArchiveVolumeResolver.ResolveOutputFiles`、`BatchOperationService` 密码本与清单去重、`CliCommandBuilder` `--temp-dir` 比对及 `RarArchiveEngine.IsUnderBaseDirectory` 的按卷大小写比较一致性；③ 补全主窗口「添加附件」复选框与「关于」弹窗「导出诊断」按钮的 `ToolTip.Tip`；Release 编译 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 125 项单元测试**，43 项经验实测、158 项端到端夹具、5 项冒烟检查及 4 项界面冒烟全过，macOS 应用 `0.8.37` 已安装并在后台运行。详见 [v0.8.37 完成报告](docs/20261127-1915-v0.8.37解压试运行预检对齐与按卷路径比较收口完成报告-Gemini-4-Hydrogen.md)。

`0.8.36`（2026-11-27）：完成批次 46——① 将 `BatchCompress.Avalonia.Tests.csproj` 演进为按目录通配引入全部 `Core/`、`Localization/`、`CommandLineHandler*.cs` 与 `Program*.cs`（仅显式排除 `SystemIntegrationService.cs`），并新增 `TestCoreIsolationAndProjectHygiene` 强制守护核心层零 Avalonia/UI 反向依赖与全仓 `.cs` 单文件 `< 1000` 行上限；② `DiagnosticsExportService.Create` 复用注入的 `_archiveEngine`（支持 `ArchiveEngineRouter` 解包），`Program.cs` 显式同步 `parseOutcome.LanguageExplicitlySet`；③ 拆出 `Views/MainWindow.WindowState.cs` 并将 `Program.PipelineTests.cs` 拆分为 3 份 `< 700` 行文件，清理陈旧本机未跟踪构建缓存；Release 编译 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 124 项单元测试**，43 项经验实测、158 项端到端夹具、5 项冒烟检查及 4 项界面冒烟全过，macOS 应用 `0.8.36` 已安装并在后台运行。详见 [v0.8.36 完成报告](docs/20261127-1822-v0.8.36工程通配治理架构隔离与余留大文件拆解完成报告-Gemini-4-Hydrogen.md)。

`0.8.35`（2026-11-27）：完成批次 45——拆分 `MainWindowViewModel.Preferences.cs`、`CommandLineHandler.Validation.cs` 并迁移帮助方法至 `CommandLineHandler.HelpTexts.cs`，显式暴露 `CommandLineParseOutcome.LanguageExplicitlySet` 并在 `App.axaml.cs` 注册 `desktop.Exit` 确定性清理（退订静态语言服务并释放状态栏辅助进程），Release 编译 0 警告 0 错误，真实 APFS 0-SKIP 123 项单元测试、43 项经验实测、158 项端到端夹具与 4 项界面冒烟全过。详见 [v0.8.35 完成报告](docs/20261127-1308-v0.8.35核心大文件拆解与退出生命周期完善完成报告-Gemini-4-Hydrogen.md)。

`0.8.34`（2026-11-27）：完成批次 44——① 新增 `GuiPreflightService` 与「开始」页独立「预检」按钮（`PreflightPreviewCommand`），执行前零磁盘写入/零引擎/零下载检查输出碰撞、选项冲突、缺失/缺卷及推荐并发度并弹窗与写日志展示；② 压缩与解压双页签 `CustomPassword` 输入框增加 `PasswordChar="●"` 掩码与「显示密码」勾选切换（状态不落盘）；五语言扩充至 **387 键**，Release 构建 0 警告 0 错误，真实 `Case-sensitive APFS` 卷 **0-SKIP 通过全部 123 项单元测试**，43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.34` 已安装并在后台运行。详见 [v0.8.34 完成报告](docs/20261127-1302-v0.8.34界面预检试运行与密码掩码保护完成报告-Gemini-4-Hydrogen.md)。

`0.8.33`（2026-11-27）：对 `0.8.29–0.8.32` 改动执行全面代码复核，定位并修复 2 项真实细节缺陷——① `CopyCliCommandAsync` 仅当 `EnableComment && File.Exists(CommentFilePath)` 时传入注释文件，防止默认不存在的 `"注释.txt"` 导致复制后的命令触发 CLI 退出码 `2`；② `HeadlessBatchRunner` 附件路径去重同步切至 `VolumeAwarePathComparer.Instance`。Release 构建 0 警告 0 错误，真实 `Case-sensitive APFS` 卷上 **0-SKIP 通过全部 122 项单元测试**，43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.33` 已安装并在后台运行。详见 [v0.8.33 复核完成报告](docs/20261127-1253-v0.8.33复核与细节缺陷修复完成报告-Gemini-4-Hydrogen.md)。

`0.8.32`（2026-11-27）：完成批次 43——将 `VolumeAwarePathComparer` 提升为共享内部比较器，全面替换 `CompressionItemAdapter`、`DecompressionItemAdapter`、`BatchOperationService`、`MainWindow.axaml.cs`、`FailedItemRetryList`、`HeadlessBatchRunner`、`DiagnosticsExportService`、`ApplicationInfoService` 中残留的静态大小写硬编码比较，同时兼容 Linux 挂载不区分大小写卷与 macOS 外接区分大小写 APFS 卷；新增 `TestCrossVolumePathIdentityConsistency` 并在真实 `Case-sensitive APFS` 磁盘映像上 **0-SKIP 通过全部 122 项单元测试**（镜像已安全卸载清理）；Release 构建 0 警告 0 错误，43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.32` 已安装并在后台运行。详见 [v0.8.32 完成报告](docs/20261127-1247-v0.8.32全仓路径比较按卷大小写敏感一致性收敛完成报告-Gemini-4-Hydrogen.md)。

`0.8.31`（2026-11-27）：完成批次 42——① 新增 `CliCommandBuilder` 与开始页「复制 CLI」按钮，将当前压缩/解压界面选项一键转换为等价 CLI 参数并写入剪贴板（明文自定义密码自动改用 `--password-stdin` 防泄露，生成结果通过 `CommandLineHandler` 往返解析闭环测试）；② 补齐双页签 8 处遗漏的 `ToolTip.Tip` 及 `TooltipExistingFiles`（五语言 376 键）；Release 构建 0 警告 0 错误，121 项单元测试、43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.31` 已安装并在后台运行。详见 [v0.8.31 完成报告](docs/20261127-1241-v0.8.31等价命令行生成与悬停提示补全完成报告-Gemini-4-Hydrogen.md)。

`0.8.30`（2026-11-27）：完成批次 41——① 在主窗口顶部新增「重置偏好」快捷按钮（带二次确认，不影响附件配置、窗口位置与 `--lang` 覆盖），联动 `UserPreferencesService.Reset()` 一键恢复默认并删除本地偏好文件；② 帮助弹窗升级为自适应高度的可滚动容器，避免多语言长文截断，五语言 `HelpBody`（共 372 键）同步纳入 `Ctrl+F` 搜索、警告分级、严格解压、失败项重试及安全偏好说明；Release 构建 0 警告 0 错误，120 项单元测试、43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.30` 已安装并在后台运行。详见 [v0.8.30 完成报告](docs/20261127-1115-v0.8.30重置偏好快捷操作与帮助窗口升级完成报告-Gemini-4-Hydrogen.md)。

`0.8.29`（2026-11-27）：完成批次 40——新增 `UserPreferencesService`，将图形界面的安全常用设置（语言、并发度、当前操作页签、压缩与解压双页签常规参数）原子持久化至 `<ApplicationData>/BatchCompress.Avalonia/user-preferences.json`；严格排除 `CustomPassword`、`DeleteSourceAfter`、`ShutdownAfterComplete` 与单次会话路径；CLI `--lang` 覆盖保持高优先级且不误覆写磁盘语言偏好；Release 构建 0 警告 0 错误，120 项单元测试、43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.29` 已安装并在后台运行。详见 [v0.8.29 完成报告](docs/20261127-1056-v0.8.29安全用户偏好持久化完成报告-Gemini-4-Neon.md)。

`0.8.28`（2026-11-27）：完成批次 39 收官——① `FileSystemPathIdentity` 新增按卷大小写敏感实时检测（macOS `pathconf(_PC_CASE_SENSITIVE)` + Linux 只读探测），并修复 `AddDuplicateOutputConflicts` 跨卷分组比较缺陷；② 在 macOS 挂载真实 `Case-sensitive APFS` 磁盘映像实测通过全部 **119 项单元测试（0 SKIP）** 后安全卸载清理；③ 新增 Windows 真机一键验证脚本 `scripts/verify-windows.ps1`，并完成 `win-x64`、`linux-x64`、`linux-arm64` 三平台发布构建检查与 `scripts/smoke-test.sh`。43 项经验实测、158 项端到端夹具、4 项界面冒烟全过，macOS 应用 `0.8.28` 已安装并在后台运行。详见 [v0.8.28 收官报告](docs/20261127-1046-v0.8.28按卷大小写检测与全平台验证收官报告-Gemini-4-Neon.md)。

`0.8.27`（2026-11-27）：完成批次 38——① 新增 `FailedItemRetryList`，在「开始」页和「失败记录」页提供“加载失败项”按钮，将上次批处理失败条目重新载入待处理列表（解压密码本模式保留配对密码行，五语言 367 键）；② 更新 `文档/COMMAND_LINE.md` 补齐 `--strict-extract` 与返回码 1 分级说明；③ 全功能端到端夹具纳入严格解压测试（155 → 158 项）。118 项单元测试、43 项实测、158 项夹具、4 项界面冒烟全过，macOS 应用 `0.8.27` 已安装并在后台运行。详见 [v0.8.27 完成报告](docs/20261127-1038-v0.8.27失败项一键重试与校验完善完成报告-Gemini-4-Neon.md)。

`0.8.26`（2026-11-27）：完成批次 37——新增 `ExtractionWarningClassifier` 对解压返回码 `1` 进行三层输出分级：① 文件写入/权限/被占用、路径/文件名受限或任意未知警告在**默认模式即判失败并回滚残留**；② 仅含符号链接/属性/时间戳/尾部字节等可忽略警告时，默认保留已解出文件并按**方案 A** 拦截删除/移动原压缩包；③ 开启 `--strict-extract`（或界面“严格解压”）时连同可忽略警告也判失败回滚。新增测试使单元测试增至 117 项，43 项实测、155 项夹具、4 项界面冒烟全过，macOS 应用 `0.8.26` 已安装并在后台运行。详见 [v0.8.26 完成报告](docs/20261127-1025-v0.8.26解压警告智能分级判定完成报告-Gemini-4-Neon.md)。

`0.8.25`（2026-11-26）：完成批次 36 收官——① 新增 `--strict-extract`（CLI 开关与解压页复选框），开启后解压返回警告码 1 同样判失败并回滚残留（默认关闭保持向后兼容）；② 成功/失败/命令日志页签新增实时搜索过滤框与 `Ctrl+F` 聚焦（五语言 363 键）；③ 创建并推送归档标签 `archive/legacy-winforms` 后移除主分支 `old/` 目录。新增 2 项回归测试，116 项测试、43 项实测、155 项夹具、4 项界面冒烟全过，macOS 应用 `0.8.25` 已安装并在后台运行。详见 [v0.8.25 完成报告](docs/20261126-1456-v0.8.25严格解压与日志搜索及旧源码归档完成报告-Gemini-4-Neon.md)。

`0.8.24`（2026-11-26）：完成批次 35 工程化改造——① `ArchiveResult` 改为不可变 `sealed record`（`init` 属性），`CompressionWarningPolicy.Apply` 与 `SevenZipArchiveEngine` 合并逻辑改用 `with` 返回新实例；② `IArchiveEngine` 新增 `IsAvailableAsync`，并将 7zz/RAR 校验、`ArchiveEngineRouter`、`HeadlessBatchRunner`、`DiagnosticsExportService` 改为全异步校验。新增 2 项回归测试，114 项测试、43 项实测、155 项夹具、4 项界面冒烟全过，macOS 应用 `0.8.24` 已安装并在后台运行。详见 [v0.8.24 完成报告](docs/20261126-1410-v0.8.24异步引擎校验与结果不可变化完成报告-Gemini-4-Neon.md)。

`0.8.23`（2026-11-26）：完成批次 34 数据安全加固——① 解压失败回滚输出目录快照改用 `FileSystemPathIdentity.GetComparer`，消除 macOS/Windows 大小写不敏感文件系统下误删已有文件的风险；② 界面勾选“删除源”新增五语言二次确认弹窗（取消自动回退，命令行 `--delete-source` 不受影响）。新增 2 项回归测试，112 项测试、43 项实测、155 项夹具、4 项界面冒烟全过，macOS 应用 `0.8.23` 已安装并在后台运行。详见 [v0.8.23 完成报告](docs/20261126-1404-v0.8.23数据安全加固完成报告-Gemini-4-Neon.md)。

`0.8.22`（2026-11-21）：按用户决定，**压缩时 7-Zip/RAR 返回码 1（有文件因无权限或被占用没写入归档）直接算失败**。删除本次不完整归档，覆盖模式恢复旧归档，不删除/移动来源；终端和日志给出“压缩不完整”及漏掉的文件路径，退出码 1。解压不变。110 项测试、43 项实测、155 项夹具、冒烟全过，macOS 应用 0.8.22 已安装运行。详见 [完成报告](docs/20261121-0029-v0.8.22压缩不完整直接判失败-Claude-Opus-5.5.md)。

`0.8.21`（2026-11-21）：**用户确认运行日志保留明文密码**（`-p<密码>` 原样写入，便于本机诊断；诊断包、报告、NDJSON 仍脱敏，对外分享请用“导出诊断”）。未开启删除/移动时，返回码 1 的条目仍计成功、退出码 0，警告只出现在运行日志和界面命令输出；该日志说法已改为“归档可能缺文件，未配置后处理，计为成功”。详见 [说明文档](docs/20261121-0012-运行日志保留明文密码决定与警告行为说明-Claude-Opus-5.5.md)。

`0.8.20` 修复数据丢失缺陷（2026-11-20）：7-Zip/RAR 返回码 1（有文件因无权限没压进去）以前被当成完全成功，开启“删除源”会删掉未进入归档的文件。现在返回码 1 时保留来源、计一条后处理失败，命令行退出码 1。新增 6 场景回归测试；110 项测试、43 项实测、155 项夹具、冒烟全过，macOS 应用 0.8.20 已安装运行。运行日志明文密码属既定策略，待用户决定。详见 [完成报告](docs/20261120-2335-v0.8.20归档警告保留来源修复-Claude-Opus-5.5.md)。

2026-11-20 23:27 做了一轮**只读分析**（不改源码、不加版本）：实测确认 7zz 返回码 1（有文件因无权限没压进去）被当成成功，开启“压缩后删除源”会删掉未进入归档的文件，`--test` 也拦不住；另确认运行日志写入明文 `-p<密码>`。修复建议见 [分析报告](docs/20261120-2327-整体分析与数据丢失缺陷-Claude-Opus-5.5.md)。

`0.8.19` 完成并发输入框宽度修复及版本脚本纠正（2026-11-20）：压缩与解压页的并发度输入宽度从 80 调整为 120，为数值和步进按钮留出空间；用户级 `bump_version.py` 改为直接递增补丁号，支持 `0.8.9 → 0.8.10`。Release 构建 0 警告 0 错误、109 项测试全部通过；macOS `.app` 已安装至 `/Applications`，应用版本与 Info.plist 均为 `0.8.19`，签名校验通过。图形界面截图验收因 Computer Use 窗口枚举无响应未完成。详见 [完成报告](docs/20261120-1648-v0.8.19并发输入框修复与版本递增修正-GPT-6.md)。

`0.8.18` 完成批次输出安全收尾（2026-11-20）：图形界面、命令行界面与试运行共用无副作用预检，阻止同名目标、覆盖本批来源、输出目录嵌套来源目录和分卷逻辑名冲突；集合目录排除输出子项并处理符号链接；来源去重保留大小写不同的路径；并发进度回调使用独立快照；Windows 命令行接入父控制台。109 项回归全过、Release 构建 0 警告 0 错误；macOS CLI 试运行冒烟确认冲突退出码为 `2` 且不创建输出目录；应用包已安装至 `/Applications` 并后台启动。Windows/Linux 真机验证仍按项目决定暂缓。详见 [完成报告](docs/20261120-1553-v0.8.18批次安全与命令行收尾-GPT-6.md)。

`0.8.17` 完成本机可靠性收尾（2026-11-17）：诊断包版本改用程序集版本，打包应用实测 `AppVersion=0.8.17`，不再是 `unknown`；命令行 TXT 清单的缺失/缺卷/歧义条目进入任务计数，完全不存在按 `NotFound` 计；新增覆盖备份的启动恢复，进程强杀后下一次进入输出目录会恢复或清理 `.batchcompress-backup`；报告改为临时文件+原子替换。106 项测试、43 项经验实测、155 项夹具、4 条界面冒烟、交付冒烟全过，macOS 打包 v0.8.17 后台隐藏运行。Windows/Linux 真机项按要求暂停。详见 [本机可靠性收尾完成报告](docs/20261117-0920-本机可靠性收尾完成报告-Claude-Opus.md)。

`0.8.16` 完成安全边界（2026-11-17）：移除 7-Zip 查找里的当前工作目录候选，避免在不受信任目录执行伪造 `7zz`；需要自定义时用显式 `BATCHCOMPRESS_7ZZ_PATH`。新增 `CredentialRedactor`，诊断包、结果报告、NDJSON 共用同一套 `-p`/`-hp`/`--password` 脱敏规则，覆盖引号整体与等号/冒号形态。五语言把“随机密码”改为“文件名密码”，说明兼容旧版、不是随机密码；派生算法不变。104 项测试、42 项实测、155 项夹具、4 条界面冒烟、交付冒烟全过，macOS 打包 v0.8.16 后台隐藏运行。详见 [安全边界完成报告](docs/20261117-0100-安全边界完成报告-Claude-Opus.md)。

`0.8.15` 完成安全退出（2026-11-17）：执行中关闭窗口先弹程序内确认框，确认后取消任务并等待清理，最多 10 秒，超时再询问是否强制退出；托盘退出走同一路径。覆盖模式不再预删旧归档，先把旧卷改名为备份，成功删除、失败恢复。目录大小计算抽成 `DirectorySizeCalculator`，跳过符号链接、忽略无权限目录。新增 7 个五语言词条（357 键）；101 项测试、42 项实测、155 项夹具、4 条界面冒烟、交付冒烟全过，macOS 打包 v0.8.15 后台隐藏运行。长任务关窗的鼠标级人工验收仍待补。详见 [安全退出完成报告](docs/20261117-0030-安全退出完成报告-Claude-Opus.md)。

`0.8.14` 完成 .NET 11 升级（2026-11-16）：SDK 从 `10.0.403` 并排安装 `11.0.100`，主工程与测试工程目标框架从 `net10.0` 改为 `net11.0`；.NET 11 共享框架自带 `Microsoft.Extensions.Logging.Abstractions`，测试工程移除显式引用以消除 NU1510；`verify.sh` 三处 `net10.0` 路径与工作流步骤名同步。Debug/Release 均 0 警告 0 错误，98 项测试、42 项实测、155 项夹具、4 条界面冒烟、交付冒烟全过，macOS 打包 v0.8.14 后台隐藏启动正常。详见 [.NET 11 升级完成报告](docs/20261116-2245-.NET11升级完成报告-Claude-Opus.md)。

2026-11-16 21:50 另做了一轮**只读整体分析**（不改产品源码、不加版本）：确认三个 P0 边界问题——运行中关窗会直接杀进程、Windows 产物是图形子系统导致命令行输出不可见、7-Zip 查找会执行当前目录里的程序；另发现“随机密码”实际是按文件名算出的固定密码、打包诊断包版本为 `unknown`、Linux 关机对普通用户大概率失败、命令行 TXT 清单缺失项被静默跳过、README 对 Linux RAR 的描述与构建事实不符等。按风险给出批次 30–35 的实施顺序、验收标准与三件需要拍板的事项，详见 [整体分析与下一步开发建议](docs/20261116-2150-整体分析与下一步开发建议-Claude-Opus.md) 与 [1116-2150 总结](文档/1116-2150-总结.md)。

`0.8.13` 按用户指定完成四批缺陷修复（2026-11-16）：① **诊断包脱敏补上“引号包住整个参数”的形态**——密码含空格时归档命令会写成 `"-pSuper Secret 123"`，旧规则全部落空，现在 `-p`/`-hp`/`--password` 的带引号整体形态都能替换，并修掉旧规则吞掉结尾引号的问题；② **清理 149 项夹具的假绿灯**——`check_not_contains`/`check_sha` 文件缺失改为判失败，`Skipped` 改精确值，补 zip/rar 产物与 SHA-256 内容校验，夹具增至 **155 项**，并抓出一条引用错文件名的真实空断言；③ **命令行与界面口径一致**——缺失来源逐项计数、尾部斜杠文件不再误判、运行器文案五语言（350 键）、显式 `--lang` 启动界面不再被系统语言覆盖；④ **界面层可测试性与生命周期**——串行进度快照克隆、页签显隐补通知并抽成纯逻辑、事件退订与文件日志器释放、日志追加一次性尾刷。98 项测试、42 项实测、155 项夹具、4 条界面冒烟、交付冒烟全过，本机后台隐藏运行 v0.8.13。

`0.8.12` 落地三项用户决定（2026-11-16）：① **Windows 不再随包带 7-Zip**，缺少时从官方渠道自动下载安装到 `%LOCALAPPDATA%\BatchCompress\7zip`，优先使用官方发布接口给出的 SHA-256 校验值，MSI 解包失败再退回 EXE 静默安装，全程不请求管理员权限；② **命令行 `--shutdown` 真正关机**，与界面共用新的 `SystemPowerService`，Windows/Linux 保留一分钟延迟，macOS 改走 AppleScript（`/sbin/shutdown` 需要 root）并在应用包里补充自动化授权说明；③ **两个入口默认参数统一**到 `ArchiveDefaults`（标准压缩、3% 恢复记录、默认不分卷），界面页签状态里的旧默认值一并改掉。92 项测试、37 项实测、149 项夹具、4 条界面冒烟、交付冒烟全过，本机打包启动 v0.8.12；运行日志核对界面默认值为 `level=3, recovery=3%, volume=none`。

`0.8.11` 上另做了一轮**只读整体分析**（2026-11-16 13:30）：不改动任何产品源码、不加版本。逐层核对当前代码、测试夹具、打包配置与两个入口后，确认 2 个高优先级、7 个中优先级缺陷及一批验证链盲区——最要紧的是「含空格密码仍以明文进入可对外分享的诊断包」与「149 项端到端夹具里有一条恒真断言、两处文件缺失反而判通过」。报告另排除了六条已被推翻的历史结论（含一条 macOS 用户数据目录落点的误报），列出五批可直接照着实施的开发建议和三件需要用户拍板的事。详见 [整体分析与下一步开发建议](docs/20261116-1330-整体分析与下一步开发建议-Claude-Opus.md) 与 [1116-1330 总结](文档/1116-1330-总结.md)。

`0.8.11` 完成一轮**复查修复**（2026-11-16）：针对刚交付的多目录诊断导出与「关于」弹窗主动复查，用两条新回归测试先复现 FAIL 再修，确认并修掉三个真实缺陷——① 诊断包原本统一按时间取 10 份日志，常规日志较多时会把最关键的崩溃日志完全挤出包外，现在先给崩溃日志留 3 个固定名额；② 脱敏规则只认「空格 + 密码」，`--password=xxx` / `--password:xxx` 会把明文口令带进可对外分享的诊断包，现在统一替换为 `***`；③ 「关于」弹窗字段名列固定宽度且未换行，德语、日语、英语长标签会溢出到数值列，现在自动折行并用德语实机截图核对。核查后排除了「界面密码查询结果外泄」的疑点（界面命令日志只存内存、不写磁盘）。87 项测试、33 项实测、149 项夹具、4 条界面冒烟、交付冒烟全过，本机打包启动 v0.8.11。详见 [复查修复完成报告](docs/20261116-0245-复查修复完成报告-Claude-Opus.md)。

`0.8.10` 完成批次 27（2026-11-16）：**「关于」弹窗 + 产物路径口径统一**——新增 `Views/AboutWindow.axaml` 显示版本、.NET 运行时、操作系统、运行日志目录、崩溃日志目录、结果报告默认目录，带「打开日志目录」「导出诊断」「关闭」三个按钮；五种语言各新增 12 个词条（312 → 324 键）。新增 `ApplicationInfoService` 集中计算版本与四类路径，界面日志写入、结果报告导出、诊断包导出、弹窗展示全部复用同一口径。实施中发现并修掉真实缺陷：此前「导出诊断」只扫应用目录内一个 `logs` 且只认 `batchcompress_*.log*`，界面运行日志（用户数据目录）和崩溃日志（`batchcompress-crash_*.log`）都收不进包；现在 `DiagnosticsExportService` 支持多目录、覆盖崩溃日志命名、跨目录同名文件自动改名、摘要记录扫描范围，明文密码仍脱敏。85 项测试、29 项实测、149 项夹具、4 条界面冒烟、交付冒烟全过，弹窗用一次性验收钩子实机截图核对后钩子已删除，本机打包启动 v0.8.10。详见 [批次 27 完成报告](docs/20261116-0230-批次27完成报告-Claude-Opus.md)。

`0.8.9` 内**同版本完成批次 26**（2026-11-16）：**日志库 11.0 主版本评估与升级**——`Microsoft.Extensions.Logging`、`Logging.Console`、`System.Resources.Extensions` 与测试工程的 `Logging.Abstractions` 从 `10.0.14` 升到 `11.0.0`；11.0 提供 net10.0 资产，官方记录的破坏性变更针对 net11.0+ 目标框架与日志库作者，本项目都不适用，Avalonia 12.1.6 依赖树无冲突，实际部署程序集版本实测 `11.0.0.0`。四项重点验证全过：日志格式与 0600 权限不变、多代轮转与 Gzip 及保留期清理正常、诊断导出能解包 `.gz` 并脱敏、`ILogger` 注入链无变化；专项验证 10 项全过。81 项测试、25 项实测、149 项夹具、4 条界面冒烟与交付冒烟全过，本机打包启动 v0.8.9。**只改依赖、未改源码，按口径不加版本**。至此批次 21–26 六批全部完成。详见 [批次 26 完成报告](docs/20261116-0200-批次26完成报告-Claude-Opus.md)。

`0.8.9` 完成**代码审查后的修复批次**（2026-11-16）：按「代码审查最近」报告的推荐范围修掉 8 项问题，并一并修掉 2 项新发现缺陷。崩溃日志对进程级致命异常强制落盘、被抑制的重复次数在进程退出时补写、临时文件从创建起就是 0600；命令行 `--report` 在取消、异常、试运行、诊断导出等所有返回路径都产出文件；结果报告新增 18 个词条 × 5 语言，收集器改存语言无关标记、写出时翻译，英文模式不再中英混排，CSV 对公式注入做防护；界面日志尾部加兜底刷新，空行判断改用索引，导出文件名加毫秒；界面解压批次不再误标成压缩。界面冒烟新增「运行中窗口版本」核对，防止旧实例被当成新载荷验收。测试 78 → **81 项**、经验实测 21 → **25 项**、界面冒烟 3 → **4 条**，149 项夹具全过，本机应用打包启动 v0.8.9。详见 [审查修复完成报告](docs/20261116-0123-审查修复完成报告-Claude-Opus.md)。

`0.8.8` 完成批次 25（2026-11-16）：**界面代码隐藏下沉 + 3 条界面冒烟**——新增 `Core/Services/WindowStateService.cs` 接管窗口尺寸/位置/最大化状态（不引用 Avalonia、可单测，**设置文件路径与 JSON 字段保持不变**），`MainWindow.axaml.cs` 789 → **732 行**，缩放按钮文案移到 ViewModel 并随语言切换刷新；顺带修掉批次 22 遗漏的 6 处 `viewModel.CommandLog +=`，全仓库日志追加残留真正为 0。新增 `测试夹具/界面冒烟/run.sh` 三条用例（进程存在、版本一致、真实最小压缩），实测 3 项全过；升级后窗口设置文件仍是旧格式并被正确读取。测试 77 → **78 项**全过。详见 [批次 25 完成报告](docs/20261116-0100-批次25完成报告-Claude-Opus.md)。

`0.8.7` 完成批次 24（2026-11-16）：**本地化资源外置**——五种语言各一份 JSON（294 键），新增 `LocalizationLoader` 从嵌入资源加载并反射赋值，`LocalizationService` 从 1,757 行降到 **107 行**，五个 `Create*()` 内置字典全部删除；加一种语言只需一份 JSON 加一行语言列表。顺带修掉导出时把测试程序集版本 `v1.0.0` 写进标题的问题，资源只存基础标题、版本在加载后统一拼接。新增「本地化资源一致性」测试（键集合、属性集合、非空值、版本不污染）。测试 76 → **77 项**全过，21 项实测与 149 项夹具不回归，窗口标题实测「批量压缩解压工具 v0.8.7」。详细内容见 [docs/20261116-0055-批次24完成报告-Claude-Opus.md](docs/20261116-0055-批次24完成报告-Claude-Opus.md)。

`0.8.6` 内同版本完成批次 23（2026-11-16）：**Avalonia 12.1.6 补丁升级**——四个 Avalonia 包从 12.1.5 升到 12.1.6，实际解析确认全部生效；日志库与 DBus 未被连带升级。只改依赖、未改源码，按口径不加版本。76 项测试、21 项实测、149 项夹具与冒烟全过，应用窗口标题可正常读取「批量压缩解压工具 v0.8.6」，托盘菜单完整。详见 [批次 23 完成报告](docs/20261116-0050-批次23完成报告-Claude-Opus.md)。

`0.8.6` 完成批次 22（2026-11-16）：**日志与报告容量上限、节流刷新**——新增 `ViewModels/LogBuffer.cs`（按行入队、5,000 行上限、200 毫秒节流、省略计数、强制刷新与清空），新增 `MainWindowViewModel.Logging.cs` 统一追加入口，替换全部 33 处直接的字符串追加；清空命令改为「清缓冲 + 置空属性」，批次结束在 `finally` 强制刷新，避免最后几行因节流丢失；报告收集器加 20,000 条上限并在 CSV / Markdown 注明省略数量。量级验证：连续追加 10 万行后文本仍为 5,000 行 + 提示行，本机毫秒级完成。测试 75 → **76 项**全过，21 项实测与 149 项夹具不回归。详细内容见 [docs/20261116-0045-批次22完成报告-Claude-Opus.md](docs/20261116-0045-批次22完成报告-Claude-Opus.md)。

`0.8.5` 完成批次 21（2026-11-16）：**全局异常兜底与崩溃日志**——新增 `Core/Services/CrashLogService.cs`，把进程级、后台任务、界面线程三类未处理异常统一写入 `logs/batchcompress-crash_*.log`，包含版本、运行时、线程与完整堆栈；带 2 秒同签名去重、0600 权限、原子写、最多保留 20 个，且自身异常绝不外抛。`Program.Main` 拆为「注册 + 兜底外壳」与 `RunCore`；界面线程异常记录后标记已处理。实测界面线程抛异常时应用不消失、日志有源码行号；测试 74 → **75 项**全过，21 项实测与 149 项夹具不回归。详细内容见 [docs/20261116-0022-批次21完成报告-Claude-Opus.md](docs/20261116-0022-批次21完成报告-Claude-Opus.md)。

`0.8.4` 完成批次 20（2026-11-15）：**批处理结果报告导出（P4-3）与项目定位收口**——新增 `Core/Services/BatchReportService.cs`，从进度快照的计数增量收集逐项结果，导出 CSV（逗号分隔值）或 Markdown 汇总表，不改动执行管线；报告默认不含明文密码（命令输出整条排除，另有三类密码开关的二次省略，从不读取日志文本）。命令行 `--report <csv或md路径>`，界面新增「导出本次结果」按钮导出到桌面，五语言帮助与 5 个界面词条齐备。按用户决定撤回云端持续集成夹具步骤，并把签名公证、RAR 许可、云端 Actions 三类事项从待办中移除。测试 73 → **74 项**，`verify.sh` 19 → **21 项**，夹具 149 项全过。详细内容见 [docs/20261115-2355-批次20完成报告-Claude-Opus.md](docs/20261115-2355-批次20完成报告-Claude-Opus.md)。

`0.8.3` 完成批次 19（2026-11-15）：**多卷解压坏块提前终止（P4-1）与 149 项端到端夹具接入持续集成**——实测确认 7-Zip 的 CRC（循环冗余校验）失败写在标准错误，因此把进程边界的标准错误也改成逐行流式读取；新增只认 5 类明确数据损坏的致命输出解析（不认密码错误与普通警告），命中后用独立联动令牌终止当前归档并转成失败结果，走既有失败回滚，压缩路径零漂移；默认模式终端现在能看到失败原因。`ci.yml` 与 `release.yml` 补上 149 项夹具门禁（显式 zsh）。测试 72 → **73 项**，`verify.sh` 18 → **19 项**，夹具 149 项全过。详细内容见 [docs/20261115-2320-批次19完成报告-Claude-Opus.md](docs/20261115-2320-批次19完成报告-Claude-Opus.md)。

`0.8.2` 完成批次 18（2026-11-15）：**硬件感知自适应并发推荐（P4-2）**——新增 `Core/Services/ConcurrencyAdvisor.cs`，按处理器核数与可用内存推荐 1–16 的安全并发度（内存读取用跨平台的 `GC.GetGCMemoryInfo()`）；命令行支持 `--concurrency auto` / `-j auto`，判断依据写日志、提示走标准错误而不污染结构化输出（NDJSON，逐行 JSON）；界面压缩页与解压页显示「推荐 N」并支持一键应用，默认仍是 1 串行；五语言帮助与 4 个新词条齐备。顺带修复 `--concurrency auto --dry-run` 预检看不到推荐值的问题。测试套件 70 → **72 项**全过，`verify.sh` 16 → **18 项**全过，端到端夹具 149 项全过。详细内容见 [docs/20261115-2304-批次18完成报告-Claude-Opus.md](docs/20261115-2304-批次18完成报告-Claude-Opus.md)。

`0.8.1` 完成批次 17（2026-11-08）：**归档实时子进度管线流式贯通、NDJSON 契约版本化与 GUI 诊断导出体验演进**
- **P3-11 归档实时子进度管线端到端流式贯通**：`ArchiveProcessRunner.RunAsync` 支持逐行流式监听与字符级无损保留（支持 `\r` 刷新行）；7zz 全面注入 `-bsp1` 进度流输出开关；`BatchExecutionPipeline` 在串行与受控并发模式下均无缝注入 `OutputLineHandler`，由 `ArchiveSubProgressParser` 实时提取百分比并通过 `OperationProgressInfo.SubProgressPercent` 上报，任务完成确定性重置为 `null`；
- **P3-12 NDJSON 事件契约演进与版本锁定**：`schemas/ndjson-schema-v1.json` 与 `NdjsonOutputWriter.cs` 对齐升级：summary 明确增加必填 `schemaVersion: 1` 标头；progress 增加可选 `subProgressPercent`（0-100 整数），保证机器可读与下游解析版本兼容；
- **P3-14 GUI 诊断一键导出与双进度条沉浸式呈现**：主界面操作区新增“导出诊断”按钮（多语言 Tooltip 齐备），点击一键脱敏打包至桌面并弹窗通知；运行状态区新增子项实时进度条（`SubProgressPercent`），实现“条目子进度 + 批次总体积”双层进度沉浸式反馈；
- **本地化与测试套件扩充**：5 语言字典（zh-CN、zh-TW、en、ja、de）无死角对齐；测试套件扩充 68 → **70 项**全过；`smoke-test.sh`、`verify.sh`（16 项）及 `run-all-tests.sh`（149 项）全量通过。详细内容见 [docs/20261108-0950-批次17完成报告-Antigravity.md](docs/20261108-0950-批次17完成报告-Antigravity.md)。

`0.8.0` 完成批次 16（2026-11-08）：**安全诊断脱敏导出服务、分卷子进度解析器与并发测试线程安全加固**
- **P3-13 安全诊断日志脱敏导出服务**：新建 `DiagnosticsExportService.cs`，实现精准正则脱敏（严防 `-p`、`-hp`、`--password` 明文泄露且无误伤普通参数），支持多代纯文本与 `.gz` 日志解包脱敏，打包生成包含系统与引擎摘要清单的 `diagnostics_summary.zip`；CLI 新增 `--export-diagnostics`（5 语言帮助与参数校验齐备）；
- **P3-11 分卷与归档实时子进度解析器**：新建 `ArchiveSubProgressParser.cs`，支持从 7zz 与 WinRAR 控制台输出流解析实时进度百分比（0-100）及 7z/RAR 分卷序号；`OperationProgressInfo` 扩充 `SubProgressPercent` 属性；
- **并发测试桩线程安全加固**：排查并彻底修复 `ConcurrentTrackingEngine` 与 `SnapshotProgress` 测试桩内非线程安全 `List<T>` 并发读写冲突，多线程并发回归测试 100% 稳定可靠；
- 测试套件扩充 65 → **68 项**全过；`verify.sh` 16 项全过；端到端夹具 149 项全过。详细内容见 [docs/20261108-0430-批次16完成报告-Antigravity.md](docs/20261108-0430-批次16完成报告-Antigravity.md)。

`0.7.9` 完成批次 15（2026-11-08）：**超千行文件全面解耦拆分、RAR 7zz 解压回退、NDJSON 契约 Schema 与发布产物实机验证**
- **P2-9 拆分超千行大文件**：`MainWindowViewModel.cs` 从 1,491 行精简至 841 行，按领域拆分出 BrowsingAndFiles、Execution、Enclosures 三个分部类；`BatchCompress.Avalonia.Tests/Program.cs` 从 3,914 行精简至 558 行，按测试领域拆分成 CliTests、EngineTests、PipelineTests、LoggingAndConfigTests、LocalizationTests 五个分部类；
- **P2-10 RAR 7zz 解压回退与 Linux ARM64 专属诊断**：`ArchiveEngineRouter.cs` 在解压 RAR 时遇到未安装 RAR/WinRAR 环境（如 macOS 或 Linux ARM64），自动路由至 7zz 引擎解压；`RarArchiveEngine.cs` 针对 Linux ARM64 输出明确的架构差异与格式建议诊断文案；
- **P3-12 NDJSON 机器可读契约 Schema**：新增 `schemas/ndjson-schema-v1.json`（基于 JSON Schema Draft-07），严格规范 progress、item 与 summary 三类事件模型，并在单元测试中执行全字段契约校验；
- **P1-7 目标平台产物实机验证**：`.github/workflows/release.yml` 新增 `verify-artifacts` 作业，对 Linux x64、Windows x64、macOS arm64 分发包在各自真实 runner 上解包运行 `--version` 与执行单文件压缩解压往返闭环验证；
- 测试套件扩充 63 → **65 项**全过；`verify.sh` 16 项全过；端到端夹具 149 项全过。详细内容见 [docs/20261108-0410-批次15完成报告-Antigravity.md](docs/20261108-0410-批次15完成报告-Antigravity.md)。

`0.7.8` 完成批次 14（2026-11-07）：**持续集成深度强化、发布安全扫描与 CLI 五语言帮助完整化**
- **P1-5 锁定 .NET SDK**：根目录新增 `global.json`（锁定 SDK `10.0.403`，rollForward 为 `latestFeature`），CI 与 Release 工作流统一使用 `global-json-file: global.json`，根治云端与本地环境差异；
- **P0-2 Release 校验和清单与安全扫描**：`release.yml` 自动生成并上传 `SHA256SUMS.txt` 校验和文件，发布前对全部平台归档执行解包安全扫描，严禁 `.log`、`.tmp`、`enclosures.txt` 等敏感文件混入发布产物；
- **P1-6 本地测试资产深度接入持续集成**：`ci.yml` 与 `release.yml` 全面接入 `scripts/smoke-test.sh`（三平台）与 `测试夹具/经验验证/verify.sh`（macOS 门禁）；
- **P0-1 macOS 签名强化与硬化运行时支持**：新增 `macos/entitlements.plist`，`package-macos.sh` 支持证书注入 Hardened Runtime 签名；无证书时清晰提示 Gatekeeper 隔离绕过指引；
- **P0-3 Linux `--no-rar` 纯净版打包选项**：`package-linux.sh` 增加 `--no-rar` 开关，提供完全规避第三方二进制许可争议的开源发行版；
- **P2-8 & P2-9 日德帮助补全与超千行文件拆分**：多语言帮助文本独立拆分至 `CommandLineHandler.HelpTexts.cs`，实现完整的日文（`ja`）与德文（`de`，严格 0 中文字符）CLI 帮助与假名终端显示宽度计算；
- 测试套件扩充 62 → **63 项**全过；`verify.sh` 16 项全过；端到端夹具 149 项全过。详细内容见 [docs/20261107-1715-批次14完成报告-Antigravity.md](docs/20261107-1715-批次14完成报告-Antigravity.md)。

`0.7.7` 完成批次 13（2026-11-07）：**压缩与解压取消/异常在途残片回滚清理**——`CompressionItemAdapter` 引入执行前输出快照（覆盖主归档、所有分卷与 7zz 的 `.tmp` 临时文件），在任务失败或取消时精准回滚新增残片，保留无关既有文件，彻底解决残留破损归档引发 `--skip-processed` 静默跳过并损坏数据的严重隐患；`BatchExecutionPipeline` 对 `ExecuteAsync` 增加通用异常捕获并触发 `OnExecutionFailed`；测试套件扩充 59 → **62 项**全过；`verify.sh` 实测 Ctrl+C 取消零残片通过。详细内容见 [docs/20261107-0120-批次13完成报告-Antigravity.md](docs/20261107-0120-批次13完成报告-Antigravity.md)。

`0.7.6` 完成批次 12（2026-11-04）：**CLI 帮助文本终端宽度自适应折行**——`CommandLineHandler` 实现东亚宽字符（CJK 2 列）计算与基于控制台真实宽度的智能断行算法（ASCII 单词边界切分、东亚单字切分、缩进保持与长缩进动态收缩，重定向时保留原样）；**帮助排版缺陷修正**——纠正简体中文 `--existing` 与 `--lock` 说明错位；**无界面进度展示增强**——`HeadlessBatchRunner` 进度行附加当前条目文件名（` | {FileName}`）并提取为纯函数纳管至测试工程；测试套件 57 → **59 项**全过。详细内容见 [docs/20261104-1155-批次12完成报告-Antigravity.md](docs/20261104-1155-批次12完成报告-Antigravity.md)。

`0.7.5` 完成批次 11（2026-11-04）：**解压/无大小预估场景 ETA 算法补全**——`OperationSession` 引入基于会话总项数与实时单项均速的智能 ETA 兜底算法，彻底解决历史版本在解压、密码本及文本列表模式下剩余时间与完成时刻始终显示为 0 的盲区；**CLI 密码读取错误 5 语言本地化**——`HeadlessBatchRunner` 消除硬编码中文错误，标准输入与外部密码源读取失败文案全面支持 `zh-CN`、`zh-TW`、`en`、`ja`、`de`；测试套件 56 → **57 项**全过。详细内容见 [docs/20261104-1120-批次11完成报告-Antigravity.md](docs/20261104-1120-批次11完成报告-Antigravity.md)。

`0.7.4` 完成批次 10（2026-11-04）：**日志保留天数可配置化**——`FileLoggerService` 与 CLI 增加 `--log-retention-days / --log-retention` 参数（支持 5 语言帮助与错误校验，默认 7 天），按需自定义清理策略；**极速全功能冒烟脚本**——新增 `scripts/smoke-test.sh`（Release 构建、全量 56 项测试、多语言帮助、参数异常阻断、三平台打包自检一键秒级通过）；**端到端夹具测试扩充**——`测试夹具/全功能测试/run-all-tests.sh` 扩充并发、日志保留、语言与 NDJSON 场景（140 → **149 项**端到端测试全绿）；测试套件 54 → 56 项全过。详细内容见 [docs/20261104-1100-批次10完成报告-Antigravity.md](docs/20261104-1100-批次10完成报告-Antigravity.md)。

`0.7.3` 完成批次 9（2026-11-04）：**GUI 附件配置一键保存与重置**——在主窗口附件列表栏提供“保存为默认配置”与“恢复默认模版”操作按钮，支持全 5 语言本地化（简体中文、繁體中文、English、日本語、Deutsch），一键持久化至跨平台配置文件并实时提示；**日志 Gzip 轮转容灾降级（防丢日志）**——`FileLoggerService` 采用临时文件写入加原子替换机制，在极端磁盘满或 IO 异常时自动降级保留纯文本代次，绝不丢失任何日志；**补全 `文档/COMMAND_LINE.md` 完整参考**——补充 `--language / --lang` 5 语言与默认 GUI 启动语义，以及 `--output-format json`（NDJSON 事件流 Schema、事件类型与敏感信息保护规范）；测试 52 → 54 项全过、Release 构建 0 警告 0 错误。详细内容见 [docs/20261104-1030-批次9完成报告-Antigravity.md](docs/20261104-1030-批次9完成报告-Antigravity.md)。

`0.7.2` 完成批次 8（2026-11-04）：**附件联系方式外置**——新建 `Core/Services/EnclosureConfigService.cs`，GUI 启动时按“自定义路径 > 应用目录相邻 `enclosures.txt`（便携模式）> 用户应用数据目录（Unix `~/.config/batchcompress/enclosures.txt`）”查找配置，无配置回退默认联系文案（原硬编码逐字保留），IO 失败安全回退不阻断启动，`MainWindowViewModel` 两处硬编码全部移除；**旧代日志 Gzip 压缩归档**——轮转第 1 代 `.1` 保持纯文本（cat/tail 直接查看），第 2 代起为 `.log.<代次>.gz`（BCL `GZipStream` 零外部依赖，实测文本压缩约 96% 节省、系统 gunzip 互操作校验通过），0.7.1 遗留纯文本代下一轮转自动收敛，`.gz` 同样 0600 并纳入 7 天过期清理；**并发无序性文档化**——`文档/COMMAND_LINE.md` 新增“并发执行”章节（完成顺序非输入顺序、NDJSON 消费方须按 `source` 字段关联、达限/取消/关机语义）；测试 50 → **52 项**全过、Release 构建 0 警告 0 错误。详细内容见 [docs/20261104-0917-批次8完成报告-GLM-5.3.md](docs/20261104-0917-批次8完成报告-GLM-5.3.md)。

`0.7.1` 完成批次 7（2026-11-04）：**CLI 纯 GUI 语言平滑启动**——`--lang en` / `--lang ja` 等不带模式动词、不带批处理来源的命令行现在直接以指定语言启动桌面程序（携带 `--input/--source/--output/--text-file` 等批处理意图时仍要求显式模式，防止误启动 GUI 掩盖参数错误；三语帮助同步更新）；**多代日志轮转**——`FileLoggerService` 由单代 `.1` 升级为 `.1→.2→…→.5` 标准滚动（默认保留 5 代、超限淘汰最旧、0600 权限随 `File.Move` 继承、过期清理覆盖全部代次）；**并发管线锁内精简**——启动/达限日志与完成消息格式化移出 `gate` 锁（缩短高并发临界区），审查确认 `gateCts`/`engineCts`/信号量经 `using` 在取消与异常路径下均确定性释放；测试 48 → 50 项全过、`dotnet build` 0 警告 0 错误。详细内容见 [docs/20261104-0854-批次7完成报告-GLM-5.3.md](docs/20261104-0854-批次7完成报告-GLM-5.3.md)。

`0.7.0` 完成批次 6 并收官 2026-11-03 至 11-04 的全部六批次重构：三平台打包脚本体系（`scripts/package-{macos,windows,linux,all}.sh`，产物命名与 VERSION 严格绑定；macOS 输出 `.app.zip` 已本地实测）与 GitHub Releases 自动发布流（`.github/workflows/release.yml`：`v*` tag 或手工触发，三平台 48 项测试为发布硬门禁，gh CLI 创建 Release 并上传三平台附件，tag 与 VERSION 一致性校验）。六批次累计交付：**批次 0-2**（表征测试护栏→后处理/执行管线/来源收集/界面会话四层下沉，`BatchOperationService` 1,020→425 行、`MainWindowViewModel` 1,673→1,448 行、17 项表征零漂移、尾部斜杠致命缺陷阻断）；**批次 3-5**（CLI 五语言 `--language`＋NDJSON `--output-format json`、RAR 官方完整分发包合规化、MIT LICENSE、日志 0600/轮转/清理、CLI 错误全本地化、受控并发 `--concurrency/-j` 双令牌调度实测 2.4× 加速）；测试 30 → 48 项全过、0 警告 0 错误。详细内容见 [docs/20261104-0232-全项目六批次重构全面收官报告-GLM-5.3.md](docs/20261104-0232-全项目六批次重构全面收官报告-GLM-5.3.md)。

## 下一步待实现

建议优先说明分卷编号连续时仍可能缺少末卷或卷内容有误。句柄不足时需区分并发过高、单个目录超限和扩展权限提交。空租约回收、分卷组恢复、托盘和显示缩放的计划见[下一步待实现](docs/20261215-1534-下一步待实现-GPT-6.md)。

**项目定位**：这是一个**本地桌面应用**，日常在Windows64验证，Linux可在获授权的服务器独立验证，不依赖云端持续集成或发布。
按用户决定，macOS 正式签名与公证、RAR 随 Linux 产物分发的许可结论、云端 Actions 三类事项均不再处理，也不再列为待办；仓库内 `.github/workflows/` 仅作历史资产保留。

本机打包运行：

```bash
zsh scripts/package-macos.sh
open /Applications/BatchCompress.Avalonia.app
```

## 功能

- 批量压缩和解压，支持目录、手动列表及 TXT 文件列表。
- 压缩前检查批次输出冲突、来源覆盖和输出目录递归风险，预检失败时不创建输出目录。
- 支持创建与解压 `rar`、`7z`、`zip`、`tar`、`gz`、`bz2`、`xz`、`wim`；RAR 使用 RAR，其余使用官方 `7zz`；7zz 只读格式可解压。
- 支持随机密码、自定义密码、旧版兼容密码查询、分卷、恢复记录、固实压缩、压缩级别、校验、注释、临时目录和既有文件处理策略。
- 支持删除或移动源文件、跳过已处理项目、附件目录、大小限制、完成后关机及取消关机。
- 压缩进程使用 `ProcessStartInfo.ArgumentList` 传递独立参数，并发异步读取 stdout/stderr；命令日志保留原始输出，**不会脱敏或替换密码**。
- 自动跳过 Windows、macOS、Linux 的常见系统元数据和锁文件，例如 `desktop.ini`、`.DS_Store`、`Thumbs.db`、`.Trash-*`。
- 支持拖放、快捷键、原生文件/文件夹选择器、原生通知、系统托盘、窗口位置与尺寸记忆。
- 提供完整 CLI：`compress`、`extract`、精确多输入、目录批处理、TXT 密码清单、密码文件/标准输入、dry-run、详细输出和严格参数校验。

## 依赖与平台

源码构建需要 .NET 11 SDK（开发工具包）。非 RAR 格式使用官方 7-Zip（归档工具）。归档工具的来源与打包方式按平台区分。

- 所有平台：`BATCHCOMPRESS_RAR_PATH` 可指定一个完整的、用户已获授权的 `rar` 可执行文件，并优先于默认查找路径；`BATCHCOMPRESS_7ZZ_PATH` 可显式指定官方 `7zz` 路径，程序不再从当前工作目录查找它。
- Windows：**发布包不携带 7-Zip**。首次运行（界面启动或命令行真实执行）时若找不到 7-Zip，会从 7-Zip 官方渠道自动下载并安装到当前用户目录 `%LOCALAPPDATA%\BatchCompress\7zip`，不需要管理员权限；下载优先使用官方发布接口给出的 SHA-256 校验值，校验不通过会拒绝安装。自动安装失败时会提示手动从 <https://www.7-zip.org/download.html> 安装。创建 RAR 仍需安装 WinRAR。
- macOS：项目内含官方 7-Zip 26.05 universal `7zz`；RAR 可安装到系统。Apple Silicon 应用包由 `scripts/package-macos.sh` 生成并安装到 `/Applications`；若要私有注入 RAR，设置 `BATCHCOMPRESS_RAR_DIR` 为同时含 `rar`、`unrar` 的目录。
- Linux：项目内分别包含官方 7-Zip 26.05 x64、ARM64 `7zz`。默认 x64 打包复制 `tools/rarLinux/`，可传 `--no-rar` 省略。ARM64 构建不复制该目录。

早期仅保留单文件 `rar` 时的分发风险，见 [历史风险说明](docs/20260929-2351-RAR二进制许可风险说明-未标注.md)。当前包内容以项目文件和打包脚本为准。

仅 `rar` 可用于创建 RAR 归档；`unrar` 不能完成压缩。

## 开发与验证

```bash
dotnet restore
dotnet build BatchCompress.Avalonia.sln --nologo
dotnet run --project BatchCompress.Avalonia.csproj --no-build
dotnet run --project BatchCompress.Avalonia.Tests/BatchCompress.Avalonia.Tests.csproj --nologo
```

命令行示例：

```bash
# 精确压缩一个目录为 7z；密码从文件读取，不必直接写在本工具命令行中
dotnet run --project BatchCompress.Avalonia.csproj -- compress \
  --input ./data --output ./archives --format 7z \
  --password-file ./password.txt --test --verbose

# 解压多个归档；--input 可重复
dotnet run --project BatchCompress.Avalonia.csproj -- extract \
  --input ./a.7z --input ./b.7z --output ./extracted \
  --format 7z --password-stdin

# 只列出任务，不创建输出目录或归档
dotnet run --project BatchCompress.Avalonia.csproj -- compress \
  --source ./batch --output ./archives --format rar --dry-run
```

使用 `--help` 查看所有选项。参数错误返回 `2`，任务失败返回 `1`，Ctrl+C 取消返回 `130`。完整语义见[命令行参考](文档/COMMAND_LINE.md)。
归档子进程参数与原始日志会保留密码，日志不得作为可公开数据处理。

macOS 打包、安装与启动：

```bash
scripts/package-macos.sh
open /Applications/BatchCompress.Avalonia.app
```

不要使用 `open -n` 启动应用。该参数会强制创建新实例，可能在 macOS Dock 的最近使用区域留下同一应用的重复记录。

测试项目覆盖格式路由、密码参数、取消、失败退出码、恢复记录、旧密码、系统元数据过滤，以及官方 `7zz` 的真实带密码压缩与解压。

## 文档

`文档/` 保存实现层面的长期文档：

- [文档索引](文档索引.md)：`docs/` 下进度、方案、风险和历史文档的完整索引。
- [架构](文档/ARCHITECTURE.md)：当前组件、数据流和平台边界。
- [快速参考](文档/QUICK_REFERENCE.md)：日常使用和排障。
- [命令行参考](文档/COMMAND_LINE.md)：完整选项、输入语义、退出码与示例。
- [跨平台功能评估](文档/跨平台功能补充评估.md)：已实现能力和平台限制。

`docs/` 保存按 `YYYYMMDD-HHMM-标题-模型名.md` 命名的进度、决策与风险记录。下面只登记**当前有效**的几份：

- [当前开发进度](docs/20261215-1534-当前开发进度-GPT-6.md)记录 0.8.52 最新服务器补测和已知限制。
- [下一步待实现](docs/20261215-1534-下一步待实现-GPT-6.md)列出分卷预检、受限资源和租约回收的建议与复测重点。
- [服务器分卷预检与句柄上限及租约补测](docs/20261215-1534-服务器分卷预检与句柄上限及租约补测-GPT-6.md)记录 72 组分卷、并发失败重试、扩展模式回滚和租约计时。
- [服务器只读权限修复与扩展验收](docs/20261215-1439-服务器只读权限修复与扩展验收-GPT-6.md)记录版本对照、只读往返、实际写满、分卷与并发结果及成品摘要。
- [来源按缺失成员恢复与中断重试验收](docs/20261215-1313-来源按缺失成员恢复与中断重试验收-GPT-6.md)记录实测复制量、权限与数据流校验、退出重试和发布包摘要。
- [取消与中断后的来源恢复](docs/20261215-1230-取消与中断后的来源恢复及分卷提交验收-GPT-6.md)记录故障复现、发布包摘要及已验证的边界。
- [扩展数据权限支持与性能观测及双平台验收](docs/20261215-0332-扩展数据权限支持与性能观测及双平台验收-GPT-6.md)记录实现范围、原始性能统计、Windows101项/Linux45项最终包验收及摘要。
- [七项数据保护与恢复问题修复及双平台验收](docs/20261214-2038-七项数据保护与恢复问题修复及双平台验收-GPT-6.md)为0.8.48历史修复与验收快照。
- [整体分析与解压后处理及恢复边界复查](docs/20261214-1904-整体分析与解压后处理及恢复边界复查-GPT-6.md)为修复前7项证据，问题已由0.8.48处理。
- [服务器Linux64复测验收](docs/20261214-1719-服务器Linux64复测验收-GPT-6.md)记录服务器环境、隔离目录、构建、回归与进程清理结果。
- [待办实现与双平台验证及后处理压力测试](docs/20261213-1713-待办实现与双平台验证及后处理压力测试-GPT-6.md)记录Linux文件保护、恢复管理、安全更新后处理、性能成本、空间不足和最终包摘要。
- [冻结来源后处理与原子恢复及崩溃回收修复](docs/20261213-1617-冻结来源后处理与原子恢复及崩溃回收修复-GPT-6.md)记录安全行为、取消边界、恢复重试、目录归属及产物摘要。
- [后处理时序与恢复重试补充复查](docs/20261213-1527-后处理时序与恢复重试补充复查-GPT-6.md)为0.8.45修复前证据，五项已由0.8.46处理。
- [六项边界修复与Windows64发布验收](docs/20261213-1438-六项边界修复与Windows64发布验收-GPT-6.md)记录行为、事务、性能采样、153项回归、最终包39项组合及摘要。
- [整体复查与后处理清理及预检性能分析](docs/20261213-1213-整体复查与后处理清理及预检性能分析-GPT-6.md)为0.8.44修复前复现，六项问题已由0.8.45处理。
- [服务器Linux64构建与发布包验收](docs/20261213-1046-服务器Linux64构建与发布包验收-GPT-6.md)记录原生构建、146项测试、三格式最终包与10,000文件实测。
- [全批次来源保护与更新事务及Windows验收](docs/20261213-0402-全批次来源保护与更新事务及Windows验收-GPT-6.md)记录修复、146项测试、无窗口视图与最终包验证。
- [默认仅验证Windows64与本轮收尾](docs/20261213-0402-默认仅验证Windows64与本轮收尾-GPT-6.md)记录用户最新范围要求和清理结果。
- [0.8.43整体复查与服务器实测](docs/20261213-0246-整体复查与服务器实测及开发建议-GPT-6.md)为修复前历史，五项问题已在0.8.44处理。
- [测试环境规则与残留清理](docs/20261213-0201-测试环境规则与残留清理-GPT-6.md)记录用户最新决定、关闭操作和复查结果。
- [批次输入保护与跨平台验收](docs/20261213-0110-批次输入保护与跨平台验收-GPT-6.md)包含修复行为、测试结果和发布包校验值。
- [隔离桌面测试记录](docs/20261213-0110-隔离桌面测试记录-GPT-6.md)说明账号 x 的后台桌面尝试、清理和未完成的界面验收。
- [0.8.42 整体分析与开发测试建议](docs/20261212-2121-整体分析与开发测试建议-GPT-6.md)保留修复前的复现与判断，当前状态以新版报告为准。
- [v0.8.28 收官报告](docs/20261127-1046-v0.8.28按卷大小写检测与全平台验证收官报告-Gemini-4-Neon.md)：按卷大小写检测、真实 APFS 卷 0-SKIP 实测与三平台发布构建验证。
- [v0.8.27 完成报告](docs/20261127-1038-v0.8.27失败项一键重试与校验完善完成报告-Gemini-4-Neon.md)：失败项一键加载重试、`COMMAND_LINE.md` 补全与严格解压夹具。
- [v0.8.26 完成报告](docs/20261127-1025-v0.8.26解压警告智能分级判定完成报告-Gemini-4-Neon.md)：解压返回码 1 三层智能分级判定（方案 A）。
- [v0.8.25 完成报告](docs/20261126-1456-v0.8.25严格解压与日志搜索及旧源码归档完成报告-Gemini-4-Neon.md)：`--strict-extract` 严格解压、日志搜索过滤与 `old/` 归档清理。
- [v0.8.24 完成报告](docs/20261126-1410-v0.8.24异步引擎校验与结果不可变化完成报告-Gemini-4-Neon.md)：异步引擎可用性校验与 `ArchiveResult` 不可变化。
- [v0.8.23 完成报告](docs/20261126-1404-v0.8.23数据安全加固完成报告-Gemini-4-Neon.md)：解压回滚大小写保护与界面删除源二次确认。
- [整体分析与下一步开发建议（0.8.22）](docs/20261126-1350-整体分析与下一步开发建议-Claude-Opus-4.6.md)：整体分析——解压快照大小写误删风险、IsAvailable 阻塞、三批建议与两件待拍板事项。
- [v0.8.22 完成报告](docs/20261121-0029-v0.8.22压缩不完整直接判失败-Claude-Opus-5.5.md)：压缩不完整判失败的改动、行为对比与验收。
- [运行日志明文密码决定与警告行为](docs/20261121-0012-运行日志保留明文密码决定与警告行为说明-Claude-Opus-5.5.md)：密码日志策略与未开启后处理时的警告表现。
- [v0.8.20 完成报告](docs/20261120-2335-v0.8.20归档警告保留来源修复-Claude-Opus-5.5.md)：改动、行为变化与验收。
- [整体分析与数据丢失缺陷](docs/20261120-2327-整体分析与数据丢失缺陷-Claude-Opus-5.5.md)：复现步骤、证据位置与修复建议。
- [v0.8.19 完成报告](docs/20261120-1648-v0.8.19并发输入框修复与版本递增修正-GPT-6.md)：本轮设计、改动、版本工具修正、打包验收与限制。
- [v0.8.18 完成报告](docs/20261120-1553-v0.8.18批次安全与命令行收尾-GPT-6.md)：批次输出预检、来源路径、Windows 命令行接线及验收记录（历史版本）。
- [整体分析与下一步开发建议](docs/20261116-2150-整体分析与下一步开发建议-Claude-Opus.md)：历史分析（`0.8.13`）；当前待办以本节链接的新版清单为准。
- [项目运行机制分析](docs/20261105-2243-项目运行机制分析-Claude-Opus.md)：启动、分层、执行链与发布运行的全链路说明（历史，部分细节可能已变化）。
- [RAR 二进制许可风险说明](docs/20260929-2351-RAR二进制许可风险说明-未标注.md)：官方协议依据与已落实的决策 B。
- 其余 `docs/YYYYMMDD-HHMM-*.md` 是历史记录，保留原文但**可能已被后续版本推翻**；完整清单见 [文档索引.md](文档索引.md)。

按类别整理的可复用经验、避坑速查见 [经验/README.md](经验/README.md)。

历史 WinForms 设计和早期改动记录保留在 `文档/`，仅用于追溯，不代表当前实现。
