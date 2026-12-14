#Requires -Version 7.0
param([string]$PackagePath = '')
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') { throw '仅允许Windows x64验收' }
$repo = Split-Path -Parent $PSScriptRoot
$version = (Get-Content -LiteralPath (Join-Path $repo 'VERSION') -Raw).Trim()
if (!$PackagePath) { $PackagePath = Join-Path $repo ".artifacts/dist/BatchCompress.Avalonia_${version}_win-x64.zip" }
$workspace = Join-Path $repo ('.artifacts/extraction-proof-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$passed = 0
function Invoke-ProofApplication([string[]]$Arguments) {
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
        if (!$process.WaitForExit(60000)) { $process.Kill($true); $process.WaitForExit(); throw '最终包提取证明超时' }
        return [pscustomobject]@{ Exit = $process.ExitCode; Output = $stdout.GetAwaiter().GetResult(); Error = $stderr.GetAwaiter().GetResult() }
    } finally { $process.Dispose() }
}
function Assert-Proof([bool]$Value, [string]$Message) { if (!$Value) { throw $Message } }
try {
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $workspace 'package')
    $script:application = Join-Path $workspace 'package/BatchCompress.Avalonia/BatchCompress.Avalonia.exe'
    $reported = Invoke-ProofApplication @('--version')
    Assert-Proof ($reported.Exit -eq 0 -and $reported.Output.Trim() -eq "BatchCompress.Avalonia $version") '版本不符'
    foreach ($format in @('7z','zip','rar')) {
        foreach ($mode in @('skip','update','overwrite')) {
            foreach ($same in @($false,$true)) {
                foreach ($move in @($false,$true)) {
                    $fixture = Join-Path $workspace ([guid]::NewGuid().ToString('N'))
                    New-Item -ItemType Directory -Path $fixture | Out-Null
                    $source = Join-Path $fixture 'item.txt'
                    [IO.File]::WriteAllText($source, 'archived-payload')
                    [IO.File]::SetLastWriteTimeUtc($source, [datetime]::new(2026,1,2,3,4,0,[DateTimeKind]::Utc))
                    $archives = Join-Path $fixture 'archives'
                    $created = Invoke-ProofApplication @('compress','--input',$source,'--output',$archives,'--format',$format,'--no-random-password','--test','--quiet')
                    Assert-Proof ($created.Exit -eq 0) "准备归档失败：$($created.Error)"
                    $output = Join-Path $fixture 'out'
                    New-Item -ItemType Directory -Path $output | Out-Null
                    $target = Join-Path $output 'item.txt'
                    [IO.File]::WriteAllText($target, $(if ($same) { 'archived-payload' } else { 'different-newer-output' }))
                    [IO.File]::SetLastWriteTimeUtc($target, [datetime]::new(2026,1,5,3,4,0,[DateTimeKind]::Utc))
                    $archive = Join-Path $archives "item.txt.$format"
                    $post = if ($move) { '--move-source' } else { '--delete-source' }
                    $result = Invoke-ProofApplication @('extract','--input',$archive,'--output',$output,'--format',$format,'--no-random-password','--existing',$mode,$post,'--quiet')
                    $complete = $same -or $mode -eq 'overwrite'
                    Assert-Proof ($result.Exit -eq $(if ($complete) { 0 } else { 1 })) "后处理退出码错误：$format/$mode/$same/$move $($result.Error)"
                    Assert-Proof ((Test-Path -LiteralPath $archive) -eq !$complete) '来源保留资格错误'
                    $expected = if ($complete) { 'archived-payload' } else { 'different-newer-output' }
                    Assert-Proof ([IO.File]::ReadAllText($target) -eq $expected) '输出内容错误'
                    if ($complete -and $move) {
                        Assert-Proof (Test-Path -LiteralPath (Join-Path $archives "【已解压】/item.txt.$format")) '来源移动缺失'
                    }
                    $passed++
                    "PASS 提取内容证明 $format/$mode/同内容=$same/移动=$move"
                }
            }
        }
    }
    # GPT-6：真实NTFS备用数据流不得被普通文件冻结副本静默遗漏后再删除来源。
    $fixture = Join-Path $workspace 'streams'
    New-Item -ItemType Directory -Path $fixture | Out-Null
    foreach ($move in @($false,$true)) {
        $source = Join-Path $fixture "stream-$move.txt"
        [IO.File]::WriteAllText($source, 'main-content')
        [IO.File]::WriteAllText($source + ':user-data', 'alternate-content')
        $post = if ($move) { '--move-source' } else { '--delete-source' }
        $result = Invoke-ProofApplication @('compress','--input',$source,'--output',(Join-Path $fixture 'out'),'--format','7z','--no-random-password',$post,'--quiet')
        Assert-Proof ($result.Exit -ne 0 -and (Test-Path -LiteralPath $source)) '备用流来源未保留'
        Assert-Proof ([IO.File]::ReadAllText($source + ':user-data') -eq 'alternate-content') '备用流内容变化'
        $passed++
        "PASS 备用数据流保护 移动=$move"
    }
    "PASS 最终Windows包提取证明与数据流验收 $passed 项"
}
finally {
    # 清理前核对绝对路径及父目录，只移除本脚本创建的隔离工作区。
    $resolved = [IO.Path]::GetFullPath($workspace)
    $allowedParent = [IO.Path]::GetFullPath((Join-Path $repo '.artifacts'))
    if ([IO.Path]::GetDirectoryName($resolved) -eq $allowedParent -and
        [IO.Path]::GetFileName($resolved).StartsWith('extraction-proof-')) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
    }
}
