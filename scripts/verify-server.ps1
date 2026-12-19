param(
    [Parameter(Mandatory)][string]$Server,
    [string]$User = 'ubuntu',
    [int]$Port = 22,
    [Parameter(Mandatory)][string]$KeyFile,
    [Parameter(Mandatory)][string]$RemoteWorkspace,
    [string]$SdkDirectory,
    [switch]$AllowNonWin64
)
$ErrorActionPreference = 'Stop'
# 用户默认只验收win64；必须获得明确的其他平台请求，不能自动调用服务器测试。
if (!$AllowNonWin64) { throw '默认仅测试Windows x64；用户明确要求服务器测试后，才可指定-AllowNonWin64' }
# GPT-6：只上传Git管理的源码及未忽略的新文件；凭据、构建缓存和用户配置不进入归档。
if ($RemoteWorkspace -notmatch '^/[a-zA-Z0-9_./-]+$' -or $RemoteWorkspace -match '(^|/)\.\.(/|$)' -or
    $RemoteWorkspace -in @('/','/tmp','/home','/root')) { throw '请提供独立的绝对服务器工作目录' }
if ($SdkDirectory -and $SdkDirectory -notmatch '^/[a-zA-Z0-9_./-]+$') { throw 'SDK路径含不支持字符' }
$repo = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $repo ('.artifacts/server-transfer-' + [guid]::NewGuid().ToString('N'))
$source = Join-Path $stage 'source'
New-Item -ItemType Directory -Path $source -Force | Out-Null
Push-Location $repo
try {
    $files = @(git -c core.quotepath=false ls-files --cached --others --exclude-standard) | Sort-Object -Unique
    if ($LASTEXITCODE -ne 0) { throw '无法列举源码' }
    foreach ($file in $files) {
        $origin = Join-Path $repo $file
        if (!(Test-Path -LiteralPath $origin -PathType Leaf)) { continue }
        $destination = Join-Path $source $file
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $origin -Destination $destination
    }
    foreach ($file in Get-ChildItem (Join-Path $source 'scripts') -Filter '*.sh') {
        [IO.File]::WriteAllText($file.FullName,([IO.File]::ReadAllText($file.FullName) -replace "`r`n","`n"),[Text.UTF8Encoding]::new($false))
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = Join-Path $stage 'source.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($source,$archive,[IO.Compression.CompressionLevel]::Optimal,$false)
    $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    # Windows SSH Agent（SSH代理）在部分主机上会抢先尝试签名，显式使用指定密钥保持验收脚本可复现。
    $ssh = @('-i',$KeyFile,'-o','IdentityAgent=none','-o','IdentitiesOnly=yes','-o','BatchMode=yes','-o','ConnectTimeout=10','-p',"$Port","${User}@${Server}")
    & ssh @ssh "mkdir -p '$RemoteWorkspace/source'"
    if ($LASTEXITCODE -ne 0) { throw '服务器工作区创建失败' }
    & scp -O -i $KeyFile -o IdentityAgent=none -o IdentitiesOnly=yes -o BatchMode=yes -P $Port $archive "${User}@${Server}:${RemoteWorkspace}/source.zip"
    if ($LASTEXITCODE -ne 0) { throw '源码上传失败' }
    $command = "printf '%s  %s\n' '$hash' '$RemoteWorkspace/source.zip' | sha256sum -c - && python3 -m venv --without-pip '$RemoteWorkspace/.venv' && '$RemoteWorkspace/.venv/bin/python' -m zipfile -e '$RemoteWorkspace/source.zip' '$RemoteWorkspace/source' && BATCHCOMPRESS_EXPLICIT_NONWIN64_TEST=1 bash '$RemoteWorkspace/source/scripts/verify-server.sh' '$RemoteWorkspace'"
    if ($SdkDirectory) { $command += " '$SdkDirectory'" }
    & ssh @ssh $command
    if ($LASTEXITCODE -ne 0) { throw "服务器构建或测试失败：$RemoteWorkspace" }
    'PASS 服务器源码摘要、原生构建和测试'
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
