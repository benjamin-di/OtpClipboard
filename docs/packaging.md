# 打包与发布

## 使用 GitHub Actions 发布 Windows x64 版本

1. 更新正式清单的四段版本号和发布说明，提交到主分支。推送对应的三段版本标签（例如 `v1.1.0`），触发 `Windows Release` 工作流。
2. 确认运行的提交与标签一致，用 `gh run download <运行编号> -n unsigned-x64 -D dist/unsigned` 下载两个 MSIX。检查包身份、版本、架构和内容后，按下方的签名命令分别用本机私钥签名。用 `Get-AuthenticodeSignature` 核对签名和证书指纹。
3. 用 `gh release create <标签> <完整版MSIX> <精简版MSIX> --verify-tag --draft --notes-file docs/releases/<标签>.md` 建立草稿。分别计算签名后的 SHA-256，用 `gh workflow run release.yml --ref <标签> -f signed_sha256=<完整版哈希> -f lite_signed_sha256=<精简版哈希>` 启动安装程序构建。
4. 工作流从草稿获取签名包，核对哈希、证书指纹和标签版本，编译 EXE 并上传校验文件。检查草稿附件后用 `gh release edit <标签> --draft=false --latest` 发布。两个阶段都不需要上传私钥。

## 在本机打包

1. 提高 `src/OtpClipboard/Package.appxmanifest` 中 `Identity` 的 `Version`。版本号不变时，已安装同版本的电脑会跳过安装。
2. 在 [CHANGELOG.md](../CHANGELOG.md) 中把“未发布”的内容整理到新版本下。
3. 生成安装程序：

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\Build-Installer.ps1
   ```

4. 输出在 `dist\`：
   - `OtpClipboard-<版本>-Setup.exe` 为离线完整版，包含 .NET 8 和 Windows App Runtime。
   - `OtpClipboard-<版本>-Lite-Setup.exe` 为精简版，复用本机的 .NET 8 x64 和 Windows App Runtime 2（至少 2.5.1.0）。缺少依赖时请选择完整版。
   - 两个对应的 `*-Installer\` 目录包含各自的 MSIX、证书和安装卸载脚本。`SHA256SUMS.txt` 包含两份 EXE 和两份 MSIX 的校验值。

两版使用相同的应用身份和版本号。安装新版本可以覆盖升级，同版本不会切换安装方式。项目直接引用 WinUI 和 Runtime，打包时不生成额外的 ReadyToRun 映像。升级 Windows App SDK 时请一起核对组件版本、生成清单的最低运行时要求及实际包内容。

`Build-Installer.ps1` 的参数：

| 参数 | 说明 |
|---|---|
| `-Arch x64\|arm64\|x86` | 目标架构，默认 x64。安装程序脚本目前只允许 x64 兼容的系统。 |
| `-CertThumbprint <指纹>` | 签名证书指纹，默认取 `packaging\OtpClipboard-Dev.cer` 的指纹。 |
| `-NoBuild` | 跳过构建，直接签名并打包已有的 MSIX。 |

## 签名证书

MSIX 必须用证书签名，并且证书主题必须与清单中的 `Publisher`（当前为 `CN=AppPublisher`）一致。

仓库里只有公钥证书 `packaging/OtpClipboard-Dev.cer`，对应的私钥只在维护者的电脑上，**私钥绝不能提交到仓库**（`.gitignore` 已排除 `*.pfx` 等文件）。所以：

- 普通贡献者不需要证书，用 `scripts\Restart-Dev.ps1` 或 Visual Studio 调试即可，开发模式不需要签名。
- 想自己生成安装程序的人，需要一张自己的证书：

  ```powershell
  # 生成自签名证书（主题必须与清单的 Publisher 一致），存放在当前用户的证书库
  $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=AppPublisher' -KeyUsage DigitalSignature `
      -FriendlyName 'OtpClipboard 开发证书' -CertStoreLocation Cert:\CurrentUser\My `
      -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
  # 导出公钥证书，替换 packaging\OtpClipboard-Dev.cer
  Export-Certificate -Cert $cert -FilePath .\packaging\OtpClipboard-Dev.cer
  ```

  用不同证书签名的包，与官方发布的包不能互相升级，需要先卸载。

正式分发时，最好换成受信任 CA 签发的代码签名证书，或者发布到 Microsoft Store。这样用户不需要导入自签名证书，安装程序也不会再被 SmartScreen 拦截。

## 安装程序做了什么

安装程序源文件在 `packaging/`：

- `OtpClipboard.iss`：Inno Setup 脚本，简体中文向导。安装程序以管理员权限运行，先用 `certutil` 把证书导入“本地计算机 → 受信任人”，再以当前用户的身份运行 `Install.ps1` 安装 MSIX。MSIX 是按用户安装的。
- `Install.ps1`：检查并安装 Windows App Runtime。如果系统里有开发模式注册的版本，先移除它并保留本地数据。最后安装或升级应用，不会降级。
- `Uninstall.ps1` / `卸载.cmd`：卸载应用，并可选删除测试证书。
- `ChineseSimplified.isl`：来自 Inno Setup 官方仓库的非官方简体中文翻译。

安装程序不生成自己的卸载程序。应用已经作为 MSIX 出现在“设置 → 应用”里，再加一个卸载项，列表中会出现两个同名条目。

## 手动安装

在管理员 PowerShell 中，进入脚本版安装目录执行：

```powershell
Import-Certificate -FilePath .\OtpClipboard-Dev.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Add-AppxPackage -Path .\OtpClipboard_<版本>_x64.msix -DependencyPath .\Microsoft.WindowsAppRuntime.2.msix
```

## 手动打包 MSIX

```powershell
$winapp = "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools.winapp\0.7.0\tools\win-x64\winapp.exe"
& $winapp package .\src\OtpClipboard\OtpClipboard.csproj -c Release --arch x64 --no-sign --output .\OtpClipboard.msix
& $winapp tool signtool sign /fd SHA256 /sha1 <证书指纹> .\OtpClipboard.msix
```

已知问题：

- `dotnet build -p:GenerateAppxPackageOnBuild=true` 在 .NET 9 SDK 上会报 MSB4018，原因是打包任务缺少 `System.Security.Permissions`。请改用上面的 `winapp` 流程。
- 清单中 `<Application>` 以外的位置（例如开机自启扩展）不能使用 `$targetnametoken$` 占位符，要写实际的文件名 `OtpClipboard.exe`，否则 MakeAppx 校验失败。
- 加 `--self-contained` 可以把 Windows App SDK 一起打进包里，安装时不用再装运行时，代价是包会大约多出 30 MB。
