using System.Collections.Generic;
using System.IO.Compression;
// GLM-5.3, 2026-11-04：批次 8——System.IO.Compression.CompressionLevel 与项目自有
// Core.Interfaces.CompressionLevel 重名，用别名把既有引用钉回项目枚举（语义零变化）。
using CompressionLevel = BatchCompress.Avalonia.Core.Interfaces.CompressionLevel;
using System.Text;
using System.Text.RegularExpressions;
using BatchCompress.Avalonia.Core.Interfaces;
using BatchCompress.Avalonia.Core.Models;
using BatchCompress.Avalonia.Core.Services;
using BatchCompress.Avalonia.Localization;

// GPT-5, 2026-08-05：用于命令构建、进程取消和路径回退的轻量可执行回归测试。
// 不依赖 UI，因此可在 macOS、Windows 和 Linux 一致运行。
internal static partial class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args is ["--exercise-extraction-interruption", var fixture, var phase])
            return InterruptExtractionFixture(fixture, phase);
        if (args is ["--exercise-data-directory", var dataFixture, var dataScenario])
            return await ExerciseDataDirectory(dataFixture, dataScenario);
        if (args is ["--boundary-write-unrelated", var unrelatedPath])
        {
            File.WriteAllText(unrelatedPath, "另一个进程创建的无关文件");
            return 0;
        }
        if (args is ["--boundary-compression-crash", var compressionFixture, var compressionPhase])
            return BoundaryCompressionCrash(compressionFixture, compressionPhase);
        if (args is ["--boundary-compression-kill-wait", var killFixture, var killReady])
            return BoundaryCompressionKillWait(killFixture, killReady);
        if (args is ["--exercise-protected-restore", var restoreFixture, var restorePhase])
            return ExerciseProtectedRestore(restoreFixture, restorePhase);
        if (args is ["--exercise-workspace-crash", var workspaceFixture, var workspaceKind])
            return ExerciseWorkspaceCrash(workspaceFixture, workspaceKind);
        if (args is ["--workspace-lease-race-worker", var registration, var ready, var startSignal, var winnerSignal, var finishSignal])
            return ExerciseWorkspaceLeaseRaceWorker(registration, ready, startSignal, winnerSignal, finishSignal);
        if (args is ["--workspace-lease-sweep-worker", var registry, var readySweep, var startSweep, var resultSweep])
            return ExerciseWorkspaceLeaseSweepWorker(registry, readySweep, startSweep, resultSweep);

        var tests = new (string Name, Func<Task> Run)[]
        {
            ("格式参数", TestFormatArguments),
            ("格式能力目录", TestFormatCatalog),
            ("密码与失败返回码", TestPasswordAndFailureExitCodes),
            ("密码命名与 RAR 仅存储", TestPasswordNamingAndStoreOnlyExtensions),
            ("取消传播", TestCancellation),
            ("异步输出与参数边界", TestProcessOutputAndArgumentBoundaries),
            ("完整命令日志参数", TestCommandLogArguments),
            ("当前来源路径进度", TestCurrentSourcePathProgress),
            ("空保存路径回退", TestOutputPathFallback),
            ("恢复记录与旧密码", TestRecoveryRecordAndLegacyPasswords),
            ("跨平台系统元数据过滤", TestSystemMetadataFiltering),
            ("7z 压缩与解压参数", TestSevenZipArguments),
            ("7z 返回码与格式路由", TestSevenZipExitCodesAndRouting),
            ("压缩格式别名规范化", TestCanonicalCompressionFormat),
            ("统一归档分卷解析", TestArchiveVolumeResolver),
            ("旧式分卷识别", TestOldStyleVolumeResolution),
            ("压缩循环表征", TestCompressionLoopCharacterization),
            ("解压循环表征", TestDecompressionLoopCharacterization),
            ("取消传播表征", TestCancellationPropagation),
            ("Update模式透传", TestUpdateModePassthrough),
            ("CurrentFile刷新基线", TestCurrentFileBaseline),
            ("来源收集表征", TestSourceCollectionCharacterization),
            ("路径规范化与尾部斜杠", TestPathNormalization),
            ("统一来源收集", TestUnifiedSourceCollection),
            ("大小写歧义跳过", TestCaseAmbiguitySkip),
            ("分卷完整性与解压统计", TestVolumeValidationAndProgress),
            ("解压失败残留回滚", TestFailedExtractionRollback),
            ("压缩分卷大小统计", TestCompressedVolumeSizeProgress),
            ("解压目录扫描与首卷去重", TestArchiveFolderScanning),
            ("附件根目录与空目录", TestAttachmentRootInputs),
            ("跳过已有归档统计", TestExistingSkipProgress),
            ("后处理冲突保留源和目标", TestPostProcessConflict),
            ("官方 7zz 真实压缩解压", TestOfficialSevenZipSmoke),
            ("完整命令行解析", TestCommandLineParsing),
            ("Windows命令行控制台启动判定", TestWindowsConsoleBootstrapClassification),
            ("命令行错误校验", TestCommandLineValidation),
            ("CLI语言参数", TestCliLanguageOptions),
            ("CLI语言默认GUI启动", TestCliLanguageDefaultGui),
            ("CLI输出格式参数", TestCliOutputFormatOptions),
            ("CLI错误文案本地化", TestCliErrorLocalization),
            // WorkBuddy, 2026-11-15：批次 18（P4-2）——硬件感知并发推荐。
            ("硬件感知并发推荐", TestConcurrencyAdvisor),
            ("自动并发参数解析", TestAutoConcurrencyArgument),
            // WorkBuddy, 2026-11-15：批次 19（P4-1）——归档坏块提前终止。
            ("归档致命输出解析", TestFatalOutputParsing),
            // WorkBuddy, 2026-11-15：批次 20（P4-3）——逐项结果报告。
            ("批处理结果报告服务", TestBatchReportService),
            // WorkBuddy, 2026-11-16：批次 21（P0）——崩溃兜底日志。
            ("崩溃兜底日志", TestCrashLogService),
            // WorkBuddy, 2026-11-16：批次 22（P1）——界面日志有界缓冲。
            ("界面日志缓冲", TestLogBuffer),
            // WorkBuddy, 2026-11-16：批次 24（P2）——本地化资源一致性。
            ("本地化资源一致性", TestLocalizationResources),
            // WorkBuddy, 2026-11-16：批次 25（P2）——窗口状态持久化。
            ("窗口状态持久化", TestWindowStateService),
            ("日志权限与轮转", TestLogFilePermissionsAndRotation),
            ("日志多代轮转", TestLogMultiGenerationRotation),
            ("日志旧代Gzip压缩", TestLogGzipCompressionRotation),
            ("日志压缩异常降级兜底", TestLogGzipDegradedFallback),
            ("日志自定义保留期清理", TestLogCustomRetentionPolicy),
            ("CLI日志保留天数参数", TestCliLogRetentionOption),
            ("密码读取错误多语言与标准输入", TestPasswordReadErrorLocalization),
            ("附件联系方式配置外置", TestEnclosureConfigService),
            ("附件配置多语言与词条完整性", TestEnclosureLocalizationAndTokens),
            ("并发批量执行", TestConcurrentBatchExecution),
            ("并发取消与大小上限", TestConcurrentCancellationAndLimit),
            ("Unicode路径与并发度矩阵", TestUnicodePathAndConcurrencyMatrix),
            ("NDJSON结构化输出", TestNdjsonOutputWriter),
            ("NDJSON端到端", TestNdjsonEndToEnd),
            ("TXT 清单与密码本诊断", TestTextFileImportModes),
            ("本地化窗口标题", TestLocalizedWindowTitles),
            ("英文与德语资源不含中文", TestLocalizedTextHasNoChinese),
            ("服务消息跟随界面语言", TestServiceMessagesFollowLanguage),
            ("界面本地化资源扫描", TestLocalizedUiResources),
            ("CLI帮助文本折行与宽度计算", TestCliHelpTextWrapping),
            ("无界面进度单行格式化", TestHeadlessProgressFormatting),
            ("压缩失败残留回滚", TestFailedCompressionRollback),
            // WorkBuddy, 2026-11-17：0.8.15——覆盖失败恢复旧归档。
            ("覆盖失败保留旧归档", TestOverwriteFailureKeepsExistingArchive),
            ("压缩取消残留回滚", TestCancelledCompressionRollback),
            ("解压取消残留回滚", TestCancelledExtractionRollback),
            ("五语言CLI帮助选项完整性", TestAllHelpTextsContainAllOptions),
            ("RAR解压7zz回退与ARM64诊断", TestRarExtractionFallbackToSevenZip),
            ("NDJSON契约模式验证", TestNdjsonSchemaValidation),
            ("分卷与子进度输出解析", TestArchiveSubProgressParser),
            ("CLI诊断包导出参数", TestCliDiagnosticsOption),
            ("安全诊断日志脱敏导出", TestDiagnosticsExportRedaction),
            ("进程输出流式回调", TestArchiveProcessRunnerStreaming),
            ("管线子进度实时流式上报", TestPipelineSubProgressStreaming),
            // WorkBuddy, 2026-11-16：审查修复的三组回归测试。
            ("报告本地化与CSV公式防护", TestReviewReportLocalizationAndSafety),
            ("崩溃日志强制写入与抑制补记", TestReviewCrashLogForceAndSuppression),
            ("日志缓冲中间空行保留", TestReviewLogBufferBlankLines),
            // WorkBuddy, 2026-11-16：批次 27（P4-4）——「关于」弹窗与诊断导出路径口径。
            ("关于弹窗环境与路径口径", TestAboutInfoAndPaths),
            ("诊断包收集界面日志与崩溃日志", TestDiagnosticsCollectsCrashAndGuiLogs),
            ("关于弹窗五语言词条", TestAboutLocalizationKeys),
            ("关于弹窗入口接线", TestAboutWindowWiring),
            // WorkBuddy, 2026-11-16：复查发现项——诊断包崩溃日志配额与等号形式密码脱敏。
            ("诊断包保留崩溃日志不被常规日志挤掉", TestDiagnosticsKeepsCrashLogsWhenRegularLogsAreMany),
            ("诊断包脱敏等号与冒号形式的密码", TestDiagnosticsRedactsPasswordAssignmentForms),
            // WorkBuddy, 2026-11-16：0.8.12——统一默认参数、真实关机、Windows 自动安装 7-Zip。
            ("命令行与界面默认参数统一", TestUnifiedArchiveDefaults),
            ("命令行关机命令跨平台构造", TestSystemPowerCommands),
            ("7-Zip 官方发布接口解析", TestSevenZipReleaseJsonParsing),
            ("7-Zip 官方下载页解析", TestSevenZipDownloadPageParsing),
            ("7-Zip 安装布局与校验和", TestSevenZipInstallLayoutAndChecksum),
            // WorkBuddy, 2026-11-16：0.8.13——诊断包含空格密码的引号边界脱敏。
            ("诊断包脱敏引号包住整个参数的密码", TestDiagnosticsRedactsQuotedWholeArgumentPasswords),
            ("诊断包脱敏不误伤普通路径", TestDiagnosticsRedactionLeavesOrdinaryPathsAlone),
            // WorkBuddy, 2026-11-16：0.8.13——显式 --lang 必须保留到界面初始化。
            ("命令行显式语言标记", TestExplicitLanguageFlagSurvivesToGui),
            // WorkBuddy, 2026-11-16：0.8.13——串行进度快照不可被后续条目改写。
            ("串行进度快照不被后续条目改写", TestSequentialProgressSnapshotsAreImmutable),
            // WorkBuddy, 2026-11-16：0.8.13——页签显隐派生逻辑。
            ("页签按钮显隐派生逻辑", TestTabVisibilityDerivation),
            ("界面生命周期释放接线", TestUiLifecycleWiring),
            // WorkBuddy, 2026-11-17：0.8.15——关窗等待操作完成的信号。
            ("操作完成信号", TestOperationCompletionSignal),
            // WorkBuddy, 2026-11-17：0.8.15——目录大小排除符号链接环路。
            ("目录大小排除符号链接", TestDirectorySizeSkipsSymlinkLoops),
            // WorkBuddy, 2026-11-17：0.8.16——安全边界。
            ("共享密码脱敏规则", TestCredentialRedactorSharedRules),
            ("报告与 NDJSON 脱敏", TestReportAndNdjsonRedactQuotedCredentials),
            ("7-Zip 不信任当前目录", TestSevenZipDoesNotTrustCurrentDirectory),
            // WorkBuddy, 2026-11-17：0.8.17——TXT 诊断条目与覆盖备份恢复。
            ("CLI TXT 诊断条目", TestCliTextFileDiagnosticsMerge),
            ("覆盖备份启动恢复", TestOutputBackupRecovery),
            ("批次压缩预检保护", TestBatchPreflightSafety),
            ("并发预处理进度快照", TestConcurrentPreparationProgressSnapshots),
            // Claude Opus 5.5, 2026-11-20：0.8.20——归档返回警告时保留来源。
            ("归档警告不删除来源", TestArchiveWarningKeepsSources),
            // Gemini 4 Neon, 2026-11-26：0.8.23——数据安全加固（解压快照大小写、删除源二次确认）。
            ("解压失败回滚大小写保护", TestFailedExtractionRollbackCaseSensitivity),
            ("界面删除源二次确认", TestDeleteSourceConfirmation),
            // Gemini 4 Neon, 2026-11-26：0.8.24——异步引擎校验与 ArchiveResult 不可变化。
            ("异步引擎可用性校验", TestAsyncEngineAvailability),
            ("ArchiveResult不可变性与警告策略", TestArchiveResultImmutability),
            // Gemini 4 Neon, 2026-11-26：0.8.25——严格解压模式与界面日志搜索过滤。
            ("严格解压策略与CLI解析", TestStrictExtractPolicyAndCli),
            ("界面日志实时搜索过滤", TestLogSearchFilter),
            // Gemini 4 Neon, 2026-11-27：0.8.26——解压返回码 1 智能分级判定。
            ("解压警告智能分级判定", TestExtractionWarningClassificationAndPipeline),
            // Gemini 4 Neon, 2026-11-27：0.8.27——失败项一键加载重试列表。
            ("失败项一键重试列表", TestFailedItemRetryList),
            // Gemini 4 Neon, 2026-11-27：0.8.28——按卷检测大小写敏感能力。
            ("按卷检测大小写敏感能力", TestVolumeCaseSensitivityDetection),
            // Gemini 4 Neon, 2026-11-27：0.8.29——安全 GUI 用户偏好持久化。
            ("用户偏好安全持久化", TestUserPreferencesService),
            // Gemini 4 Hydrogen, 2026-11-27：0.8.31——等价命令行生成器与脱敏校验。
            ("等价命令行生成与脱敏", TestCliCommandBuilder),
            // Gemini 4 Hydrogen, 2026-11-27：0.8.32——全仓路径比较按卷大小写敏感一致性。
            ("全仓路径比较按卷一致性", TestCrossVolumePathIdentityConsistency),
            // Gemini 4 Hydrogen, 2026-11-27：0.8.34——GUI 预检试运行与自定义密码掩码保护。
            ("界面预检与密码掩码保护", TestGuiPreflightServiceAndPasswordMasking),
            // Gemini 4 Hydrogen, 2026-11-27：0.8.36——核心分层隔离、通配符编译治理与代码规模守护。
            ("核心UI隔离与工程结构守护", TestCoreIsolationAndProjectHygiene),
            // Gemini 4 Hydrogen, 2026-11-27：0.8.37——CLI 解压试运行分卷预检一致性。
            ("CLI解压试运行分卷预检", TestExtractDryRunPreflightValidation),
            // 批次 48（0.8.38）——NDJSON start 阶段脱敏与 JSON/Quiet 模式 stdout 零污染。
            ("JSON与静默模式stdout零污染", TestStdoutZeroPollutionInJsonAndQuietModes),
            // 批次 49（0.8.39）——GUI 防抖协调、异步输出大小统计与 macOS 状态栏管道联动守护。
            ("刷新防抖与macOS状态栏联动", TestRefreshDebounceAndStatusBarWiring),
            // 批次 50（0.8.40）——进程有界头尾输出缓冲（无损流式回调/坏块探测）与 Linux ARM64 打包校验。
            ("进程有界输出与LinuxARM64打包", TestArchiveProcessRunnerBoundedOutputAndLinuxArm64Script),
            ("并发解压事务隔离与来源身份", TestConcurrentExtractionTransactionsAndIdentity),
            ("覆盖解压原内容与提交回滚", TestExtractionPreservesOverwrittenContentAndCommitRollback),
            ("解压提交既有文件策略", TestExtractionCommitExistingFilePolicies),
            ("覆盖归档中断事务恢复", TestInterruptedArchiveReplacementRecovery),
            ("外部强制终止后归档事务恢复", TestCompressionOutputExternalKillRecovery),
            ("本机归档事务真实往返", TestNativeArchiveTransactions),
            ("解压提交中断后的磁盘恢复", TestInterruptedExtractionRecovery),
            ("Windows RAR 探测不启动图形程序", TestRarConsoleOnlyDiscovery),
            ("解压提交保护批次源归档和分卷", TestProtectedArchiveInputs),
            ("目录属性与恢复登记容错", TestExtractionMetadataAndRegistrationFaults),
            ("提交锁等待不阻塞调用及可取消", TestExtractionCommitReturnsBeforeLockAcquired),
            ("7-Zip并发校验与官方备用地址", TestSevenZipConcurrentAvailabilityAndMirror),
            ("压缩全批次来源与输出卷组保护", TestCompressionOutputGroupProtection),
            ("父子来源删除移动预检", TestOverlappingCompressionPostProcess),
            ("压缩预检与界面预览一致性", TestCompressionPreflightPreviewConsistency),
            ("更新归档私有副本事务保护", TestCompressionUpdateTransactionSafety),
            ("Linux干净用户数据目录初始化", TestCleanLinuxDataDirectory),
            ("活动日志共享读取与诊断导出", TestDiagnosticsReadsActiveLog),
            ("压缩更新发布中断后重启恢复", TestCompressionUpdateRestartRecovery),
            ("更新成功后仍保护未验证来源", TestUpdateRetainsUnverifiedSources),
            ("压缩清理只拥有私有工作区", TestCompressionCleanupOwnsOnlyWorkspace),
            ("最终取消阻止关机", TestFinalCancellationBlocksShutdown),
            ("压缩卷组切换与更新限制", TestCompressionVolumeChangesAndLimits),
            ("压缩恢复范围与进程中断", TestCompressionRecoveryScopeAndCrash),
            ("分卷预检提示范围与命令行输出", TestVolumePreflightNotice),
            ("真实分卷截断等长损坏缺卷及取消保留来源与旧输出", TestTruncatedRealVolumeKeepsSourcesAndOutput),
            ("预检索引性能与及时取消", TestPreflightIndexesAndCancellation),
            ("预检索引保留原有碰撞规则", TestPreflightIndexPreservesCollisionRules),
            ("直读来源并保护修改及丢失产物", TestDirectInputPostProcessing),
            ("命令结果取消保留来源", TestCommandOutputCancellationKeepsSources),
            ("后处理每目标取消检查", TestPostProcessChecksEachTargetCancellation),
            ("原子归档恢复中断重试", TestAtomicCompressionRestoreRetry),
            ("已登记工作区崩溃回收", TestRegisteredWorkspaceCrashRecovery),
            ("更新归档逐成员验证后处理", TestVerifiedUpdatePostProcessing),
            ("恢复管理范围与活动保护", TestRecoveryManagementSafety),
            ("工作区空租约清理与接管保护", TestWorkspaceLeaseCleanup),
            ("后台空租约扫描与单次任务", TestWorkspaceLeaseBackgroundSweep),
            ("并发首次请求共享唯一后台清理任务", TestWorkspaceLeaseSweepSingleFlight),
            ("跨进程同时争抢工作区租约", TestWorkspaceLeaseCrossProcessContention),
            ("跨进程并发扫描只回收无主空租约", TestWorkspaceLeaseConcurrentSweepProcesses),
            ("旧版来源恢复登记只读保留", TestLegacyWorkspaceProtection),
            ("解压后处理逐成员发布证明", TestExtractionPostProcessContentProof),
            ("解压后来源替换与输出变化保护", TestExtractionPostProcessChangedPaths),
            ("来源时间属性与备用数据流保护", TestSourceMetadataAndAlternateStreams),
            ("恢复记录变化完整校验与结果状态", TestRecoverySelectionAndValidation),
            ("解压目录分卷及并发后处理", TestExtractionDirectoryVolumesAndConcurrency),
            ("恢复复制取消后完整重试", TestRecoveryCopyCancellationRetry),
            ("直接删除中途取消保留剩余成员与归档", TestDirectDeleteCancellation),
            ("直接解压原始分卷与失败保留来源", TestDirectArchiveInputs),
            ("分卷移动取消回移与删除取消无额外警告", TestDirectVolumeInterruption),
            ("直接删除失败只报告实际出错路径", TestDirectDeleteFailure),
            ("权限清单只读输入和成员严格匹配", TestDirectWimManifest),
            ("目录及子项逐个核对后关闭文件", TestDirectHandles),
            ("SHA-256复用缓冲且保持取消语义", TestPooledContentHash),
            ("只读工作区与链接清理边界", TestPrivateWorkspaceCleanupBoundaries),
            ("完整数据流权限与扩展属性往返", TestFullDataRoundTrip),
            ("扩展数据收入证明拒绝额外成员", TestFullDataProofRejectsUnexpectedMembers),
            ("Linux只读文件和目录扩展属性往返与冲突清理", TestLinuxReadonlyMetadata),
            ("Linux只读目录提交取消与中断恢复", TestLinuxReadonlyRollback),
            ("完整数据格式边界与来源清单", TestFullDataFormatAndManifest),
            ("完整数据目标冲突及元数据变化保护", TestFullDataConflictAndChangedMetadata),
            ("阶段日志当前进程边界采样", TestPhaseMeasurementBoundaries),
            ("扩展数据提交竞态与TAR成员边界", TestFullDataCommitAndTarBoundaries),
            ("GNU PAX多行二进制元数据与畸形归档边界", TestPaxMetadataAndMalformedHeaders)
        };

        // GPT-6：定点复现时按名称筛选；无匹配必须失败，默认仍完整运行。
        if (args is ["--filter", var filter])
        {
            tests = tests.Where(test => test.Name.Contains(filter, StringComparison.Ordinal)).ToArray();
            if (tests.Length == 0) { Console.Error.WriteLine("未匹配任何测试：" + filter); return 2; }
        }

        // GLM-5.3, 2026-11-03：跑完全部测试后统一输出失败汇总，CI 中一次可见所有失败项；
        // 有任一失败仍返回 1，保持非零退出状态的自动化约定。
        var failures = new List<string>();
        var skipped = new List<string>();
        var passed = 0;
        foreach (var test in tests)
        {
            try
            {
                await test.Run();
                passed++;
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (TestSkippedException ex)
            {
                skipped.Add(test.Name);
                Console.WriteLine($"SKIP {test.Name}: {ex.Message}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {test.Name}: {ex.Message}");
                failures.Add(test.Name);
            }
        }

        Console.WriteLine($"测试汇总：共 {tests.Length} 项，通过 {passed} 项，跳过 {skipped.Count} 项，失败 {failures.Count} 项；另有 {SkippedChecks.Count} 处环境检查跳过。");
        if (failures.Count > 0)
        {
            Console.Error.WriteLine();
            Console.Error.WriteLine($"共 {tests.Length} 项测试，失败 {failures.Count} 项：");
            foreach (var failure in failures)
            {
                Console.Error.WriteLine($"  - {failure}");
            }
            return 1;
        }

        Console.WriteLine("所有已执行测试通过。");
        return 0;
    }


    private sealed class TestArchiveEngine : IArchiveEngine
    {
        public Task<ArchiveResult> CompressAsync(string input, string output, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            if (Path.IsPathFullyQualified(output)) File.WriteAllText(output, "测试归档结果");
            return Task.FromResult(new ArchiveResult { Success = true });
        }

        public Task<ArchiveResult> ExtractAsync(string archivePath, string outputDir, ArchiveOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ArchiveResult { Success = true });

        public bool IsAvailable() => true;
    }

    private sealed class TestSystemIntegration : ISystemIntegration
    {
        public Task OpenFolderAsync(string path) => Task.CompletedTask;
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardTextAsync(string text) => Task.CompletedTask;
        public void ShowNotification(string title, string message) { }
        public Task ShutdownAsync() => Task.CompletedTask;
        public Task CancelShutdownAsync() => Task.CompletedTask;
    }

    // 可配置延迟（保证初始槽位全部启动）与真实输出（驱动大小上限统计）。
    private sealed class ConcurrentTrackingEngine : IArchiveEngine
    {
        private readonly object _inputsLock = new();
        private int _inFlight;
        private int _peakInFlight;

        public List<string> CompressionInputs { get; } = [];
        public List<string> ExtractionInputs { get; } = [];
        // GLM-5.3, 2026-11-04：批次 8——80ms 在系统高负载（如构建余波）下偶发不足以让
        // 全部初始槽位任务进入引擎，导致 PeakInFlight 断言抖动；加宽到 400ms 提高调度容忍。
        public int DelayMilliseconds { get; set; } = 400;
        public bool WriteRealOutput { get; set; }
        public int PeakInFlight => _peakInFlight;

        public bool IsAvailable() => true;

        public async Task<ArchiveResult> CompressAsync(
            string input, string output, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            lock (_inputsLock)
            {
                CompressionInputs.Add(Path.GetFileName(input));
            }
            TrackEntered();
            try
            {
                await Task.Delay(DelayMilliseconds, cancellationToken);
                if (WriteRealOutput)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
                    File.WriteAllBytes(output, new byte[1024 * 1024]);
                }
                else File.WriteAllBytes(output, []);

                return new ArchiveResult { Success = true };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public async Task<ArchiveResult> ExtractAsync(
            string archivePath, string outputDir, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            lock (_inputsLock)
            {
                ExtractionInputs.Add(Path.GetFileName(archivePath));
            }
            TrackEntered();
            try
            {
                await Task.Delay(DelayMilliseconds, cancellationToken);
                return new ArchiveResult { Success = true };
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        private void TrackEntered()
        {
            var current = Interlocked.Increment(ref _inFlight);
            while (true)
            {
                var peak = _peakInFlight;
                if (current <= peak)
                {
                    return;
                }

                if (Interlocked.CompareExchange(ref _peakInFlight, current, peak) == peak)
                {
                    return;
                }
            }
        }
    }


    private static ArchiveOptions CreateOptions() => new()
    {
        ArchiveFormat = "rar",
        ExistingFileMode = ExistingFileMode.Overwrite,
        CompressionLevel = CompressionLevel.Normal
    };

    private sealed class SnapshotProgress(List<OperationProgressInfo> snapshots) : IProgress<OperationProgressInfo>
    {
        private readonly object _lock = new();
        public void Report(OperationProgressInfo value)
        {
            lock (_lock)
            {
                snapshots.Add(value);
            }
        }
    }

    // 保留原始引用，模拟 Progress<T> 在 UI 同步上下文中延迟派发回调。
    private sealed class DeferredProgress : IProgress<OperationProgressInfo>
    {
        public List<OperationProgressInfo> Reports { get; } = [];

        public void Report(OperationProgressInfo value)
        {
            lock (Reports)
            {
                Reports.Add(value);
            }
        }
    }

    // GLM-5.3, 2026-11-04：批次 3——NDJSON 端到端测试用。服务层循环复用同一个可变进度对象，
    // 直接存引用会让所有快照指向最终状态；在报告时克隆字段才能按原始顺序回放事件流。
    private sealed class CloningProgress(List<OperationProgressInfo> snapshots) : IProgress<OperationProgressInfo>
    {
        public void Report(OperationProgressInfo value) => snapshots.Add(Clone(value));

        private static OperationProgressInfo Clone(OperationProgressInfo source) => new()
        {
            CurrentFile = source.CurrentFile,
            CurrentSourcePath = source.CurrentSourcePath,
            SuccessCount = source.SuccessCount,
            FailCount = source.FailCount,
            PostProcessFailCount = source.PostProcessFailCount,
            IgnoreCount = source.IgnoreCount,
            NonExistCount = source.NonExistCount,
            IncompleteVolumeCount = source.IncompleteVolumeCount,
            AmbiguousArchiveCount = source.AmbiguousArchiveCount,
            ProcessedSizeGB = source.ProcessedSizeGB,
            Message = source.Message,
            IsError = source.IsError,
            IsCommandOutput = source.IsCommandOutput,
            StartTime = source.StartTime,
            Elapsed = source.Elapsed,
            SubProgressPercent = source.SubProgressPercent
        };
    }

    private static (string Executable, IReadOnlyList<string> Arguments) GetSleepCommand()
    {
        return OperatingSystem.IsWindows()
            ? ("cmd.exe", ["/c", "ping -n 30 127.0.0.1 >nul"])
            : ("/bin/sh", ["-c", "sleep 30"]);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"期望 {expected}，实际 {actual}");
        }
    }

    private static void AssertContains(IReadOnlyList<string> values, string expected)
    {
        Assert(values.Contains(expected), $"参数列表缺少 {expected}");
    }

    private static void AssertNotContains(IReadOnlyList<string> values, string unexpected)
    {
        Assert(!values.Contains(unexpected), $"参数列表不应包含 {unexpected}");
    }

    private static void AssertThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"应抛出 {typeof(TException).Name}");
    }

    private static async Task AssertThrowsAsync<TException>(Task task) where TException : Exception
    {
        try
        {
            await task;
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"应抛出 {typeof(TException).Name}");
    }

    private static void AssertCommandLineFails(string[] arguments, string expectedErrorPart)
    {
        var outcome = BatchCompress.Avalonia.CommandLineHandler.ParseArguments(arguments);
        Assert(!outcome.Success, "无效命令行必须解析失败");
        Assert(
            outcome.Errors.Any(error => error.Contains(expectedErrorPart, StringComparison.OrdinalIgnoreCase)),
            $"错误信息必须包含 {expectedErrorPart}，实际: {string.Join(" | ", outcome.Errors)}");
    }

    private sealed class RecordingArchiveEngine : IArchiveEngine
    {
        public int CompressionCalls { get; private set; }
        public int ExtractionCalls { get; private set; }
        public ArchiveOptions? LastOptions { get; private set; }
        public string? LastCompressionOutput { get; private set; }

        public bool IsAvailable() => true;

        public Task<ArchiveResult> CompressAsync(
            string input,
            string output,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            CompressionCalls++;
            LastOptions = options;
            LastCompressionOutput = output;
            if (Path.IsPathFullyQualified(output)) File.WriteAllText(output, "测试归档结果");
            return Task.FromResult(new ArchiveResult { Success = true });
        }

        public Task<ArchiveResult> ExtractAsync(
            string archivePath,
            string outputDir,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            ExtractionCalls++;
            return Task.FromResult(new ArchiveResult { Success = true });
        }
    }

    // GLM-5.3, 2026-11-03：批次 2 表征测试用。可按输入名编排成功/失败、真实写出输出文件，
    // 并记录每次调用的输入与选项，用于锁定批处理循环的现有行为。
    private sealed class ScriptedArchiveEngine : IArchiveEngine
    {
        private readonly Func<string, bool>? _shouldFail;
        public List<string> CompressionInputs { get; } = [];
        public List<string> ExtractionInputs { get; } = [];
        public List<ArchiveOptions> CompressionOptions { get; } = [];
        public List<ArchiveOptions> ExtractionOptions { get; } = [];
        public List<string> ExtractionOutputDirs { get; } = [];
        public bool WriteRealOutput { get; set; }
        public int OutputBytesPerFile { get; set; } = 1024 * 1024;
        // GLM-5.3, 2026-11-04：取消传播表征测试用——引擎收到调用即抛取消异常，
        // 驱动服务层 finally 清理附件暂存目录并向上传播 OperationCanceledException。
        public bool ThrowCancellationOnCompress { get; set; }
        // 引擎执行中取消：延迟指定毫秒后抛取消异常，配合外部 CancelAfter 模拟用户中途取消。
        public int CancelAfterMilliseconds { get; set; }
        public Action? CompressionStarted { get; set; }

        public ScriptedArchiveEngine(Func<string, bool>? shouldFail = null) => _shouldFail = shouldFail;

        public bool IsAvailable() => true;

        public async Task<ArchiveResult> CompressAsync(
            string input, string output, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            CompressionInputs.Add(Path.GetFileName(input));
            CompressionOptions.Add(options);
            CompressionStarted?.Invoke();
            if (CancelAfterMilliseconds > 0)
            {
                await Task.Delay(CancelAfterMilliseconds, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new ArchiveResult { Success = false, ErrorMessage = "不应到达：延迟后应已取消" };
            }

            if (ThrowCancellationOnCompress)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new InvalidOperationException("ThrowCancellationOnCompress 需要已取消的令牌");
            }
            if (_shouldFail?.Invoke(input) == true)
            {
                return new ArchiveResult { Success = false, ErrorMessage = "scripted failure" };
            }

            if (WriteRealOutput)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
                File.WriteAllBytes(output, new byte[OutputBytesPerFile]);
            }
            else File.WriteAllBytes(output, []);

            return new ArchiveResult { Success = true };
        }

        public Task<ArchiveResult> ExtractAsync(
            string archivePath, string outputDir, ArchiveOptions options, CancellationToken cancellationToken = default)
        {
            ExtractionInputs.Add(Path.GetFileName(archivePath));
            ExtractionOptions.Add(options);
            ExtractionOutputDirs.Add(outputDir);
            if (_shouldFail?.Invoke(archivePath) == true)
            {
                return Task.FromResult(new ArchiveResult { Success = false, ErrorMessage = "scripted failure" });
            }

            if (WriteRealOutput) File.WriteAllText(Path.Combine(outputDir, "payload.txt"), "测试提取内容");
            return Task.FromResult(new ArchiveResult { Success = true });
        }
    }

    // GLM-5.3, 2026-11-03：记录关机等系统集成调用次数，用于锁定关机时机行为。
    private sealed class RecordingSystemIntegration : ISystemIntegration
    {
        public int ShutdownCalls { get; private set; }
        public int CancelShutdownCalls { get; private set; }

        public Task OpenFolderAsync(string path) => Task.CompletedTask;
        public Task<string?> ReadClipboardTextAsync() => Task.FromResult<string?>(null);
        public Task WriteClipboardTextAsync(string text) => Task.CompletedTask;
        public void ShowNotification(string title, string message) { }
        public Task ShutdownAsync()
        {
            ShutdownCalls++;
            return Task.CompletedTask;
        }

        public Task CancelShutdownAsync()
        {
            CancelShutdownCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class CommandReportingArchiveEngine : IArchiveEngine
    {
        public bool IsAvailable() => true;

        public Task<ArchiveResult> CompressAsync(
            string input,
            string output,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            File.WriteAllText(output, "测试命令日志归档");
            return Task.FromResult(new ArchiveResult
            {
                Success = true,
                CommandLine = $"rar a -psecret password \"{output}\" \"{input}\""
            });
        }

        public Task<ArchiveResult> ExtractAsync(
            string archivePath,
            string outputDir,
            ArchiveOptions options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ArchiveResult { Success = true });
    }

    private sealed class VolumeWritingArchiveEngine : IArchiveEngine
    {
        public bool IsAvailable() => true;

        public Task<ArchiveResult> CompressAsync(
            string input,
            string output,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output + ".001", new byte[1024]);
            File.WriteAllBytes(output + ".002", new byte[2048]);
            return Task.FromResult(new ArchiveResult { Success = true });
        }

        public Task<ArchiveResult> ExtractAsync(
            string archivePath,
            string outputDir,
            ArchiveOptions options,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ArchiveResult { Success = true });
    }



    private sealed class PartialFailureArchiveEngine : IArchiveEngine
    {
        public bool IsAvailable() => true;

        public Task<ArchiveResult> CompressAsync(
            string input,
            string output,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "incomplete archive");
            File.WriteAllText(output + ".001", "incomplete volume 1");
            File.WriteAllText(output + ".002", "incomplete volume 2");
            return Task.FromResult(new ArchiveResult { Success = false, ErrorMessage = "disk full" });
        }

        public Task<ArchiveResult> ExtractAsync(
            string archivePath,
            string outputDir,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.Combine(outputDir, "partial"));
            File.WriteAllText(Path.Combine(outputDir, "partial.bin"), "incomplete");
            File.WriteAllText(Path.Combine(outputDir, "partial", "nested.bin"), "incomplete");
            return Task.FromResult(new ArchiveResult { Success = false, ErrorMessage = "missing volume" });
        }

        public void Reset()
        {
        }
    }

    private sealed class CancellingFailureArchiveEngine : IArchiveEngine
    {
        public bool IsAvailable() => true;

        public async Task<ArchiveResult> CompressAsync(
            string input,
            string output,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllText(output, "partial in-flight");
            File.WriteAllText(output + ".001", "partial in-flight 001");
            await Task.Delay(500, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new ArchiveResult { Success = true };
        }

        public async Task<ArchiveResult> ExtractAsync(
            string archivePath,
            string outputDir,
            ArchiveOptions options,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.Combine(outputDir, "partial-cancel"));
            File.WriteAllText(Path.Combine(outputDir, "partial-cancel.bin"), "incomplete cancel");
            await Task.Delay(500, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new ArchiveResult { Success = true };
        }
    }
}
