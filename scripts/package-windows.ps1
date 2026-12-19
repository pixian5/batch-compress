#Requires -Version 7.0
param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
# GPT-6, 2026-12-13：Windows本机打包win64，避免默认交付依赖其他平台。
$repo = Split-Path -Parent $PSScriptRoot
$version = ([IO.File]::ReadAllText((Join-Path $repo 'VERSION'))).Trim()
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION格式无效' }
$workspace = Join-Path $repo ('.artifacts/windows-package-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $workspace 'publish'
$stage = Join-Path $workspace 'stage/BatchCompress.Avalonia'
$dist = Join-Path $repo '.artifacts/dist'
New-Item -ItemType Directory -Path $publish,$stage,$dist -Force | Out-Null
try {
& $Dotnet publish (Join-Path $repo 'BatchCompress.Avalonia.csproj') -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    --disable-build-servers -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'win64发布失败' }
$executable = Join-Path $publish 'BatchCompress.Avalonia.exe'
if (!(Test-Path -LiteralPath $executable -PathType Leaf)) { throw '发布缺少程序' }
$start = [Diagnostics.ProcessStartInfo]::new($executable)
$start.Arguments = '--version'
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$process = [Diagnostics.Process]::Start($start)
try {
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    if (!$process.WaitForExit(30000)) { $process.Kill($true); throw '版本验收超时' }
    $reported = $stdout.GetAwaiter().GetResult().Trim()
    $errorText = $stderr.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0 -or $reported -ne "BatchCompress.Avalonia $version") {
        throw "发布版本不一致：$reported $errorText"
    }
} finally { $process.Dispose() }
Copy-Item -LiteralPath $executable -Destination $stage
Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $stage
$temporaryZip = Join-Path $workspace 'package.zip'
Compress-Archive -LiteralPath $stage -DestinationPath $temporaryZip -CompressionLevel Optimal
$archive = Join-Path $dist "BatchCompress.Avalonia_${version}_win-x64.zip"
[IO.File]::Move($temporaryZip,$archive,$true)
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText($archive + '.sha256',"$hash  $([IO.Path]::GetFileName($archive))`n",[Text.UTF8Encoding]::new($false))
"Packaged: $archive (v$version)"
"SHA256: $hash"
} finally {
    # 临时工作区仅用于组装，正式 ZIP 与摘要保存在 dist 中。
    if (Test-Path -LiteralPath $workspace) { Remove-Item -LiteralPath $workspace -Recurse -Force }
}
