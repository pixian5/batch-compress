using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace BatchCompress.Avalonia.Localization;

/// <summary>
/// 应用程序的全部本地化字符串。
/// 该类实现 INotifyPropertyChanged，使语言切换后界面可以立即刷新。
/// </summary>
// GPT-5, 2026-08-05：供绑定使用的可变字符串集合。LocalizationService 整体替换字符串对象，
// 使视图无需硬编码语言资源即可刷新。
public class LanguageStrings : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
    
    /// <summary>
    /// 通知所有属性已改变，以刷新全部界面绑定。
    /// </summary>
    public void RaiseAllPropertiesChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
    
    // 窗口标题。
    public string WindowTitle { get; set; } = "批量压缩解压工具";
    
    // 语言选择器。
    public string LanguageLabel { get; set; } = "语言：";
    
    // 来源与目标区域。
    public string SourceAndDestination { get; set; } = "来源与目标";
    public string FromTxtMode { get; set; } = "从txt读取要解压的文件：";
    public string CompressionTxtMode { get; set; } = "从txt读取待压缩路径：";
    public string CompressFolderMode { get; set; } = "压缩此文件夹内所有文件：";
    public string DecompressFolderMode { get; set; } = "解压此文件夹内的归档：";
    public string SavePathWatermark { get; set; } = "待压缩/解压文件保存路径";
    public string SelectDirectory { get; set; } = "选择目录";
    public string TxtPathWatermark { get; set; } = "TXT文件的路径";
    public string SelectTxt { get; set; } = "选txt";
    public string SameAsAbove { get; set; } = "同上";
    public string DestinationWatermark { get; set; } = "目的地";
    
    // 压缩选项区域。
    public string CompressionOptions { get; set; } = "压缩选项";
    public string DecompressionOptions { get; set; } = "解压选项";
    public string FileNameLabel { get; set; } = "文件名（不含扩展名）：";
    public string QueryPassword { get; set; } = "查询密码";
    public string RandomPassword { get; set; } = "文件名密码";
    public string CustomPasswordWatermark { get; set; } = "自定义密码";
    public string CopiedToClipboard { get; set; } = "（已复制到剪贴板）";
    public string ExtensionLabel { get; set; } = "扩展名：";
    public string Verify { get; set; } = "校验";
    public string CompressionLevelLabel { get; set; } = "压缩率：";
    public string NoCompression { get; set; } = "不压缩";
    public string Light { get; set; } = "轻度";
    public string Fast { get; set; } = "快速";
    public string Standard { get; set; } = "标准";
    public string Better { get; set; } = "较好";
    public string Best { get; set; } = "最佳";
    public string Solid { get; set; } = "固实";
    public string QuickOpen { get; set; } = "快速打开";
    public string Volume { get; set; } = "分卷";
    public string SkipExisting { get; set; } = "跳过现有文件";
    public string UpdateExisting { get; set; } = "更新现有文件";
    public string OverwriteExisting { get; set; } = "覆盖现有文件";
    public string EnableComment { get; set; } = "启用注释";
    public string SkipProcessed { get; set; } = "跳过已处理";
    public string TempDirectory { get; set; } = "临时目录：";
    public string MaxSizeLabel { get; set; } = "最大处理大小(GB)：";
    public string AddAttachments { get; set; } = "添加附件";
    
    // 后处理选项。
    public string AfterProcessing { get; set; } = "压缩或解压后";
    public string AfterCompression { get; set; } = "压缩完成后";
    public string AfterDecompression { get; set; } = "解压完成后";
    public string DeleteSource { get; set; } = "删除源";
    public string MoveSource { get; set; } = "移动源";
    public string ShutdownAfterComplete { get; set; } = "完成后关机";
    
    // 操作按钮。
    public string Compress { get; set; } = "压缩";
    public string Decompress { get; set; } = "解压";
    public string Cancel { get; set; } = "中止";
    public string RefreshList { get; set; } = "更新列表";
    public string ClearLogs { get; set; } = "清空日志";
    public string OpenOutput { get; set; } = "打开输出";
    public string OpenSource { get; set; } = "打开源";
    public string ZoomIn { get; set; } = "放大";
    public string ZoomOut { get; set; } = "缩小";
    
    // 状态显示。
    public string CurrentFile { get; set; } = "当前文件：";
    public string Success { get; set; } = "成功：";
    public string Failure { get; set; } = "失败：";
    public string Ignored { get; set; } = "忽略：";
    public string ProcessedSize { get; set; } = "已处理大小：";
    public string TotalFileSize { get; set; } = "总文件大小：";
    public string ElapsedTime { get; set; } = "已用时间：";
    public string RemainingTime { get; set; } = "剩余时间：";
    public string ProcessingSpeed { get; set; } = "处理速度：";
    public string ProcessingSpeedUnit { get; set; } = "MB/秒";
    public string EstimatedCompletion { get; set; } = "预计完成：";
    
    // 标签页标题。
    public string FileListTab { get; set; } = "待处理文件列表";
    public string SuccessLogTab { get; set; } = "成功记录";
    public string FailLogTab { get; set; } = "失败记录";
    public string CommandLogTab { get; set; } = "命令日志";
    public string CompressionTab { get; set; } = "压缩配置";
    public string DecompressionTab { get; set; } = "解压配置";
    public string LogsTab { get; set; } = "日志";
    public string StartTab { get; set; } = "开始";
    
    // 对话框按钮。
    public string Ok { get; set; } = "确定";
    public string CancelDialog { get; set; } = "取消";
    public string Hint { get; set; } = "提示";
    public string SelectSaveDirectory { get; set; } = "请选择待解压文件保存目录";
    public string SelectPasswordTxt { get; set; } = "选择密码本TXT文件";
    public string TextFile { get; set; } = "文本文件";
    public string AllFiles { get; set; } = "所有文件";
    public string SelectSourceFolder { get; set; } = "选择来源文件夹";
    public string SelectOutputFolder { get; set; } = "选择输出文件夹";
    public string SelectSaveFolder { get; set; } = "选择待压缩/解压文件保存目录";
    public string SelectTextFile { get; set; } = "选择文本文件";
    
    // 日志文本。
    public string DroppedFolder { get; set; } = "拖入文件夹: ";
    public string DroppedTxtFile { get; set; } = "拖入TXT文件: ";
    public string Ready { get; set; } = "就绪";
    public string CompressionComplete { get; set; } = "压缩完成";
    public string DecompressionComplete { get; set; } = "解压完成";
    public string SuccessFailMessage { get; set; } = "成功: {0}, 失败: {1}";
    public string NoFilesToProcess { get; set; } = "没有要处理的文件";
    public string TryingToLoadAutomatically { get; set; } = "列表中没有文件，正在自动加载...";
    public string StillNoFiles { get; set; } = "仍然没有要处理的文件";
    public string CancellingOperation { get; set; } = "正在取消操作...";
    public string PasswordSetSuccessfully { get; set; } = "密码设置成功";
    public string Warning7zFormat { get; set; } = "7z 使用官方 7-Zip；恢复记录、快速打开和 RAR 注释选项不会应用。";
    public string SolidDisabledForStore { get; set; } = "存储模式下已禁用固实压缩";

    // 运行消息：压缩与解压流程日志、完成统计、通知与取消提示。
    public string CompressionPageOnly { get; set; } = "压缩命令只能从压缩配置页或开始页启动。";
    public string DecompressionPageOnly { get; set; } = "解压命令只能从解压配置页或开始页启动。";
    public string OptionConflict { get; set; } = "选项冲突";
    public string UpdateConflictsLockArchive { get; set; } = "更新现有文件不能与锁定归档同时使用。请取消其中一个选项。";
    public string OperationCompletionSummary { get; set; } = "\n完成: 成功={0}, 归档失败={1}, 后处理失败={2}, 忽略={3}, 未找到={4}, 分卷不完整={5}, 歧义={6}";
    public string OperationResultSummary { get; set; } = "成功: {0}, 归档失败: {1}, 后处理失败: {2}";
    public string OperationCancelled { get; set; } = "{0}已取消";
    public string OperationError { get; set; } = "错误: {0}";

    // 关机计划与取消关机。
    public string ShutdownScheduledLog { get; set; } = "已请求系统在一分钟后关机，可使用“取消关机”撤销。";
    public string ShutdownScheduledTitle { get; set; } = "关机计划";
    public string ShutdownScheduledBody { get; set; } = "系统将在一分钟后关机。可以在应用中取消。";
    public string ShutdownCancelledLog { get; set; } = "已请求取消关机。";
    public string ShutdownCancelledTitle { get; set; } = "已取消关机";
    public string ShutdownCancelledBody { get; set; } = "已向系统发送取消关机请求。";

    // 密码查询结果行。
    public string PasswordQueryArchiveName { get; set; } = "归档名: {0}";
    public string PasswordQueryBasis { get; set; } = "密码依据: {0}";
    public string PasswordQueryCompression { get; set; } = "压缩密码: {0}";
    public string PasswordQueryDecompression { get; set; } = "解压密码: {0}";
    public string PasswordQueryUtf8Full { get; set; } = "UTF8-8位: {0}";
    public string PasswordQueryUtf8Short { get; set; } = "UTF8-4位: {0}";
    public string PasswordQueryGb2312 { get; set; } = "GB2312-4位: {0}";
    public string PasswordQueryLegacyHeader { get; set; } = "旧版兼容密码:";

    // 阶段性进度通知。
    public string ProgressNotificationTitle { get; set; } = "{0}进行中";
    public string ProgressNotificationBody { get; set; } = "已处理 {0} 项，成功 {1}，归档失败 {2}，后处理失败 {3}，当前：{4}{5}";
    public string ProgressNotificationRemaining { get; set; } = "，剩余约 {0}";

    // 文本清单导入诊断。
    public string CompressionListLabel { get; set; } = "压缩路径清单";
    public string PasswordBookLabel { get; set; } = "密码本";
    public string TextImportSummary { get; set; } = "[{0}] 请求={1}，已匹配={2}，大小={3} GB，预计约 {4} 秒";
    public string TextImportMissing { get; set; } = "[{0}] 未找到 {1} 项:";
    public string TextImportIncompleteVolumes { get; set; } = "[{0}] 分卷不完整 {1} 项:";
    public string TextImportAmbiguous { get; set; } = "[{0}] 名称或编号存在歧义 {1} 项:";
    public string PasswordBookUnmatched { get; set; } = "[密码本] 以下归档未在密码本找到，共 {0} 个:";
    public string PasswordBookVolumeCandidates { get; set; } = "[密码本] 以下归档疑似分卷，共 {0} 个:";

    // 目录大小统计错误。
    public string DirectorySizeFileError { get; set; } = "读取文件大小失败：{0}：{1}";
    public string DirectorySizeAccessError { get; set; } = "访问目录失败：{0}：{1}";

    // 批处理服务逐项状态（同时用于界面日志与命令行输出）。
    public string FormatCannotCreate { get; set; } = "不支持创建 {0} 格式归档。当前支持：{1}。";
    public string ItemNotFound { get; set; } = "未找到: {0}";
    public string BatchOutputCollision { get; set; } = "批次输出目标冲突，已在执行前停止：{0}（来源：{1}）";
    public string BatchOutputInsideSource { get; set; } = "输出目录位于待压缩目录内部，已在执行前停止：{0} -> {1}";
    public string BatchOutputMatchesSource { get; set; } = "输出文件会覆盖本批次来源，已在执行前停止：{0}（来源：{1}）";
    public string BatchOverlappingSources { get; set; } = "删除或移动来源时不允许父子路径重叠，已在执行前停止：{0}";
    public string SkipExistingOutput { get; set; } = "[跳过] 已存在：{0}";
    public string CompressionStarted { get; set; } = "[开始压缩] {0}";
    public string ExtractionStarted { get; set; } = "[开始解压] {0}";
    public string ItemSucceeded { get; set; } = "成功: {0}";
    public string ItemFailed { get; set; } = "失败: {0} - {1}";
    public string ItemSucceededWithPostProcessFailure { get; set; } = "成功但后处理失败: {0}（原因：{1}）";
    // 后处理失败原因（删除/移动/目标冲突）：既并入失败记录消息，也写入诊断日志。
    public string PostProcessDeleteSourceFailed { get; set; } = "删除源失败：{0}：{1}";
    // 0.8.20：归档程序返回警告时跳过删除/移动来源。{0}=返回码，{1}=条目名。
    public string PostProcessSkippedArchiveWarning { get; set; } = "归档程序返回警告（返回码 {0}），可能有文件未写入归档，已保留来源未删除/移动：{1}";
    public string PostProcessMoveSourceFailed { get; set; } = "移动{0}失败：{1}：{2}";
    public string PostProcessHandleArchiveFailed { get; set; } = "处理解压归档失败：{0}：{1}";
    public string PostProcessMoveTargetExists { get; set; } = "{0}目标已存在，已保留双方文件：{1}";
    public string PostProcessMoveFailed { get; set; } = "移动{0}失败：{1} -> {2}：{3}";
    public string PostProcessArchiveTargetExists { get; set; } = "解压归档目标已存在，已保留整组源卷：{0}";
    public string PostProcessItemCompressionSource { get; set; } = "压缩源";
    public string PostProcessItemDecompressionArchive { get; set; } = "解压归档";
    public string SizeLimitReached { get; set; } = "已达到大小上限";
    public string CannotResolveArchive { get; set; } = "无法解析: {0} - {1}";
    public string CaseAmbiguitySkipped { get; set; } = "文件名大小写存在歧义，已跳过: {0}";
    public string DuplicateVolumeSkipped { get; set; } = "分卷编号重复，已跳过: {0}";
    public string DuplicateArchiveSkipped { get; set; } = "重复的归档任务，已跳过：{0}";
    public string IncompleteVolumesSkipped { get; set; } = "分卷不完整，已跳过：{0}（{1}）";
    public string MissingFirstVolume { get; set; } = "缺少编号 1 的首卷";
    public string MissingVolumeNumbers { get; set; } = "缺少分卷编号 {0}";
    // 归档程序原始输出的日志前缀（后接 command/stdout/stderr 固定英文技术词）。
    public string CompressionCommandLabel { get; set; } = "压缩命令";
    public string ExtractionCommandLabel { get; set; } = "解压命令";

    // GPT-5, 2026-09-30：界面文案本地化收口新增词条（提示、标签、按钮、帮助与托盘）。
    // 来源与目标区域提示。
    public string TooltipLanguageSwitch { get; set; } = "切换界面显示语言";
    public string TooltipSourceMode { get; set; } = "选择从文本文件读取，或扫描源目录";
    public string TooltipSaveFilePath { get; set; } = "选择或输入待处理文件所在目录";
    public string TooltipBrowseSaveFile { get; set; } = "选择待处理文件目录";
    public string TooltipTxtPath { get; set; } = "包含文件路径和密码的文本文件";
    public string TooltipBrowseTxt { get; set; } = "选择文件列表或密码文本";
    public string TooltipSameAsAbove { get; set; } = "将输出和临时目录设为源目录";
    public string TooltipOutputPath { get; set; } = "压缩包或解压文件的输出目录";
    public string TooltipBrowseOutput { get; set; } = "选择输出目录";

    // 压缩选项区域提示与标签。
    public string TooltipPasswordQueryFileName { get; set; } = "输入文件名以生成或查询兼容密码";
    public string TooltipQueryPasswordCompression { get; set; } = "生成密码并复制当前压缩密码";
    public string TooltipRandomPasswordCompression { get; set; } = "按文件名生成压缩密码（兼容旧版，不是随机密码）";
    public string TooltipCustomPasswordCompression { get; set; } = "关闭随机密码后使用此密码";
    public string PasswordBasisLabel { get; set; } = "密码依据";
    public string TooltipPasswordNameMode { get; set; } = "文件名密码可按完整归档名或不含扩展名的文件名生成";
    public string TooltipExtensionCompression { get; set; } = "压缩格式支持 rar、7z、zip、tar、gz、bz2、xz、wim；iso 等只读格式仅用于解压";
    public string TooltipVerify { get; set; } = "压缩完成后使用对应归档程序校验结果";
    public string TooltipCompressionLevel { get; set; } = "压缩率越高，处理时间通常越长";
    public string TooltipSolid { get; set; } = "RAR 和 7z 可用，适合大量相似文件";
    public string TooltipQuickOpen { get; set; } = "为 RAR 添加快速打开信息";
    public string TooltipVolume { get; set; } = "按指定大小拆分归档";
    public string TooltipEnableComment { get; set; } = "将文本文件内容写入归档注释";
    public string TooltipSkipProcessedCompression { get; set; } = "跳过已经存在结果的文件";
    public string TooltipTempDirectory { get; set; } = "归档程序操作时使用的临时目录";
    public string RecoveryPercentLabel { get; set; } = "恢复记录 (%)";
    public string TooltipRecoveryRecord { get; set; } = "RAR 恢复记录占比，范围 0 到 100";
    public string TooltipRecoveryRecordScope { get; set; } = "仅 RAR 使用；ZIP 和 7z 会忽略该值";
    public string TooltipMaxSizeCompression { get; set; } = "达到该总大小后停止继续处理";
    public string LockArchive { get; set; } = "锁定归档";
    public string TooltipLockArchive { get; set; } = "仅 RAR 使用；锁定后不能更新已有归档";
    public string AttachmentDirectoryLabel { get; set; } = "附件目录（每行一个目录）";
    public string TooltipAttachmentList { get; set; } = "压缩完成后附加到归档中的目录";
    public string Browse { get; set; } = "浏览";
    public string SelectAttachmentFolder { get; set; } = "选择附件目录";
    public string TooltipDeleteSource { get; set; } = "仅在操作成功后删除源文件，请谨慎使用";
    public string TooltipMoveSource { get; set; } = "仅在操作成功后移动源文件";
    public string TooltipShutdown { get; set; } = "全部任务完成后请求系统在一分钟后关机";
    public string CancelShutdown { get; set; } = "取消关机";
    public string TooltipCancelShutdown { get; set; } = "取消当前已请求的系统关机";

    // 解压选项区域提示与标签。
    public string TooltipPasswordQueryFileNameDecompression { get; set; } = "输入归档文件名以生成或查询解压密码";
    public string TooltipQueryPasswordDecompression { get; set; } = "生成密码并复制当前候选密码";
    public string TooltipRandomPasswordDecompression { get; set; } = "按归档文件名生成解压密码（兼容旧版）";
    public string TooltipCustomPasswordDecompression { get; set; } = "关闭随机密码后使用此解压密码";
    public string TooltipExtensionDecompression { get; set; } = "用于目录扫描和未知归档格式的筛选";
    public string ExistingFilesLabel { get; set; } = "已有文件：";
    public string TooltipSkipProcessedDecompression { get; set; } = "跳过已标记为完成解压的归档";
    public string TooltipMaxSizeDecompression { get; set; } = "达到该归档总大小后停止继续解压";
    public string TooltipDeleteSourceDecompression { get; set; } = "解压成功后删除源归档及其分卷";
    public string TooltipMoveSourceDecompression { get; set; } = "解压成功后移动源归档及其分卷";

    // 开始页按钮提示与文案。
    public string TooltipStartCompression { get; set; } = "按当前压缩配置批量创建归档";
    public string TooltipStartDecompression { get; set; } = "按当前解压配置批量解压归档";
    public string TooltipCancelOperation { get; set; } = "请求取消正在执行的任务";
    public string TooltipRefreshList { get; set; } = "重新扫描当前配置的来源文件，快捷键 F5";
    public string TooltipClearLogs { get; set; } = "清空所有列表和日志，快捷键 Ctrl+L";
    public string ClearSource { get; set; } = "清空源";
    public string ClearSourceTooltip { get; set; } = "清空源文件列表";
    public string ClearSuccess { get; set; } = "清空成功";
    public string ClearSuccessTooltip { get; set; } = "清空成功记录";
    public string ClearFail { get; set; } = "清空失败";
    public string ClearFailTooltip { get; set; } = "清空失败记录";
    public string ClearCommand { get; set; } = "清空命令";
    public string ClearCommandTooltip { get; set; } = "清空命令日志";
    public string TooltipOpenOutput { get; set; } = "在系统文件管理器中打开输出目录";
    public string TooltipOpenSource { get; set; } = "在系统文件管理器中打开源目录";
    public string Help { get; set; } = "帮助";
    public string TooltipHelp { get; set; } = "查看快捷键和功能说明";
    public string TooltipZoom { get; set; } = "在普通窗口和最大化窗口之间切换";
    public string HideToTray { get; set; } = "隐藏到托盘";
    public string TooltipHideToTray { get; set; } = "隐藏窗口，程序继续在后台运行";
    public string ExportDiagnostics { get; set; } = "导出诊断";
    public string TooltipExportDiagnostics { get; set; } = "安全脱敏并打包导出系统诊断信息与历史日志";
    public string DiagnosticsExportSuccess { get; set; } = "诊断日志已成功导出至：{0}";
    public string DiagnosticsExportFailed { get; set; } = "导出诊断日志失败：{0}";
    public string SubProgress { get; set; } = "子项进度";
    public string BatchProgress { get; set; } = "批次进度";

    // 帮助对话框与关机确认。
    public string HelpBody { get; set; } = "快捷键：F5 刷新列表，Esc 取消操作，Ctrl+F 搜索日志，Ctrl+L 清空日志，Ctrl+H 隐藏到托盘。\n\n引擎与参数：RAR 使用 RAR，ZIP/7z 使用 7-Zip；恢复记录仅对 RAR 生效。附件目录支持每行一个或通过浏览添加多个。\n\n安全策略与重试：压缩返回警告默认判失败并回滚；解压默认拦截写入/路径等重大警告并放行轻度跨平台元数据警告（勾选“严格解压”可将全部警告判失败）；失败后可在开始页或失败记录页点击“加载失败项”一键重试。\n\n偏好与退出：程序会自动记住语言、并发度及安全的常规参数（不保存明文密码、删除源和完成后关机开关），可通过右上角“重置偏好”恢复默认。关闭窗口会退出程序，后台运行请点击“隐藏到托盘”。";
    public string ShutdownConfirmBody { get; set; } = "系统将在一分钟后关机，是否取消？";
    public string KeepShutdown { get; set; } = "继续关机";
    public string SelectCompressionList { get; set; } = "选择压缩路径清单";

    // 密码依据下拉选项（{0} 为扩展名）。
    public string PasswordNameModeFileNameWithExtension { get; set; } = "文件名.{0}";
    public string PasswordNameModeFileName { get; set; } = "文件名";

    // 托盘与状态栏菜单。
    public string TrayShowHide { get; set; } = "显示/隐藏";
    public string TrayExit { get; set; } = "退出";
    public string TrayTooltip { get; set; } = "批量压缩解压工具";

    // GLM-5.3, 2026-11-04：批次 4——CLI 解析期错误文案（跟随 --language，占位 {0}/{1}）。
    public string CliErrorUnknownOption { get; set; } = "未知参数: {0}";
    public string CliErrorFlagBoolean { get; set; } = "{0} 只能使用 true 或 false。";
    public string CliErrorMissingValue { get; set; } = "{0} 缺少参数值。";
    public string CliErrorMustBeInteger { get; set; } = "{0} 必须是整数。";
    public string CliErrorMustBeNumber { get; set; } = "{0} 必须是数字。";
    public string CliErrorBothModes { get; set; } = "压缩和解压模式不能同时指定。";
    public string CliErrorGuiWithMode { get; set; } = "--gui 不能与压缩或解压模式同时指定。";
    public string CliErrorSpecifyMode { get; set; } = "请指定 compress、extract、--compress、--decompress 或 --gui。";
    public string CliErrorOutputRequired { get; set; } = "无界面模式必须指定 --output。";
    public string CliErrorSourceRequired { get; set; } = "必须通过 --source、--input 或 --text-file 提供至少一个来源。";
    public string CliErrorTextFileExtractOnly { get; set; } = "--text-file 是解压密码清单，只能用于 extract 模式。";
    public string CliErrorSinglePasswordSource { get; set; } = "--password、--password-file、--password-stdin 只能选择一种。";
    public string CliErrorLevelRange { get; set; } = "--level 必须在 0 到 5 之间。";
    public string CliErrorRecoveryRange { get; set; } = "--recovery 必须在 0 到 100 之间。";
    public string CliErrorMaxSizeNegative { get; set; } = "--max-size 不能小于 0。";
    public string CliErrorUnknownFormat { get; set; } = "--extension 不是已识别格式：{0}。可解压格式包括：{1}。";
    public string CliErrorFormatNotCreatable { get; set; } = "--extension {0} 不支持创建；可创建格式包括：{1}。";
    public string CliErrorFormatNotExtractable { get; set; } = "--extension {0} 不支持解压。";
    public string CliErrorFormatNoPassword { get; set; } = "{0} 格式不支持密码加密，请移除密码参数。";
    public string CliErrorExistingChoices { get; set; } = "--existing 仅支持 skip、update、overwrite。";
    public string CliErrorPasswordNameChoices { get; set; } = "--password-name 仅支持 archive、base。";
    public string CliErrorUpdateLockConflict { get; set; } = "--existing update 不能与 --lock 同时使用。";
    public string CliErrorVolumeUnitChoices { get; set; } = "--volume-unit 仅支持 b、k、m、g、t。";
    public string CliErrorVolumeSizePositive { get; set; } = "--volume-size 必须是大于 0 的数字。";
    public string CliErrorDeleteMoveConflict { get; set; } = "--delete-source 和 --move-source 不能同时使用。";
    public string CliErrorVerboseQuietConflict { get; set; } = "--verbose 和 --quiet 不能同时使用。";
    public string CliErrorFileNotFound { get; set; } = "{0} 指定的文件不存在: {1}";
    public string CliErrorLanguageChoices { get; set; } = "--language 仅支持 zh-CN、zh-TW、en、ja、de（接受 en-US、ja-JP、de-DE 等区域变体）: {0}";
    public string CliErrorOutputFormatChoices { get; set; } = "--output-format 仅支持 text、json: {0}";
    public string CliErrorPrefix { get; set; } = "参数错误: {0}";
    public string CliErrorSeeHelp { get; set; } = "使用 --help 查看完整用法。";
    public string CliErrorConcurrencyRange { get; set; } = "--concurrency 必须在 1 到 16 之间。";
    // Antigravity, 2026-11-04：批次 10——日志保留天数校验错误提示。
    public string CliErrorLogRetentionRange { get; set; } = "--log-retention-days 必须是大于等于 1 的整数。";
    // Antigravity, 2026-11-04：批次 11——标准输入密码读取失败错误文案。
    public string CliErrorPasswordReadFailed { get; set; } = "无法从指定来源读取密码。";
    public string MaxConcurrencyLabel { get; set; } = "并发数：";
    public string TooltipMaxConcurrency { get; set; } = "同时执行的归档任务数（1-16）；1 为串行，较大值会同时运行多个压缩/解压进程。";

    // GLM-5.3, 2026-11-04：批次 9——GUI 附件配置“保存为默认配置/恢复默认模版”词条。
    public string SaveEnclosuresConfig { get; set; } = "保存为默认配置";
    public string ResetEnclosuresConfig { get; set; } = "恢复默认模版";
    public string TooltipSaveEnclosuresConfig { get; set; } = "将当前附件列表文本保存为程序启动时的默认配置";
    public string TooltipResetEnclosuresConfig { get; set; } = "恢复内置默认联系文案模版（不影响已保存配置，可再次保存覆盖）";
    public string EnclosuresConfigSaved { get; set; } = "附件默认配置已保存";
    public string EnclosuresConfigReset { get; set; } = "已恢复默认联系文案模版";
    public string EnclosuresConfigSaveFailed { get; set; } = "附件默认配置保存失败，详见控制台警告";

    // WorkBuddy, 2026-11-15：批次 18（P4-2）——硬件感知自适应并发推荐相关文案。
    public string CliAutoConcurrency { get; set; } = "自动并发度：{0}（处理器 {1} 核，可用内存 {2} GB）";
    public string RecommendedConcurrencyLabel { get; set; } = "推荐 {0}";
    public string ApplyRecommendedConcurrency { get; set; } = "应用推荐";
    public string TooltipRecommendedConcurrency { get; set; } = "依据处理器核心数与可用内存计算的安全并发度，点击可直接应用。";

    // WorkBuddy, 2026-11-15：批次 20（P4-3）——批处理结果报告导出。
    public string ExportBatchReport { get; set; } = "导出本次结果";
    public string TooltipExportBatchReport { get; set; } = "把本次批处理的逐项结果导出为 CSV 表格（默认不含密码与命令行）";
    public string BatchReportNoData { get; set; } = "本次没有可导出的任务结果";
    public string BatchReportSaved { get; set; } = "结果报告已保存：{0}";
    public string BatchReportFailed { get; set; } = "结果报告导出失败：{0}";

    // WorkBuddy, 2026-11-16：审查修复——结果报告的全部表头、状态、汇总与提示改为词条，
    // 让五种语言导出的 CSV / Markdown 不再出现中文骨架配英文消息的混排。
    public string ReportTitle { get; set; } = "批处理结果报告";
    public string ReportColumnIndex { get; set; } = "序号";
    public string ReportColumnOperation { get; set; } = "操作";
    public string ReportColumnSource { get; set; } = "来源";
    public string ReportColumnStatus { get; set; } = "结果";
    public string ReportColumnMessage { get; set; } = "说明";
    public string ReportColumnProcessedMB { get; set; } = "处理量(MB)";
    public string ReportColumnElapsedSeconds { get; set; } = "耗时(秒)";
    public string ReportStatusSuccess { get; set; } = "成功";
    public string ReportStatusFailed { get; set; } = "失败";
    public string ReportStatusSkipped { get; set; } = "跳过";
    public string ReportOperationCompress { get; set; } = "压缩";
    public string ReportOperationExtract { get; set; } = "解压";
    public string ReportNoteRow { get; set; } = "说明";
    public string ReportSummary { get; set; } = "共 {0} 项；成功 {1}，失败 {2}，跳过 {3}。";
    public string ReportOmittedNote { get; set; } = "另有 {0} 条因超出上限未列出，请缩小批次或分批执行";
    public string ReportCredentialRedacted { get; set; } = "（已省略含凭据的文本）";
    public string CliReportModeSkipped { get; set; } = "当前模式（{0}）不产生逐项结果，未生成报告：{1}";

    // WorkBuddy, 2026-11-16：0.8.13——命令行批处理执行器的人类可读文案。
    // 说明：DRY-RUN 清单、Completed 汇总与 DEFAULTS 行保持英文，作为稳定的机器可读契约，
    // 避免脚本解析随界面语言漂移；这里只本地化其余提示与错误。
    public string CliProgressLine { get; set; } = "已处理：成功 {0}，失败 {1}，后处理失败 {2}，跳过 {3}{4}";
    public string CliRunnerCancelling { get; set; } = "正在取消操作…";
    public string CliRunnerCancelled { get; set; } = "操作已取消。";
    public string CliRunnerLogFile { get; set; } = "日志文件：{0}";
    public string CliRunnerError { get; set; } = "错误：{0}";
    public string CliRunnerReportWritten { get; set; } = "结果报告：{0}（{1} 项）";
    public string CliRunnerReportWriteFailed { get; set; } = "错误：写入结果报告失败：{0}";
    public string CliRunnerFoundCompress { get; set; } = "找到 {0} 个待压缩项目";
    public string CliRunnerNoCompressSources { get; set; } = "没有找到可压缩的项目。";
    public string CliRunnerFoundDecompress { get; set; } = "找到 {0} 个待解压归档";
    public string CliRunnerNoDecompressSources { get; set; } = "没有找到可解压的归档。";
    public string CliRunnerNoArchiveEngine { get; set; } = "错误：没有可用的归档程序（WinRAR/RAR 或 7-Zip）。";
    public string CliRunnerOutputRequired { get; set; } = "错误：必须指定输出路径。请使用 --output 或 -o。";
    public string CliRunnerCreateOutputFailed { get; set; } = "错误：创建输出目录失败：{0}";
    public string CliRunnerPasswordReadFailed { get; set; } = "读取密码失败：{0}";
    public string CliRunnerShutdownScheduled { get; set; } = "已请求系统在一分钟后关机。";
    public string CliRunnerShutdownFailed { get; set; } = "警告：关机请求失败。";
    public string CliRunnerDiagnosticsExported { get; set; } = "诊断报告已导出：{0}";
    public string CliRunnerDiagnosticsFailed { get; set; } = "错误：导出诊断失败：{0}";
    public string CliRunnerProvisionWarning { get; set; } = "警告：{0}";
    public string CliRunnerProvisionException { get; set; } = "警告：自动安装 7-Zip 失败：{0}";
    public string CliWaitingForDisplay { get; set; } = "等待 macOS 显示器就绪后启动图形界面…";
    public string CliFatalError { get; set; } = "致命错误：{0}";

    // WorkBuddy, 2026-11-17：0.8.15——执行中关窗的确认与清理超时提示。
    public string CloseDuringOperationTitle { get; set; } = "任务正在执行";
    public string CloseDuringOperationBody { get; set; } = "当前压缩/解压尚未完成。关闭会取消任务并清理临时文件，确定退出吗？";
    public string CloseDuringOperationExit { get; set; } = "退出";
    public string CloseDuringOperationContinue { get; set; } = "继续";
    public string CloseDuringOperationTimeoutTitle { get; set; } = "清理尚未完成";
    public string CloseDuringOperationTimeoutBody { get; set; } = "任务清理超过 10 秒仍未结束。仍要强制退出吗？";
    public string CloseDuringOperationForceExit { get; set; } = "强制退出";

    // WorkBuddy, 2026-11-16：批次 27（P4-4）——「关于」弹窗的标题、六个字段名、
    // 三个按钮与提示。设计方案估的是 5 个词条，实际字段名与说明文字都要翻译，共 12 个。
    public string About { get; set; } = "关于";
    public string TooltipAbout { get; set; } = "查看版本、运行时与各类日志目录";
    public string AboutVersion { get; set; } = "版本";
    public string AboutRuntime { get; set; } = ".NET 运行时";
    public string AboutOperatingSystem { get; set; } = "操作系统";
    public string AboutLogDirectory { get; set; } = "运行日志目录";
    public string AboutCrashLogDirectory { get; set; } = "崩溃日志目录";
    public string AboutReportDirectory { get; set; } = "结果报告默认目录";
    public string AboutOpenLogDirectory { get; set; } = "打开日志目录";
    public string AboutClose { get; set; } = "关闭";
    public string AboutOpenFolderFailed { get; set; } = "打开日志目录失败：{0}";
    // WorkBuddy, 2026-11-16：0.8.12——Windows 首次使用自动下载安装 7-Zip 的结果提示。
    public string SevenZipAutoInstalled { get; set; } = "已自动安装 7-Zip：{0}";
    public string SevenZipAutoInstallFailed { get; set; } = "自动安装 7-Zip 失败：{0}";
    public string AboutDirectoryNote { get; set; } = "命令行可通过 --report、--log-file、--export-diagnostics 指定其它路径；此处显示的是界面默认值。";

    // Gemini 4 Neon, 2026-11-26：批次 34——界面“删除源”勾选框二次确认提示。
    public string ConfirmDeleteSourceTitle { get; set; } = "确认删除源文件";
    public string ConfirmDeleteSourceBody { get; set; } = "启用后，任务成功将永久删除源文件或原归档（不经过回收站）。确定要启用吗？";
    public string ConfirmDeleteSourceEnable { get; set; } = "启用";

    // Gemini 4 Neon, 2026-11-26：批次 36——严格解压模式与日志搜索框水印。
    public string StrictExtract { get; set; } = "严格解压";
    public string TooltipStrictExtract { get; set; } = "默认已拦截写入/路径等重大警告；开启后连同符号链接、权限、尾部数据等可忽略警告也判失败并回滚";
    public string LogSearchWatermark { get; set; } = "搜索日志（Ctrl+F）...";

    // Gemini 4 Neon, 2026-11-27：批次 38——失败项一键加载重试。
    public string LoadFailedItems { get; set; } = "加载失败项";
    public string TooltipLoadFailedItems { get; set; } = "将上一次批处理失败的条目重新载入待处理列表，方便修正问题后一键重试";
    public string RetryFailedNoData { get; set; } = "上一次批处理没有可重试的失败项";
    public string RetryFailedLoaded { get; set; } = "已载入 {0} 个失败项到待处理列表，可直接重新开始";

    // Gemini 4 Hydrogen, 2026-11-27：批次 41——重置安全偏好快捷入口与确认提示。
    public string ResetPreferences { get; set; } = "重置偏好";
    public string TooltipResetPreferences { get; set; } = "将语言、并发度及压缩/解压页常用参数恢复为默认值（不影响附件配置和窗口位置）";
    public string ConfirmResetPreferencesTitle { get; set; } = "确认重置偏好";
    public string ConfirmResetPreferencesBody { get; set; } = "确定将语言、并发度以及压缩/解压配置恢复为默认设置并清除已保存偏好吗？";
    public string PreferencesResetLog { get; set; } = "已恢复默认偏好设置并清除本地偏好文件。";

    // Gemini 4 Hydrogen, 2026-11-27：批次 42——复制等效命令行与已有文件策略悬停提示。
    public string CopyCliCommand { get; set; } = "复制 CLI";
    public string TooltipCopyCliCommand { get; set; } = "将当前页签配置生成等价命令行参数并复制到剪贴板（绝不包含自定义明文密码）";
    public string CliCommandCopiedLog { get; set; } = "已复制等价命令行到剪贴板：{0}";
    public string TooltipExistingFiles { get; set; } = "目标已存在时的处理策略：跳过、仅更新较新文件或覆盖目标已有文件";

    // Gemini 4 Hydrogen, 2026-11-27：批次 44——GUI 无副作用预检试运行与自定义密码掩码显示切换。
    public string PreflightPreview { get; set; } = "预检";
    public string TooltipPreflightPreview { get; set; } = "仅检查待处理来源、输出冲突与选项兼容性，不创建目录或写入任何文件";
    public string PreflightTitle { get; set; } = "预检结果";
    public string PreflightPassedHeader { get; set; } = "[预检通过] 未发现阻断项（未创建输出目录，未修改文件）";
    public string PreflightVolumeNotice { get; set; } = "可见分卷编号连续。预检尚未确认末卷是否存在，也未校验分卷内容。";
    public string PreflightBlockedHeader { get; set; } = "[预检发现问题] 请先处理以下拦截项或冲突再执行";
    public string PreflightNoItemsHeader { get; set; } = "[预检提示] 当前列表没有可执行条目";
    public string PreflightSummaryStats { get; set; } = "就绪={0}，跳过={1}，缺失={2}，阻断/异常={3}（当前并发={4}，硬件推荐={5}）";
    public string PreflightMissingHeader { get; set; } = "缺失条目（共 {0} 项）：";
    public string PreflightIssueHeader { get; set; } = "发现 {0} 项问题：";
    public string ShowPassword { get; set; } = "显示密码";
    public string TooltipShowCustomPassword { get; set; } = "切换自定义密码的明文显示或掩码隐藏";
    // GPT-6：工具成功与来源删除资格分开，分卷更新不交给不支持安全更新的后端。
    public string PostProcessSkippedUpdate { get; set; } = "更新成功，但仅更新较新文件可能跳过当前内容，无法确认来源已全部收入，已保留来源并禁止删除或移动。";
    public string UpdateVolumeUnsupported { get; set; } = "不支持更新已有分卷或将已有归档更新为分卷，来源和原归档已保留。请使用覆盖模式重新创建归档。";
    public string PostProcessVerificationFailed { get; set; } = "来源后处理验证未通过，来源已保留：{0}";
    public string RecoveryTitle { get; set; } = "恢复管理";
    public string RecoveryHelp { get; set; } = "查看登记、备份和隔离来源。仅恢复已验证归属的非活动任务；损坏或未登记内容保留供检查。";
    public string RecoveryScan { get; set; } = "刷新记录";
    public string RecoveryRestore { get; set; } = "恢复所选任务";
    public string RecoveryActive { get; set; } = "任务活动中";
    public string RecoveryInvalid { get; set; } = "保留待检查";
    public string RecoveryPending { get; set; } = "可尝试恢复";
    public string RecoveryNoRecords { get; set; } = "没有发现待恢复记录";
    public string RecoveryCount { get; set; } = "发现 {0} 条恢复记录";
    public string RecoveryUnregistered { get; set; } = "未登记目录，只读保留，不自动删除";
    public string RecoveryChanged { get; set; } = "记录已变化或任务活动中，请刷新后重试";
    public string RecoveryFinished { get; set; } = "恢复检查完成，请刷新确认记录与来源位置";
    public string RecoveryConfirm { get; set; } = "确认恢复任务";
    public string RecoveryConfirmBody { get; set; } = "将按事务记录恢复旧归档或归还隔离来源，恢复成功后清理本任务残留。继续？";
    public string SafetySourceChanged { get; set; } = "来源内容、时间或属性发生变化，已保留来源。";
    public string SafetyOutputChanged { get; set; } = "无法证明全部提取内容仍在最终输出中，已保留归档。";
    public string SafetyUnsupportedStream { get; set; } = "来源含当前格式流程未支持的备用数据流，已保留来源。";
    public string RecoveryCompleted { get; set; } = "所选任务恢复完成。";
    public string RecoveryBlocked { get; set; } = "恢复尚未完成，记录和剩余副本已保留，请检查详情。";
    public string PreserveFullData { get; set; } = "保留扩展数据与访问权限";
    public string FullDataLimit { get; set; } = "Windows仅WIM（数据流、所有者/组、访问权限），Linux仅TAR（权限、所有者、扩展属性）；不含Windows审计权限、链接关系及创建/访问时间。不支持密码、更新、分卷或附件。解压成员须为全新路径；校验失败保留来源。";
    public string FullDataVerificationFailed { get; set; } = "归档未通过扩展数据与访问权限往返校验，来源和旧包已保留。";
    public string FullDataNewTargets { get; set; } = "完整数据恢复要求目标成员路径不存在，请选择新的输出目录。";
}
