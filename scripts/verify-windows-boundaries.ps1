#Requires -Version 7.0
param([string]$PackagePath = '')
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw '本脚本仅允许在 Windows x64（64位）验证最终发布包。'
}
$repo = Split-Path -Parent $PSScriptRoot
$version = ([IO.File]::ReadAllText((Join-Path $repo 'VERSION'))).Trim()
if ([string]::IsNullOrWhiteSpace($PackagePath)) {
    $PackagePath = Join-Path $repo ".artifacts/dist/BatchCompress.Avalonia_${version}_win-x64.zip"
}
$workspace = Join-Path $repo ('.artifacts/windows-boundaries-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$script:passed = 0
function Assert-Boundary([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Invoke-Application([string[]]$Arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($script:application)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) { $process.Kill($true); $process.WaitForExit(); throw '发布包边界验证超时' }
        return [pscustomobject]@{ Exit = $process.ExitCode; Output = $stdout.GetAwaiter().GetResult(); Error = $stderr.GetAwaiter().GetResult() }
    } finally { $process.Dispose() }
}
function Complete-Boundary([string]$Name) {
    $script:passed++
    Write-Output "PASS $Name"
}
try {
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $workspace 'package')
    $script:application = Join-Path $workspace 'package/BatchCompress.Avalonia/BatchCompress.Avalonia.exe'
    $reported = Invoke-Application @('--version')
    Assert-Boundary ($reported.Exit -eq 0 -and $reported.Output.Trim() -eq "BatchCompress.Avalonia $version") '发布包版本不一致'
    $originalTime = [DateTime]::new(2026, 12, 1, 12, 0, 0, [DateTimeKind]::Utc)

    # GPT-6：真实工具只按修改时间更新；任何更新后处理都保留来源，并通过非零退出码解释。
    foreach ($format in @('7z', 'zip', 'rar')) {
        # GPT-6：新建归档正常删除/移动必须仍可用，并确认冻结副本内容实际进入最终包。
        foreach ($directorySource in @($false, $true)) {
            foreach ($postProcess in @('--delete-source', '--move-source')) {
                $fixture = Join-Path $workspace ([guid]::NewGuid().ToString('N'))
                New-Item -ItemType Directory -Path $fixture | Out-Null
                $source = Join-Path $fixture $(if ($directorySource) { 'item' } else { 'item.txt' })
                if ($directorySource) { New-Item -ItemType Directory -Path $source | Out-Null }
                $payload = if ($directorySource) { Join-Path $source 'contents.txt' } else { $source }
                [IO.File]::WriteAllText($payload, 'frozen-source-payload')
                $output = Join-Path $fixture 'archives'
                $created = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', $format,
                    '--no-random-password', '--test', $postProcess, '--quiet')
                Assert-Boundary ($created.Exit -eq 0 -and -not (Test-Path -LiteralPath $source)) "冻结归档后处理失败：$($created.Error)"
                if ($postProcess -eq '--move-source') {
                    $moved = Join-Path (Join-Path $fixture '【已压缩】') (Split-Path -Leaf $source)
                    Assert-Boundary (Test-Path -LiteralPath $moved) '验证后的来源未移动到目标目录'
                }
                $archive = Join-Path $output ((Split-Path -Leaf $source) + '.' + $format)
                $extracted = Join-Path $fixture 'extracted'
                $extraction = Invoke-Application @('extract', '--input', $archive, '--output', $extracted, '--format', $format,
                    '--no-random-password', '--strict-extract', '--quiet')
                Assert-Boundary ($extraction.Exit -eq 0) "冻结归档解压失败：$($extraction.Error)"
                $decoded = Join-Path $extracted $(if ($directorySource) { 'item/contents.txt' } else { 'item.txt' })
                Assert-Boundary ([IO.File]::ReadAllText($decoded) -eq 'frozen-source-payload') '冻结副本归档内容不一致'
                Complete-Boundary "冻结来源归档后处理 格式=$format 目录=$directorySource 后处理=$postProcess"
            }
        }
        foreach ($directorySource in @($false, $true)) {
            foreach ($offset in @(-1, 0, 1)) {
                foreach ($postProcess in @('--delete-source', '--move-source')) {
                    $fixture = Join-Path $workspace ([guid]::NewGuid().ToString('N'))
                    New-Item -ItemType Directory -Path $fixture | Out-Null
                    $source = Join-Path $fixture $(if ($directorySource) { 'item' } else { 'item.txt' })
                    if ($directorySource) { New-Item -ItemType Directory -Path $source | Out-Null }
                    $payload = if ($directorySource) { Join-Path $source 'older.txt' } else { $source }
                    [IO.File]::WriteAllText($payload, 'original-A')
                    [IO.File]::SetLastWriteTimeUtc($payload, $originalTime)
                    if ($directorySource) {
                        $other = Join-Path $source 'newer.txt'
                        [IO.File]::WriteAllText($other, 'original-C')
                        [IO.File]::SetLastWriteTimeUtc($other, $originalTime)
                    }
                    $output = Join-Path $fixture 'archives'
                    $initial = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', $format, '--no-random-password', '--test', '--quiet')
                    Assert-Boundary ($initial.Exit -eq 0) "创建失败：$($initial.Error)"
                    [IO.File]::WriteAllText($payload, 'current--B')
                    [IO.File]::SetLastWriteTimeUtc($payload, $originalTime.AddDays($offset))
                    if ($directorySource) {
                        [IO.File]::WriteAllText($other, 'current--D')
                        [IO.File]::SetLastWriteTimeUtc($other, $originalTime.AddDays(2))
                    }
                    $report = Join-Path $fixture 'result.md'
                    $update = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', $format,
                        '--no-random-password', '--existing', 'update', $postProcess, '--report', $report, '--quiet')
                    $included = $offset -gt 0
                    Assert-Boundary ($update.Exit -eq $(if ($included) { 0 } else { 1 })) "更新后处理资格退出码错误：$format $($update.Exit) $($update.Error)"
                    if ($included) {
                        Assert-Boundary (-not (Test-Path -LiteralPath $source)) '完整收入验证成功后未执行来源后处理'
                    } else {
                        Assert-Boundary ([IO.File]::ReadAllText($payload) -eq 'current--B') '未归档来源被删除、移动或改写'
                    }
                    Assert-Boundary (Test-Path -LiteralPath $report -PathType Leaf) '缺少结果报告'
                    if (-not $included -and ($format -ne 'rar' -or $directorySource)) {
                        Assert-Boundary (([IO.File]::ReadAllText($report)).Contains('已保留来源')) '报告未说明更新后来源保留'
                    }
                    $archive = Join-Path $output ((Split-Path -Leaf $source) + '.' + $format)
                    $extracted = Join-Path $fixture 'extracted'
                    $extract = Invoke-Application @('extract', '--input', $archive, '--output', $extracted, '--format', $format,
                        '--no-random-password', '--strict-extract', '--quiet')
                    Assert-Boundary ($extract.Exit -eq 0) "归档无法解压：$($extract.Error)"
                    $extractedPayload = Join-Path $extracted $(if ($directorySource) { 'item/older.txt' } else { 'item.txt' })
                    $expected = if ($offset -gt 0) { 'current--B' } else { 'original-A' }
                    Assert-Boundary ([IO.File]::ReadAllText($extractedPayload) -eq $expected) '仅更新较新文件语义发生变化'
                    if ($directorySource) {
                        Assert-Boundary ([IO.File]::ReadAllText((Join-Path $extracted 'item/newer.txt')) -eq 'current--D') '目录内较新成员未更新'
                    }
                    Complete-Boundary "真实更新保护 格式=$format 目录=$directorySource 时间偏移=$offset 后处理=$postProcess"
                }
            }
        }
    }

    $fixture = Join-Path $workspace 'volume-groups'
    New-Item -ItemType Directory -Path $fixture | Out-Null
    $source = Join-Path $fixture 'input.bin'
    $data = [byte[]]::new(5000)
    [Security.Cryptography.RandomNumberGenerator]::Fill($data)
    [IO.File]::WriteAllBytes($source, $data)
    $output = Join-Path $fixture 'out'
    $create = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--level', '0',
        '--volume-size', '1', '--volume-unit', 'k', '--no-random-password', '--test', '--quiet')
    Assert-Boundary ($create.Exit -eq 0) '分卷创建失败'
    $originalVolumes = @(Get-ChildItem -LiteralPath $output -File | Where-Object Extension -Match '^\.\d+$')
    $hashes = @{}
    foreach ($volume in $originalVolumes) { $hashes[$volume.Name] = (Get-FileHash -LiteralPath $volume.FullName -Algorithm SHA256).Hash }
    Assert-Boundary ($originalVolumes.Count -gt 1) '测试没有生成多卷'
    $blocked = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--existing', 'update', '--no-random-password', '--delete-source', '--quiet')
    Assert-Boundary ($blocked.Exit -eq 1 -and (Test-Path -LiteralPath $source)) '已有分卷更新没有被安全阻止'
    $preview = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--existing', 'update', '--no-random-password', '--dry-run', '--quiet')
    Assert-Boundary ($preview.Exit -eq 2) '分卷更新预检没有阻止'
    foreach ($volume in $originalVolumes) {
        Assert-Boundary ((Get-FileHash -LiteralPath $volume.FullName -Algorithm SHA256).Hash -eq $hashes[$volume.Name]) '被拒绝的更新改写了旧卷'
    }
    Complete-Boundary '已有分卷更新与预检安全拒绝'
    $replace = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--existing', 'overwrite', '--no-random-password', '--test', '--quiet')
    Assert-Boundary ($replace.Exit -eq 0) '分卷覆盖为单包失败'
    Assert-Boundary (@(Get-ChildItem -LiteralPath $output -File | Where-Object Extension -Match '^\.\d+$').Count -eq 0) '旧分卷未退休'
    $single = Join-Path $output 'input.bin.7z'
    $extracted = Join-Path $fixture 'extract'
    $roundtrip = Invoke-Application @('extract', '--input', $single, '--output', $extracted, '--format', '7z', '--no-random-password', '--strict-extract', '--quiet')
    Assert-Boundary ($roundtrip.Exit -eq 0) "卷组替换后解压失败：$($roundtrip.Error)"
    Assert-Boundary ((Get-FileHash -LiteralPath $source).Hash -eq (Get-FileHash -LiteralPath (Join-Path $extracted 'input.bin')).Hash) '卷组替换后内容摘要不一致'
    Complete-Boundary '真实分卷覆盖单包与旧卷退休'

    $foreignJournal = Join-Path $output 'unrelated.7z.batchcompress-transaction.json'
    [IO.File]::WriteAllText($foreignJournal, '{invalid')
    $foreignBackup = Join-Path $output 'unrelated.7z.batchcompress-backup'
    [IO.File]::WriteAllText($foreignBackup, 'foreign backup')
    $replaceAgain = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--existing', 'overwrite', '--no-random-password', '--quiet')
    Assert-Boundary ($replaceAgain.Exit -eq 0 -and [IO.File]::ReadAllText($foreignBackup) -eq 'foreign backup') '无关坏事务阻断或备份被操作'
    $ownJournal = $single + '.batchcompress-transaction.json'
    [IO.File]::WriteAllText($ownJournal, '{invalid')
    $blockedOwn = Invoke-Application @('compress', '--input', $source, '--output', $output, '--format', '7z', '--existing', 'overwrite', '--no-random-password', '--delete-source', '--quiet')
    Assert-Boundary ($blockedOwn.Exit -eq 1 -and (Test-Path -LiteralPath $source) -and [IO.File]::ReadAllText($ownJournal) -eq '{invalid') '相关坏事务未保护来源及记录'
    Complete-Boundary '真实发布包坏事务按归档组隔离'
    Write-Output "最终发布包边界验收：$script:passed 项通过。版本 $version。"
} finally {
    # 只删除本轮创建的隔离目录，路径必须位于项目.artifacts下。
    $resolved = [IO.Path]::GetFullPath($workspace)
    $allowed = [IO.Path]::GetFullPath((Join-Path $repo '.artifacts')).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($allowed, [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFileName($resolved).StartsWith('windows-boundaries-')) { throw '清理隔离目录越界' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
