<div align="center">
  <img src="src/OtpClipboard/Assets/Square150x150Logo.scale-200.png" width="96" alt="验证码剪贴板图标" />
  <h1>验证码剪贴板</h1>
  <p><strong>手机收到验证码，电脑直接 Ctrl + V。</strong></p>
  <p>OtpClipboard · Windows 桌面效率小工具</p>
  <p>
    <a href="https://github.com/wzp100/OtpClipboard/actions/workflows/ci.yml"><img src="https://github.com/wzp100/OtpClipboard/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
    <img src="https://img.shields.io/badge/Windows-10%201809%2B-0078D4?logo=windows" alt="Windows 10 1809 或更高版本" />
    <img src="https://img.shields.io/badge/.NET-8-512BD4?logo=dotnet" alt=".NET 8" />
    <img src="https://img.shields.io/badge/Release-v1.2.0-22A06B" alt="最新版本 v1.2.0" />
    <a href="LICENSE"><img src="https://img.shields.io/badge/License-MITNC--1.0-22A06B" alt="MITNC-1.0 许可证" /></a>
  </p>
  <p><a href="#快速上手">快速上手</a> · <a href="#隐私与数据">隐私说明</a> · <a href="docs/development.md">开发指南</a> · <a href="CONTRIBUTING.md">参与贡献</a></p>
</div>

---

在 Windows 同时接收多台手机的通知。比如工作手机只允许指定应用自动复制验证码，私人手机保留手动复制。处理都在本地完成，无需邮箱账号、密码或云服务。

Windows 版支持 iPhone 蓝牙 ANCS、蓝牙 MAP 短信、安卓伴侣及 Windows 通知。可以只开其中一个，也可以组合使用。电脑端默认接收微软“手机连接”。

[协议支持与实测范围](docs/protocol-support.md) · [已有产品和复用取舍](docs/product-comparison.md)

## 能做什么

| 功能 | 使用体验 |
| --- | --- |
| 自动识别 | 支持 4–8 位数字验证码，以及“验证码 / 动态码 / OTP / verification code”等中英文关键词 |
| 按设备处理 | 可选自动复制、手动复制或仅收通知，可按应用和通知类别限制范围 |
| 一台手机一张卡片 | 合并同一设备的直连渠道，显示备注、型号、连接状态及可用电量 |
| 可选媒体服务 | 发现并授权后可启用 iPhone 音乐控制，支持的电脑可手动开启蓝牙音频接收 |
| 光标旁提示 | 显示 8 秒，点击填入；特殊输入框可手动粘贴 |
| 常驻托盘 | 收起窗口后继续监听，按 **Ctrl + Alt + O** 唤回 |
| 开机自启 | 可选择登录 Windows 后自动后台运行 |
| 处理记录 | 查看已复制、未匹配、已过滤或失败；磁盘只保存状态与时间 |

> 文档中的验证码均为虚构示例。

## v1.2.0 更新

- 在 **匹配规则** 页编写 .NET 正则，限定渠道和应用，拖动调整优先级。全局和设备限制优先，首条匹配成功的规则生效。
- 支持测试、启用和停用、恢复默认及 JSON 导入导出。可从已发现的应用中勾选包名，也可手动填写。
- Windows x64 提供完整版与精简版，两版功能一致。

详见 [v1.2.0 发布说明](docs/releases/v1.2.0.md)。

## 工作流程

```mermaid
flowchart LR
    A[手机通知] --> B[微软手机连接]
    B --> C[Windows 通知中心]
    C --> D[常驻后台进程]
    A --> I[iPhone 蓝牙直连]
    I --> D
    A --> J[蓝牙 MAP 或安卓伴侣]
    J --> D
    D --> N[统一通知总线]
    N --> R[设备、来源和类别过滤]
    R --> E[可选验证码识别和去重]
    R --> V[内存记录及来电状态]
    E --> F[本机剪贴板]
    F --> G[Ctrl + V 或点击浮窗]
    D -. 按需启动 .-> H[WinUI 主界面]
```

多个来源可同时启用。Windows 通知支持手动扫描，蓝牙只处理订阅后新增的通知。成功复制后，90 秒内其他订阅收到的相同验证码会被跳过。

后台进程只创建原生消息窗口，不需要常驻 WinUI 页面。点击托盘、打开应用或按 **Ctrl + Alt + O** 时再启动界面进程；关闭界面不会停止监听。

## 快速上手

### 蓝牙直连和设备管理

按[开发指南](docs/development.md)运行当前源码。在 **设备 → 蓝牙设置** 中配对手机，回到 **设备 → 添加设备**。添加后点 **设备服务** 开启需要的项目。选择器只列出 Windows 已配对的设备，重新打开会刷新。请核对名称、图标和地址尾号，只选择自己的手机。

| 渠道 | 手机端操作 | 可用信息 |
| --- | --- | --- |
| iPhone 蓝牙直连 | 在 **设置 → 蓝牙 → 电脑旁的 ⓘ** 允许共享系统通知 | 新通知的应用标识、标题、副标题和正文。型号和电量使用独立服务 |
| 蓝牙短信 MAP | 在手机上允许蓝牙消息访问 | 每 10 秒检查新短信。首次连接和重连时跳过已有短信，型号和电量取决于 Windows 提供的属性 |
| 安卓伴侣 | 安装或更新[伴侣应用](android/README.md)，授权后选择电脑和应用 | 所选应用的新通知，以及手机报告的厂商、型号和电量 |

蓝牙渠道无需 Windows 通知中心授权。系统隐藏的通知内容可能无法识别。邮件验证码来自可见的邮件应用通知，应用不要求邮箱账号或密码。

在 **设备** 页点铅笔设置这台电脑上的备注。留空恢复自动命名。**断开** 会停止这台手机在本应用中的所有服务，保留备注、订阅和规则。**移除设备** 还会清除本机配置，两者都保留 Windows 蓝牙配对。型号不可用时显示蓝牙名称，无法获取电量时显示“电量未知”。

### 工作手机自动复制，私人手机手动复制

1. 打开 **设置 → 全局规则**，允许自动复制并选择要接收的通知类型。全局设置决定所有渠道的权限上限。
2. 打开 **设备**，点工作手机的 **通知规则**，将允许触发复制的应用标识每行填一个，例如 `com.apple.MobileSMS`。只想允许 MAP 短信则填写 `map.sms`。全局和手机白名单同时生效，留空表示不增加限制。
3. 私人手机选择 **手动复制** 或 **仅收通知**。手动模式识别后在概览和记录里显示待复制项。仅收通知模式跳过验证码识别。**设置 → 保留通知摘要** 默认关闭，打开后仅在本次运行的内存中保留部分数字遮挡的摘要，关闭即移除摘要。

Windows 转发经常只能辨别电脑端发送应用，无法可靠确定原手机或原应用。因此 **Windows 通知 → 通知规则** 的复制权限还会受所有已添加手机中最严格的复制模式限制，包括已断开的手机。Windows 本地应用也遵循这一限制。手机专用的应用和分类筛选只对直连生效。Windows 通知识别为“其他”，需要另外按电脑端发送应用筛选。依赖按手机隔离的用户可以直接停用 Windows 渠道。

### 检查设备服务

在 **设备 → 添加设备** 选中已配对手机，点击 **仅检测** 可以先查询其服务目录，无需保存设备或订阅通知。已添加设备可点 **设备服务 → 重新检测**。新设备默认不开启通知、播放器或音频。已发现的服务仍需手机支持并授权。没有对应端点、访问受限、超时和设备不可达应分别排查。

- **音乐控制** 读取手机主动提供的播放器信息，在概览按手机显示支持的按钮。**接收音频** 只在主动开启后使用 Windows 接收手机声音，退出或断开后不自动恢复。
- **手机电量** 可单独开关标准 BAS 服务。Windows 或安卓伴侣也可能提供电量。**来电提醒** 依据允许接收的电话类通知更新，不读取通讯录。
- [ANS](https://www.bluetooth.com/specifications/specs/alert-notification-service-1-0/) 仅检测。即使发现 ANS，也可能只有提醒类别、短文本和数量。AVRCP、HFP 和 PBAP 同样只列出探测结果。

### 验证厂商互联应用

1. 在电脑和手机上配置厂商的通知同步，启用并授权本应用的 **Windows 通知** 渠道。保持 **仅识别手机连接和已选互联应用** 开启。
2. 进入 **设备 → 检测互联应用**，在手机上触发一条不含真实信息的测试提醒，保留电脑端通知并点 **刷新**。对照应用标识和时间，确认新出现的发送方。检测只列出当前通知中心里可识别的其他应用，不读取正文或修改已读状态。
3. 勾选信任的应用并保存。若启用了全局白名单，还需将该 Windows 应用标识加入白名单。再用一条新的虚构通知验证正文是否可读。勾选后该发送方的所有新通知都可参与识别，无法仅凭 Windows 发送方区分手机上的原始应用。

[小米妙享帮助第 5 问](https://pc.mi.com/xiaomishare_help)明确提到 Windows 通知中心。[荣耀智慧互联](https://www.honor.com/cn/support/content/zh-cn15886752/)和 [vivo 办公套件](https://www.vivo.com.cn/brand/news/detail?id=1098&type=3)也有电脑端通知功能。不同客户端和系统版本需分别验证。仅显示在厂商窗口内的消息或被系统隐藏的正文，无法通过 [Windows 通知监听接口](https://learn.microsoft.com/en-us/windows/uwp/design/shell/tiles-and-notifications/notification-listener)保证获取。

### 使用微软手机连接（可选）

- 应用包最低系统版本为 **Windows 10 1809**；实际使用还需满足微软“手机连接”对系统和手机的要求，建议使用 Windows 11。
- 以 iPhone 为例：先与“手机连接”完成配对，再在 **设置 → 蓝牙 → 已连接电脑 → 共享系统通知** 中开启通知共享。
- 确认手机通知能出现在 Windows 通知中心。仅出现在“手机连接”应用内的内容，工具无法读取。

### 安装或从源码运行

首次安装或离线使用请选择 [Windows x64 完整版](https://github.com/wzp100/OtpClipboard/releases/download/v1.2.0/OtpClipboard-1.2.0.0-Setup.exe)。已装 .NET 8 x64 和 Windows App Runtime 2 x64（至少 2.5.1.0）的电脑可选 [Windows x64 精简版](https://github.com/wzp100/OtpClipboard/releases/download/v1.2.0/OtpClipboard-1.2.0.0-Lite-Setup.exe)。[Releases](https://github.com/wzp100/OtpClipboard/releases) 提供更新日志和 SHA-256 校验文件。

安装后可先点击“设置 → 预览悬浮提示”，用虚构值 `246810` 检查提示效果。预览不会复制验证码。

安装包名称为 `OtpClipboard-<版本>-Setup.exe`。当前打包方案采用自签名证书，安装时需管理员权限导入到“本地计算机 → 受信任人”。Windows 可能显示未知发布者提示；请先核实来源。详细步骤见 [打包与安装说明](docs/packaging.md)。

如果 Release 标签页只显示标题或一直空白，可直接使用上面的安装包链接，并尝试刷新页面、更换网络或在 GitHub 页面链接末尾加 `?`。GitHub 前端偶尔会遇到 CDN 或缓存加载异常，具体资源链接不依赖该页面渲染。

### Windows 通知授权

1. 当前源码在 **设备 → Windows 通知** 中点击 **启用** 或 **授权**。旧版安装包在首页点击 **授权通知访问**。
2. 授权成功后自动监听；后续启动会检查授权并恢复监听。
3. 收到验证码后，在目标输入框按 **Ctrl + V**，或点击光标旁的提示。

> 识别到验证码会覆盖当前剪贴板内容。浮窗填入受目标窗口权限和输入框类型影响，管理员窗口或特殊控件可能需要手动粘贴。

## 隐私与数据

| 数据 | 如何处理 |
| --- | --- |
| 通知正文与来源摘要 | 仅用于当前运行期间的识别和界面展示，不写入历史文件 |
| 验证码 | 仅保留在当前进程内存和当前剪贴板中，不写入应用历史文件 |
| 磁盘历史 | 最多 200 条，仅保留处理分类 `Kind` 和时间 `Time` |
| 旧版历史 | 新版首次读取成功后，立即移除旧文件中的验证码、标题和正文等字段 |
| 剪贴板历史与同步 | 写入时关闭 Windows 剪贴板历史与跨设备漫游选项 |
| 网络 | 应用没有联网功能、遥测或远端识别服务 |

本地文件位于 `%LOCALAPPDATA%\Packages\<包系列名>\LocalState\`。`preferences.json` 保存设置、匹配规则、白名单、所选设备的 Windows 标识与备注。`notification-history.json` 保存状态和时间。点击“清空记录”会清空内存记录与该历史文件。

应用发现默认开启，`observed-apps.json` 仅保存最近发现的 128 个渠道与应用标识组合，包括收到后被过滤的来源。可在“匹配规则”页关闭发现或清空列表。导出文件包含规则中选定的应用标识，不包含自动发现列表。

Windows 通知权限属于系统级授权。默认按“手机连接”的包身份过滤其他来源；关闭来源筛选后会检查其他应用通知。退出应用会停止监听，但不会自动清除当前剪贴板。第三方剪贴板工具仍可能读取当前内容。

应用使用按当前用户隔离的本机命名管道传递状态，消息长度上限为 256 KiB，不包含联网通道。

仓库排除本机截图、日志、用户设置、历史记录、签名私钥和环境文件。安全问题处理方式见 [SECURITY.md](SECURITY.md)。

## 常见问题

<details>
<summary>一直显示监听中，却没有记录？</summary>

先检查 Windows 通知中心是否收到手机通知，再检查手机通知共享、“手机连接”的实际连接状态和应用通知权限。检测到“手机连接”进程不代表手机已经连上。
</details>

<details>
<summary>为什么只看到“已过滤”？</summary>

请查看记录中的过滤原因。Windows 默认只接收微软手机连接和明确选择的互联应用。使用厂商软件时先通过“检测互联应用”核对并选择发送方，再检查设置中的全局白名单。
</details>

<details>
<summary>重启后为什么不能复制旧记录里的验证码？</summary>

为避免验证码落盘，历史文件只保留处理状态和时间。重新复制只适用于本次运行期间识别的验证码。
</details>

<details>
<summary>是否支持所有短信、所有手机？</summary>

各渠道都依赖手机系统授权、协议支持、可读取文本和识别规则。不能保证覆盖所有机型、短信格式或自定义输入框。
</details>

## 开发与维护

需要 .NET 8/9 SDK、Windows SDK 和 WinUI 构建环境；详细环境要求见 [开发指南](docs/development.md)。本应用依赖 MSIX 包身份，直接双击编译目录中的 EXE 不等于完成部署。

```powershell
# 运行跨平台的纯逻辑测试
dotnet test tests/OtpClipboard.Core.Tests -c Release

# 在 Windows 上构建 x64 应用
dotnet build src/OtpClipboard/OtpClipboard.csproj -c Release -p:Platform=x64

# 构建、注册开发包并验证窗口启动
powershell -ExecutionPolicy Bypass -File .\scripts\Restart-Dev.ps1
```

```text
src/
  OtpClipboard.Core/           # 设备会话、通知总线、识别、媒体和来电状态
  OtpClipboard.Transport/      # 共享蓝牙连接、设备枚举和 OBEX 传输
  OtpClipboard.Drivers/        # Windows、苹果、蓝牙和安卓伴侣驱动
  OtpClipboard/
    Api/                      # 后台快照、控制命令与本机命名管道
    Background*.cs            # 常驻消息泵与 STA 任务调度
    Views/                    # 页面与窗口，历史展示逻辑单独拆分
    Services/                 # 通知监听、剪贴板、持久化、手机连接、开机自启
    Desktop/                  # 托盘、快捷键、浮窗与 Win32 接口
android/                     # 安卓伴侣应用
tests/                       # xUnit 回归测试
scripts/                     # 构建、调试与发布前隐私检查
packaging/                   # MSIX 安装与签名脚本（不含私钥）
docs/                        # 架构、开发、打包与隐私说明
```

欢迎提交 Issue 或 Pull Request。请阅读 [贡献指南](CONTRIBUTING.md)、[架构说明](docs/architecture.md)、[更新日志](CHANGELOG.md)。提交截图和复现材料前，请移除真实短信、验证码、账号和手机号。

## 许可

本项目使用 [MITNC-1.0 (No Claude)](LICENSE)。
