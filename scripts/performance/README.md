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
- `--volume-test-cost`：对16MiB数据按约1KiB分卷，交替执行“测试全部卷”和“仅测试首尾卷”各若干组，记录往返摘要与卷数，用于评估分卷完整性预检的实际成本。
- `--update-transaction`：对已有7z、ZIP、RAR压缩包执行更新，验证内容证明前旧包摘要保持不变、更新成功、解压文件数为3且成员内容一致，用于评估更新旧包的保护时序。
- `--move-identity`：仅Linux x64服务器。比较同盘移动前后根目录、嵌套目录和文件的设备号、inode与内容摘要，验证目录整体移动没有退化为逐文件复制。Windows按设计返回不支持。

## 采样口径与限制

比较时记录中位数、范围。数据具有重复性，不能代表不可压缩文件或所有磁盘负载。系统缓存、并发任务及存储差异会影响结果，本探针没有控制冷缓存，不能据此宣称所有场景都会提速。阶段资源采样只描述当前进程在阶段起止点的句柄数、工作集与托管堆，进程树I/O取自操作系统计数器，不能等同于磁盘实际吞吐。源码构建时间不计入指标。

## 托盘与DPI

`scripts/x11-set-dpi.py` 在隔离X11显示中设置 `Xft.dpi`，`--hold` 保持X连接避免资源属性被清空。`scripts/x11-tray-dbus.sh` 在隔离D-Bus会话中启动最小 `org.kde.StatusNotifierWatcher` 宿主，调用托盘项的 `Activate` 验证窗口显隐，不注入鼠标键盘事件。两者仅限已授权Linux x64服务器。