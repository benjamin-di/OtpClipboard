param(
    [ValidateSet('x64', 'arm64', 'x86')]
    [string]$Arch = 'x64',
    # 签名证书指纹（CurrentUser\My 中须有私钥）；默认取 packaging\OtpClipboard-Dev.cer 的指纹。
    [string]$CertThumbprint,
    # 跳过构建，直接签名并打包已有的 src\OtpClipboard\bin\installer 里的 MSIX。
    [switch]$NoBuild,
    # Actions 分两步构建，私钥只在维护者的本机使用。
    [switch]$UnsignedOnly,
    [ValidatePattern('^[a-fA-F0-9]{64}$')]
    [string]$SignedSha256,
    [ValidatePattern('^[a-fA-F0-9]{64}$')]
    [string]$LiteSignedSha256
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$OutputEncoding = [Console]::OutputEncoding

$projectRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$appDir = Join-Path $projectRoot 'src\OtpClipboard'
$projectFile = Join-Path $appDir 'OtpClipboard.csproj'
$installerSource = Join-Path $projectRoot 'packaging'
$certFile = Join-Path $installerSource 'OtpClipboard-Dev.cer'
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
if ([bool]$SignedSha256 -ne [bool]$LiteSignedSha256) { throw '完整版和精简版必须同时提供签名哈希。' }
if ($UnsignedOnly -and ($NoBuild -or $SignedSha256)) { throw '未签名构建不能同时使用已有包。' }

[xml]$manifest = Get-Content -LiteralPath (Join-Path $appDir 'Package.appxmanifest') -Encoding UTF8
$version = $manifest.Package.Identity.Version
$publisher = $manifest.Package.Identity.Publisher

[xml]$project = Get-Content -LiteralPath $projectFile -Encoding UTF8
function Get-PackageVersion([string]$id) {
    $ref = $project.Project.ItemGroup.PackageReference | Where-Object Include -eq $id | Select-Object -First 1
    if (-not $ref) { throw "OtpClipboard.csproj 中没有 $id 的包引用。" }
    $ref.Version
}

$winapp = Join-Path $nugetRoot "microsoft.windows.sdk.buildtools.winapp\$(Get-PackageVersion 'Microsoft.Windows.SDK.BuildTools.WinApp')\tools\win-x64\winapp.exe"
$runtimeMsix = Join-Path $nugetRoot "microsoft.windowsappsdk.runtime\$(Get-PackageVersion 'Microsoft.WindowsAppSDK.Runtime')\tools\MSIX\win10-$Arch\Microsoft.WindowsAppRuntime.2.msix"
foreach ($path in $winapp, $runtimeMsix) {
    if (-not (Test-Path -LiteralPath $path)) { throw "找不到 $path，请先执行 dotnet restore。" }
}

$distRoot = Join-Path $projectRoot 'dist'
$checksums = foreach ($lite in $false, $true) {
    $suffix = if ($lite) { '-Lite' } else { '' }
    $expectedHash = if ($lite) { $LiteSignedSha256 } else { $SignedSha256 }
    $msixName = "OtpClipboard_${version}_$Arch$suffix.msix"
    $buildDir = Join-Path $appDir 'bin\installer'
    $msixPath = Join-Path $buildDir $msixName
    New-Item -ItemType Directory -Force -Path $buildDir | Out-Null

    if (-not $NoBuild -and -not $SignedSha256) {
        Write-Host "构建并打包 $msixName…"
        $selfContained = if ($lite) { 'false' } else { 'true' }
        & $winapp package $projectFile -c Release --arch $Arch --no-sign --output $msixPath -p "SelfContained=$selfContained" | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "winapp package 失败，退出码：$LASTEXITCODE" }
    }
    if (-not (Test-Path -LiteralPath $msixPath)) { throw "找不到 $msixPath" }

    # 检查实际归档，防止共享构建缓存或发布配置把运行时混入精简版。
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($msixPath)
    try {
        $unexpected = $archive.Entries.Name -match '^(DirectML|onnxruntime|Microsoft\.Windows\.AI\.MachineLearning)\.dll$'
        if ($unexpected) { throw "发现未使用的机器学习依赖：$($unexpected -join ', ')" }
        if (-not $archive.GetEntry('OtpClipboard.exe') -or
            [bool]$archive.GetEntry('coreclr.dll') -eq $lite -or
            [bool]$archive.GetEntry('System.Private.CoreLib.dll') -eq $lite) {
            throw "MSIX 运行时与目标版本不一致：$msixName"
        }
    } finally { $archive.Dispose() }
    if ($UnsignedOnly) { continue }
    $cert = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($certFile)
    if ($cert.Subject -ne $publisher) { throw '证书主题与清单发布者不匹配。' }
    if ($SignedSha256) {
        if ((Get-FileHash -LiteralPath $msixPath -Algorithm SHA256).Hash -ne $expectedHash) {
            throw '已签名 MSIX 的 SHA-256 不匹配。'
        }
        if ((Get-AuthenticodeSignature -LiteralPath $msixPath).SignerCertificate.Thumbprint -ne $cert.Thumbprint) {
            throw 'MSIX 签名证书与安装包的公钥证书不匹配。'
        }
    } else {
        if (-not $CertThumbprint) { $CertThumbprint = $cert.Thumbprint }
        if ($CertThumbprint -ne $cert.Thumbprint) { throw '请同步更换安装包中的公钥证书。' }
        Write-Host '签名…'
        & $winapp tool signtool sign /fd SHA256 /sha1 $CertThumbprint $msixPath | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "签名失败，退出码：$LASTEXITCODE" }
    }

    # 组装安装包目录：既是 exe 的输入，也可单独分发（双击“安装.cmd”安装）。

    $stageDir = Join-Path $distRoot "OtpClipboard-$version$suffix-Installer"
    $stageDir = [System.IO.Path]::GetFullPath($stageDir)
    $distPrefix = [System.IO.Path]::GetFullPath($distRoot).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    if (-not $stageDir.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw '安装包暂存目录超出 dist，拒绝清理。'
    }
    if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

    if (-not $lite) { Copy-Item -LiteralPath $runtimeMsix -Destination $stageDir }
    Copy-Item -LiteralPath $msixPath, $certFile, (Join-Path $projectRoot 'README.md') -Destination $stageDir
    foreach ($name in 'Install.ps1', 'Uninstall.ps1', '安装.cmd', '卸载.cmd') {
        Copy-Item -LiteralPath (Join-Path $installerSource $name) -Destination $stageDir
    }

    # 编译 Inno Setup 安装程序 exe。
    $iscc = @(
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue).Source
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
    if (-not $iscc) { throw '找不到 Inno Setup 6 的 ISCC.exe。可用 winget install JRSoftware.InnoSetup 安装。' }

    # 包系列名 = 包名 + "_" + 发布者 ID（Publisher 的 UTF-16LE SHA-256 前 8 字节，Base32 编码成 13 位）。
    $hash = [Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::Unicode.GetBytes($publisher))
    $bits = (($hash[0..7] | ForEach-Object { [Convert]::ToString($_, 2).PadLeft(8, '0') }) -join '') + '0'
    $alphabet = '0123456789abcdefghjkmnpqrstvwxyz'
    $publisherId = -join (0..12 | ForEach-Object { $alphabet[[Convert]::ToInt32($bits.Substring($_ * 5, 5), 2)] })
    $packageFamilyName = "$($manifest.Package.Identity.Name)_$publisherId"

    $setupPath = Join-Path $distRoot "OtpClipboard-$version$suffix-Setup.exe"
    Write-Host '编译安装程序 exe…'
    $edition = if ($lite) { '/DLite' } else { '/DFull' }
    & $iscc /Q $edition "/DAppVersion=$version" "/DAppMsix=$msixName" "/DStageDir=$stageDir" "/DOutputDir=$distRoot" `
        "/DAppDir=$appDir" "/DPackageFamilyName=$packageFamilyName" (Join-Path $installerSource 'OtpClipboard.iss') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败，退出码：$LASTEXITCODE" }

    Write-Host "`n安装包已生成：" -ForegroundColor Green
    Write-Host "  安装程序：$setupPath（$([math]::Round((Get-Item $setupPath).Length / 1MB, 1)) MB）"
    Write-Host "  脚本版安装目录：$stageDir"

    $setupHash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
    $msixHash = (Get-FileHash -LiteralPath $msixPath -Algorithm SHA256).Hash
    "$setupHash  $([IO.Path]::GetFileName($setupPath))"
    "$msixHash  $msixName"
}
if ($UnsignedOnly) { return }
$checksumPath = Join-Path $distRoot 'SHA256SUMS.txt'
[IO.File]::WriteAllLines($checksumPath, [string[]]$checksums, [Text.UTF8Encoding]::new($false))
Write-Host "  SHA-256：$checksumPath"
