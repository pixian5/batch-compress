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

通过 -p:SourceRoot=/absolute/old/source 可比较旧源码。引擎路径可用 BATCHCOMPRESS_7ZZ_PATH 指向已验证的真实7-Zip。三种样本分别为1000个2KiB文件、单个64MiB文件、16MiB数据按约1KiB分卷，每种重复三次。数据具有重复性，不能代表不可压缩文件或所有磁盘负载。

每行输出JSON（结构化文本），包含冻结、压缩并删除、解压并删除总耗时与PHASE（阶段）日志。计时后核对恢复文件数、大小及首尾样本摘要。比较时记录中位数、范围；系统缓存、并发任务及存储差异会影响结果，本探针没有控制冷缓存，不能据此宣称所有场景都会提速。源码构建时间不计入指标。
