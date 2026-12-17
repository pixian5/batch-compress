# 性能探针

只处理新建临时夹具，默认只允许Windows x64。Linux仅在已授权服务器执行，并加上显式参数。禁止WSL、ARM64和macOS测试。

Windows（使用项目隔离SDK，未安装时先遵循项目环境规则准备）：

~~~powershell
.artifacts/dotnet-11/dotnet.exe run --project scripts/performance/PerformanceProbe.csproj -c Release -- optimized
~~~

已授权Linux x64服务器：

~~~bash
dotnet run --project scripts/performance/PerformanceProbe.csproj -c Release -- optimized --allow-non-win64
~~~

通过 -p:SourceRoot=/absolute/old/source 可比较旧源码。引擎路径可用 BATCHCOMPRESS_7ZZ_PATH 指向已验证的真实7-Zip。`--update-transaction` 同时验证 7z、ZIP 和 RAR，还需要 BATCHCOMPRESS_RAR_PATH 指向已验证的真实 RAR。

## 模式

- `optimized`（默认）：三种样本分别为1000个2KiB文件、单个64MiB文件、16MiB数据按约1KiB分卷，每种重复三次。每行输出JSON（结构化文本），包含清单读取、压缩并删除、解压并删除总耗时、进程树峰值工作集与PHASE（阶段）日志。计时后核对恢复文件数、大小及首尾样本摘要。
- `--manifest-stress`：创建10000、50000、100000个文件的目录清单，记录清单读取耗时、分配字节、峰值工作集与条目数，用于评估大目录扫描成本。
- `--manifest-proof-stress`：分层创建100000、250000、500000个文件，分别测 `SourceManifest.ReadAsync`（读取来源清单）和 `Verify`（来源复核）的耗时、累计分配、峰值工作集和可读取的进程句柄数，并输出预期、实际、完成复核的成员数量。该模式为显式压力测试，会创建最多50万个临时文件，不会随默认样本运行，也不执行压缩或删除来源。
- `--manifest-proof-100k`：只运行100000文件档，便于优化前后快速比较完整来源复核耗时、分配量与工作集。
- `--manifest-delete-proof`：创建100000个小文件及分层目录，使用真实7-Zip执行压缩和归档完整性测试，再运行来源证明与删除。成功条件包括批次成功且无后处理失败、输出归档存在、来源目录消失，以及逐条删除日志数量等于预期清单成员数。输出夹具生成和端到端耗时、累计分配、峰值工作集、进程树I/O、成功计数与 `PHASE`（阶段）耗时/句柄/工作集。按 Ctrl+C（控制台中断）会取消当前操作，并在结束后清理隔离夹具。此压力模式只在明确调用时运行。
- `--workspace-lease-stress`：在0、1000、10000个锁文件规模下分别生成同步和后台两套隔离夹具，混合无主空锁、仍有登记的空锁、被活动租约持有的锁、非空锁和无效名称。同步 `WorkspaceLease.Sweep`（租约扫描）输出耗时、累计分配、峰值工作集和可读取的进程句柄数。`WorkspaceLease.SweepOnce`（后台单次扫描）另外输出方法返回任务的调用耗时和从调用开始到任务完成的总耗时。两条路径均核对预期与实际回收数及剩余数。
- `--volume-test-cost`：对16MiB数据按约1KiB分卷，交替执行“测试全部卷”和“仅测试首尾卷”各若干组，记录往返摘要与卷数，用于评估分卷完整性预检的实际成本。
- `--update-transaction`：对已有7z、ZIP、RAR压缩包执行更新，验证内容证明前旧包摘要保持不变、更新成功、解压文件数为3且成员内容一致，用于评估更新旧包的保护时序。
- `--move-identity`：仅Linux x64服务器。比较同盘移动前后根目录、嵌套目录和文件的设备号、inode与内容摘要，验证目录整体移动没有退化为逐文件复制。Windows按设计返回不支持。

## 采样口径与限制

`--manifest-proof-stress` 和 `--manifest-proof-100k` 在每档正常采样完成后复用夹具，分别在独立线程池任务内运行读取和复核，以 `CancelAfter(20)`（20毫秒后请求取消）触发取消，必须观察到 `OperationCanceledException`（操作取消异常）。输出实际取消回调时点、取消回调到结束的毫秒数和总耗时。取消计时包含线程调度与回调发布开销，不混入正常性能数据，也不代表硬性取消时限。

比较时记录中位数、范围。压力模式每个规模输出一行JSON，清单和租约耗时、分配量不包含夹具生成。完整删除闭环的阶段分配量用“自上一个阶段边界后的当前进程累计分配差”估算，可能包含边界之间的批次调度和采样开销，不代表隔离的单阶段分配。`SweepOnce` 调用耗时只覆盖入口调用至任务返回，完成耗时从调用开始计算到后台任务结束。工作集由10毫秒间隔采样估算，句柄数在运行环境支持时读取，否则输出 `null`。累计分配按当前进程统计，会包含少量运行时与采样器开销。数据具有重复性，不能代表不可压缩文件或所有磁盘负载。系统缓存、并发任务及存储差异会影响结果，本探针没有控制冷缓存，不能据此宣称所有场景都会提速。阶段资源采样只描述当前进程在阶段起止点的句柄数、工作集与托管堆，进程树I/O取自操作系统计数器，不能等同于磁盘实际吞吐。源码构建时间不计入指标。

## 托盘与DPI

`scripts/x11-set-dpi.py` 在隔离X11显示中设置 `Xft.dpi`，`--hold` 保持X连接避免资源属性被清空。`scripts/x11-tray-dbus.sh` 在隔离D-Bus会话中启动最小 `org.kde.StatusNotifierWatcher` 宿主，调用托盘项的 `Activate` 验证窗口显隐，不注入鼠标键盘事件。两者仅限已授权Linux x64服务器。
