#Requires -Version 7.0
param([string]$PackagePath = '')
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') { throw '仅允许Windows x64验收' }
$repo = Split-Path -Parent $PSScriptRoot
$version = (Get-Content (Join-Path $repo 'VERSION') -Raw).Trim()
if (!$PackagePath) { $PackagePath = Join-Path $repo ('.artifacts/dist/BatchCompress.Avalonia_{0}_win-x64.zip' -f $version) }
$workspace = Join-Path $repo ('.artifacts/full-data-proof-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $workspace | Out-Null
$script:passed = 0
function Check([bool]$Value, [string]$Message) {
    if (!$Value) { throw $Message }; $script:passed++; "PASS $Message"
}
function Invoke-FullData([string[]]$Arguments, [int]$Expected = 0) {
    # 保留每次调用的底层错误，避免只看到命令行的简短失败提示。
    $detailLog = Join-Path $workspace ('operation-' + [guid]::NewGuid().ToString('N') + '.log')
    if ($Arguments[0] -ne '--version') { $Arguments += @('--log-file', $detailLog) }
    $start = [Diagnostics.ProcessStartInfo]::new($script:application)
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8; $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync(); $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(60000)) { $process.Kill($true); $process.WaitForExit(); throw '扩展数据最终包验收超时' }
        $result = $stdout.GetAwaiter().GetResult() + $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne $Expected) {
            if (Test-Path -LiteralPath $detailLog) {
                $savedLog = Join-Path $repo '.artifacts/windows-full-data-failure.log'
                Copy-Item -LiteralPath $detailLog -Destination $savedLog -Force
            }
            throw "退出码$($process.ExitCode)，期望$Expected：$result"
        }
        return $result
    } finally { $process.Dispose() }
}
function Security-Fingerprint([string]$Path) {
    $descriptor = [Security.AccessControl.RawSecurityDescriptor]::new((Get-Acl -LiteralPath $Path).Sddl)
    # 系统维护的自动继承状态位不代表访问条目差异；其他权限、所有者/组和保护位保留。
    $automatic = [int][Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInherited -bor [int][Security.AccessControl.ControlFlags]::DiscretionaryAclAutoInheritRequired
    $descriptor.SetFlags([Security.AccessControl.ControlFlags]([int]$descriptor.ControlFlags -band (-bnot $automatic)))
    return $descriptor.GetSddlForm([Security.AccessControl.AccessControlSections]::Access -bor [Security.AccessControl.AccessControlSections]::Owner -bor [Security.AccessControl.AccessControlSections]::Group)
}
try {
    Expand-Archive -LiteralPath $PackagePath -DestinationPath (Join-Path $workspace 'package')
    $script:application = Join-Path $workspace 'package/BatchCompress.Avalonia/BatchCompress.Avalonia.exe'
    Check ((Invoke-FullData @('--version')).Trim() -eq "BatchCompress.Avalonia $version") '最终包版本一致'
    $tree = Join-Path $workspace '中文 空格'; $empty = Join-Path $tree 'empty'
    New-Item -ItemType Directory -Path $empty -Force | Out-Null
    $file = Join-Path $tree 'item.txt'
    [IO.File]::WriteAllText($file, 'main content')
    [IO.File]::WriteAllText($file + ':saved', 'file alternate stream')
    [IO.File]::WriteAllText($empty + ':saved', 'directory alternate stream')
    $acl = Get-Acl -LiteralPath $tree
    $acl.SetAccessRuleProtection($true, $true)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-5-32-546'), [Security.AccessControl.FileSystemRights]::WriteData, [Security.AccessControl.AccessControlType]::Deny))
    Set-Acl -LiteralPath $tree -AclObject $acl
    $expected = @{}
    foreach ($path in @($tree, $file, $empty)) { $expected[$path.Substring($tree.Length)] = Security-Fingerprint $path }
    $out = Join-Path $workspace 'archives'
    Invoke-FullData @('compress','--input',$tree,'--output',$out,'--format','wim','--preserve-full-data','--no-random-password','--no-add-enclosures','--existing','overwrite','--test','--delete-source','--quiet') | Out-Null
    $archive = Join-Path $out '中文 空格.wim'
    Check ((Test-Path -LiteralPath $archive) -and !(Test-Path -LiteralPath $tree)) '验证数据流及权限收入后删除来源'
    $conflict = Join-Path $workspace 'conflict'
    New-Item -ItemType Directory -Path $conflict | Out-Null
    [IO.File]::WriteAllText((Join-Path $conflict '中文 空格'), 'occupied')
    Invoke-FullData @('extract','--input',$archive,'--output',$conflict,'--format','wim','--preserve-full-data','--no-random-password','--existing','overwrite','--delete-source','--quiet') 1 | Out-Null
    Check ((Test-Path -LiteralPath $archive) -and [IO.File]::ReadAllText((Join-Path $conflict '中文 空格')) -eq 'occupied') '目标冲突保留归档与既有文件'
    $restored = Join-Path $workspace 'restored'
    Invoke-FullData @('extract','--input',$archive,'--output',$restored,'--format','wim','--preserve-full-data','--no-random-password','--existing','overwrite','--delete-source','--quiet') | Out-Null
    $target = Join-Path $restored '中文 空格'
    Check (!(Test-Path -LiteralPath $archive)) '最终提取证明通过后删除归档'
    Check ([IO.File]::ReadAllText((Join-Path $target 'item.txt')) -eq 'main content') '主数据一致'
    Check ([IO.File]::ReadAllText((Join-Path $target 'item.txt') + ':saved') -eq 'file alternate stream') '文件备用数据流一致'
    Check ([IO.File]::ReadAllText((Join-Path $target 'empty') + ':saved') -eq 'directory alternate stream') '目录备用数据流一致'
    foreach ($relative in $expected.Keys) { Check ((Security-Fingerprint ($target + $relative)) -eq $expected[$relative]) "访问权限与所有者一致：$relative" }
    $internalStreams = @(@(Get-Item -LiteralPath $target) + @(Get-ChildItem -LiteralPath $target -Recurse -Force) | ForEach-Object { Get-Item -LiteralPath $_.FullName -Stream 'BatchCompress.Security.v1' -ErrorAction SilentlyContinue })
    Check ($internalStreams.Count -eq 0) '恢复输出无内部权限流残留'
    Invoke-FullData @('compress','--input',$target,'--output',(Join-Path $workspace 'invalid'),'--format','zip','--preserve-full-data','--no-random-password','--quiet') 2 | Out-Null
    Check (!(Test-Path -LiteralPath (Join-Path $workspace 'invalid'))) '不支持格式在预检拒绝且零输出'
    "最终Windows包扩展数据与访问权限验收：$script:passed 项通过。版本 $version。"
}
finally {
    $resolved = [IO.Path]::GetFullPath($workspace)
    $allowed = [IO.Path]::GetFullPath((Join-Path $repo '.artifacts'))
    if ([IO.Path]::GetDirectoryName($resolved) -eq $allowed -and [IO.Path]::GetFileName($resolved).StartsWith('full-data-proof-')) {
        Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
    }
}
