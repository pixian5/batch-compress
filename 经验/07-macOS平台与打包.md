# macOS 平台与打包经验

> 当前基线（0.8.61，2026-12-22）：本主题的旧章节保留为历史记录。当前入口是 [当前开发进度](../docs/20261222-2331-当前开发进度-GPT-6.md)、[下一步待实现](../docs/20261222-2331-下一步待实现-GPT-6.md) 和 [整理记录](../docs/20261222-2331-文档与经验全面整理-GPT-6.md)。涉及测试数字、平台状态或实现细节时，以最新源码和 [0.8.61 服务器验收](../docs/20261220-0043-0.8.61命令行预扫描复核与服务器验收-GPT-6.md) 为准。
> 历史环境记录：该轮工作环境曾为 Apple Silicon（苹果芯片，arm64）Mac、macOS 27。这不是当前开发机环境；当前平台范围以项目根目录 AGENTS.md 和对应验收记录为准。

## 1. 图形界面启动前的显示链预检

显示器唤醒、切换、登录项启动时，CoreVideo 的 `CVDisplayLinkCreateWithActiveCGDisplays`
可能短暂返回 `-6661`，Avalonia 会在建窗前抛 `RenderTimer` 异常导致整个进程退出。
**做法**：只在 macOS、且只在进入图形界面之前，用同一个 API 做预检——
连续两次成功（中间隔约 100 毫秒）才继续，失败每 500 毫秒重试、每 10 秒提示一次。
命令行模式不经过这段。没有可用显示器时保持等待是合理的，因为此时系统本来也无法呈现窗口。

## 2. Avalonia 自带托盘在 macOS 不生成状态栏项

实测 `TrayIcon` 不创建系统状态栏项目，因此随应用包分发一个 Swift 编译的原生帮助进程
`BatchCompress.StatusBarHelper`，显示「压」字与显示/隐藏、退出菜单。
**`0.8.39` 联动升级**：`StatusBarHelper.swift` 在 `stdout` 关闭缓冲（`setbuf(stdout, nil)`）并在点击菜单项时输出单行指令（`toggle` / `show` / `quit`），由 `App.axaml.cs` 的 `StartStatusBarCommandListener` 异步读取并在 UI 线程驱动窗口显隐切换与统一的 `window.Close()`（确保托盘退出同样触发执行中关窗确认，而非直接强退）；旧辅助进程统一经 `StopMacStatusBarHelper()` 关闭并调用 `Process.Dispose()`，`desktop.Exit` 确保退订静态语言事件与清理帮助进程。
主进程退出后帮助进程也会基于 `kqueue` 监视父 PID 自动结束。

## 3. 帮助进程的文案在启动时固定，切换语言必须重启它

传给它的参数是主进程 PID 加三条文案（提示文字、显示/隐藏、退出）；
`LocalizationService` 变化时主程序先结束旧进程再带新文案启动，其它平台则重建 `NativeMenu`。
判断「语言真的变了」要比较字符串实例，避免同一实例重复通知导致反复重建。

## 4. 发布用自包含单文件，装好后不依赖本机 .NET

`dotnet publish -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true`，
再用 `swiftc` 编译状态栏帮助进程，组装 `.app`（MacOS、Resources、Info.plist、icns、tools/7zip），
最后 `codesign` 签名。开发机运行才需要 .NET 11 开发工具包（SDK）。

## 5. 版本号写进 plist 后要回读校验

脚本从根目录 `VERSION` 读版本，写入 `CFBundleShortVersionString` 与 `CFBundleVersion`，
再用 `PlistBuddy` 读回来比对，不一致就报错退出，避免装出与源码不一致的版本。

## 6. 图标要两套容器

Avalonia 用 PNG，访达用 ICNS。先用 `sips` 把 ICO 转 PNG，生成各尺寸 iconset，
再 `iconutil` 产出 `.icns`。打包脚本会校验 `7zz` 是通用二进制、RAR 是 arm64，
拒绝错误的 Linux ELF 文件。

## 7. 不要用 `open -n` 启动应用

会强制创建新实例，在 Dock 的「最近使用」留下重复记录。正常用 `open /Applications/BatchCompress.Avalonia.app`。

## 8. 打包脚本的几个开关要记住

默认仅测试win64，其他平台需用户明确指定。0.8.44的历史跨平台包检查发现从Windows上传源码会丢失7zz执行位，打包阶段应显式设置对应工具权限，不能只检查主程序可执行。ARM64原生运行缺环境时只报告结构检查通过，不能以架构匹配替代运行结果。

- 无参数：安装到 `/Applications`（可用 `BATCHCOMPRESS_APP_DIR` 改输出位置）。
- `--dist`：只产出 `.app.zip`，不动本机已安装版本，产物名与 `VERSION` 绑定。
- `--check`：只检查 `dotnet` / `swiftc` / `VERSION` 是否就绪。
- `BATCHCOMPRESS_RAR_DIR`：私有注入 RAR 时才设置，必须同时含 `rar` 与 `unrar`。

三平台另有 `package-linux.sh` / `package-windows.sh` / `package-all.sh`；其中 `package-linux.sh` 从 `0.8.40` 起支持 `--arch x64|arm64`（`x64` 携带完整 11 文件的 `tools/rarLinux` 与 `linux-x64/7zz`；`arm64` 仅携带随仓 `tools/7zip/linux-arm64/7zz`），`package-all.sh --check` 同时校验三平台与 `linux-arm64`；
`.github/workflows/release.yml` 在推送 `v*` 标签时触发三平台发布（按项目定位保留为历史资产）。

0.8.43 实测发现 Windows 脚本在暂存目录打包时传入 basename（文件名）会把归档写到待删除目录。最终路径应先转为绝对路径，再实际执行打包、删除暂存、确认产物、解包查询版本及归档往返。`--check` 只确认工具就绪，无法发现这种路径错误。Windows 脚本固定 LF（换行符），以 Linux 交叉发布后在 Windows 宿主验收。详见 [三份最终包验收](../docs/20261213-0110-批次输入保护与跨平台验收-GPT-6.md)。用户 MacBook 验收目前明确暂缓。

---

**历史来源（仅追溯）**：
[修复 macOS 显示链启动竞态](../docs/20260810-1532-修复macOS显示链启动竞态-GPT-5.md)、
[归档发布与界面状态修复](../docs/20260810-2059-归档发布与界面状态修复-GPT-5.md)、
[六批次重构收官报告](../docs/20261104-0232-全项目六批次重构全面收官报告-GLM-5.3.md)。
⚠️ 早期文档写「版本 0.4.4、测试 24 项、macOS 26」都是当时环境，不适用于当前机器。
