# 架构说明

## 模块边界

`OtpClipboard.Core` 仅依赖 .NET。协议的纯解析逻辑在驱动和传输项目的 `net8.0` 目标下也能独立测试。`*.Windows.cs` 只为 Windows 目标编译。主程序使用 MSIX 包身份，在清单中声明蓝牙和 Windows 通知能力。Windows 通知访问仍须用户授权，蓝牙直连无需授权读取 Windows 通知。

```mermaid
flowchart TB
    UI[WinUI 3 设备、概览、记录和设置] <--> IPC[当前用户管道]
    IPC <--> BG[后台 NotificationMonitorService]
    BG --> S[每台手机一个 DeviceSession]
    BG --> R[DriverRegistry]
    S --> R
    R --> F[AMS、BAS、A2DP]
    R --> C[ANCS、MAP、伴侣、Windows]
    F --> T[BluetoothConnections 按端点共享连接]
    C --> T
    C --> N[各通知渠道独立订阅]
    N --> H[NotificationHub 串行投递]
    H --> B[NotificationBus 设备规则、应用、类别、更新与撤销]
    B --> A[来电提示]
    B --> P[NotificationPipeline]
    P --> O[可选的 OtpNotificationProcessor]
    P --> M[MonitorHistory]
    O --> M
    O --> W[剪贴板与悬浮提示]
    M --> D[磁盘仅保存分类和时间]
```

### 设备和驱动

- `DeviceInventory` 将已选的 Windows 配对端点映射到本机设备 ID。如果容器标识非空且恰有一个 BLE 和一个经典蓝牙端点，才关联为一台手机。已分开配置的设备不自动合并。重配对时不把旧权限转给其他端点。设备备注不会改变系统配对。
- `DeviceProfile` 保存端点、备注、服务选择、断开状态和可选通知规则。老版本的单项订阅及多项 `Subscriptions` 在加载时迁移。设备独立于通知驱动存在，关闭最后一个渠道仍保留设备。音频接收不写入配置。
- `SharedConnectionPool` 共享同一端点的异步打开任务。各驱动独立租用、订阅和取消，最后一个引用释放时关闭。RFCOMM 数据流和 GATT 特征回调由各自服务持有。
- `DeviceSession` 管理探测、设备信息、BAS、AMS 和音频状态。电量和音乐失败按 5 到 60 秒的间隔重试。音频接收关闭后需要用户再次开启。启停服务时保留其他服务的连接。电话状态由 `CallNotifications` 从允许的通知推导，通话和通讯录驱动接口预留。

### 通知与验证码

1. `DriverRegistry` 为每组驱动标识和配对端点创建独立的 `NotificationSubscription`。实时与手动扫描共用队列，最多等待 200 条，满时丢弃最早的待处理项。停止后取消旧会话并忽略迟到的回调。
2. `NotificationHub` 附加渠道和端点身份。不同渠道通过同一把异步锁串行投递，手动复制也使用这把锁。媒体和电量不经过此队列。
3. `NotificationBus` 先处理驱动过滤、全局规则及设备规则，再向订阅者分发。来源、设备、通知 ID 确定生命周期，内存只保留最近 512 个键和指纹。相同版本跳过，更新沿用记录 ID。撤销和更新后不再符合白名单的消息会使旧记录失效。
4. `NotificationPipeline` 仅在显式启用时生成部分数字遮挡的内存摘要。仅收通知模式不提取验证码。手动模式等待点击，自动模式由 `OtpNotificationProcessor` 按正文、副标题、标题依次识别。成功复制后 90 秒内跳过其他渠道的相同验证码，失败可重试。每个可复制的记录版本都有独立的临时 `CopyId`，旧按钮无法复制更新后的内容。
5. 全局和单设备白名单、类别取交集。验证码模式取较严格的一项。由于 Windows 通知通常没有原手机的可验证身份，Windows 复制权限同时受全局、Windows 和所有已添加手机的复制模式限制。手机的原应用标识不可用时只能按 Windows 发送者筛选。
6. `MonitorHistory` 在内存中保留最多 200 条记录。只将分类和时间交给 `HistoryArchive`。复用单条运行期记录 ID 进行替换、删除，不向磁盘写入通知 ID、验证码、播放器信息或通知正文。清空应用记录不删除系统原通知，也不会抹除剪贴板。

### 增加驱动

在 `OtpClipboard.Drivers` 实现适用的 `IDeviceDriver` 子接口，通过 `DriverRegistry` 集中注册。通知渠道通过 `NotificationSink` 发布统一事件、连接状态和设备信息，必要时实现授权及扫描接口。协议解析器不引用剪贴板或 UI。新增驱动应覆盖权限拒绝、单独停止、重连、错误和迟到数据。跨平台测试使用模拟设备，避免在测试中向真实手机发送控制命令。

## 模块位置

| 位置 | 职责 |
| --- | --- |
| `src/OtpClipboard.Core/Devices/` | 设备模型、配对关联、会话与服务契约。 |
| `src/OtpClipboard.Core/Notifications/` | 规则、统一事件、订阅队列、渠道管理和记录。 |
| `src/OtpClipboard.Core/Processing/` | 通知总线和处理流程。 |
| `src/OtpClipboard.Core/Otp/` | 验证码识别和复制去重。 |
| `src/OtpClipboard.Core/Media/` 与 `Telephony/` | 播放器状态和来电提示。 |
| `src/OtpClipboard.Transport/` | 蓝牙设备、共享连接、GATT、SDP 和 OBEX。 |
| `src/OtpClipboard.Drivers/` | 注册中心、ANCS、AMS、BAS、MAP、A2DP、安卓伴侣和 Windows 适配。 |
| `android/` | 用户授权通知后经蓝牙转发所选应用的事件。 |
| `src/OtpClipboard/Views/MainPage.*.cs` | 设备选择、服务、通知规则、媒体和 Windows 发送方。 |
| `src/OtpClipboard.Core/HistoryArchive.cs` | 历史文件的白名单脱敏、旧格式兼容与数量限制。 |
| `src/OtpClipboard.Core/ErrorText.cs` | 把异常转换成处理记录里显示的中文说明。 |
| `src/OtpClipboard/App.xaml.cs` | 进程入口：默认运行后台，`--ui` 按需启动 WinUI。 |
| `src/OtpClipboard/BackgroundController.cs` | 后台生命周期、原生消息泵、托盘与 UI 启停。 |
| `src/OtpClipboard/BackgroundDispatcher.cs` | 后台 STA 任务队列，承接 WinRT、管道和窗口回调。 |
| `src/OtpClipboard/Api/` | 当前用户命名管道、请求协议、快照和 UI 客户端。 |
| `src/OtpClipboard/AppController.cs` | UI 进程的后台状态适配器与窗口生命周期。 |
| `src/OtpClipboard/Views/MainWindow` | 按需创建的窗口、尺寸与标题栏。 |
| `src/OtpClipboard/Views/MainPage.xaml.cs` | 页面交互；所有状态读写经 `AppController`。 |
| `src/OtpClipboard/Views/MainPage.History.cs` | 后台快照的筛选、摘要与展示。 |
| `src/OtpClipboard/Services/ClipboardService.cs` | 写入剪贴板，被其他程序占用时自动重试。 |
| `src/OtpClipboard/Services/NotificationHistoryStore.cs` | 处理记录的读取和原子写入。 |
| `src/OtpClipboard/Services/NotificationMonitorService.cs` | 装配驱动、订阅、处理器与历史组件，提供后台控制入口。 |
| `src/OtpClipboard/Services/AppPreferences.cs` | 用户设置（直连设备标识、只处理手机连接、显示浮窗、收起到托盘）。 |
| `src/OtpClipboard/Services/StartupService.cs` | 开机自启动，基于 MSIX `StartupTask`。 |
| `src/OtpClipboard/Services/PhoneLinkService.cs` | 检测“手机连接”是否安装和运行，打开“手机连接”。 |
| `src/OtpClipboard/Desktop/DesktopIntegration.cs` | 托盘图标、Ctrl+Alt+O 快捷键、输入框旁的验证码浮窗和点击填入。 |
| `src/OtpClipboard/Desktop/NativeMethods.cs` | 上面用到的 Win32 P/Invoke 声明。 |

界面依赖 `AppController` 和本机管道，只有设备选择和用户发起的“仅检测”会从界面查询配对信息与服务目录。常驻后台管理订阅、剪贴板和服务连接。协议驱动依赖传输层和核心契约，核心不依赖 Windows。

## iPhone 蓝牙直连

设备列表通过非空设备容器 ID 关联经典蓝牙和 BLE 端点，优先显示用户备注、型号，再回退到同一设备的经典蓝牙名称，连接仍使用 BLE 标识。选择已配对的 iPhone 后，后台按 [ANCS 规范](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/Specification/Specification.html) 先订阅 Data Source，再订阅 Notification Source。两个订阅都成功才报告已连接。UI 在收到命名事件后读取最新快照。

每次连接跳过已有通知。按会话跟踪最近 512 次 UID 版本，接收新增、修改和撤销，抛弃已过期的读取结果。最多排队 64 条，队列满时丢弃最早的待处理项。一次请求一条通知的标题、正文、应用标识和副标题，完整组包后交给统一处理器。达到请求字节上限的文本字段跳过识别，避免复制被截断的数字。

设备信息与通知分开处理。探测后按需读取型号。BAS 独立订阅推送，不支持推送时每两分钟读取一次。安卓伴侣通过独立数据帧上报厂商、型号和电量。纯 MAP 依赖 Windows 的配对元数据。断开时清除订阅中的电量，取消会话后忽略迟到的数据。

断线、服务变化或等待分片超时会结束本次会话。重试间隔从 5 秒逐步增加到 60 秒，成功订阅后重置。切换来源、停止监听或退出时取消当前订阅任务及待处理请求。

## 设备能力检测

`BluetoothCapabilityProbe` 仅对用户选定的配对端点查询服务目录。配对列表里同一个非空容器恰好有一个经典和一个低功耗端点时，才允许联合检测。两侧各有 15 秒超时，关闭弹窗取消检测。GATT 查询检查 [ANCS](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/Specification/Specification.html) 和 ANS（0x1811），RFCOMM 查询 MAP 的消息访问服务器（0x1132）。编号见[蓝牙联盟分配表](https://www.bluetooth.com/wp-content/uploads/Files/Specification/HTML/Assigned_Numbers/out/en/Assigned_Numbers.pdf)。只有成功枚举后缺少该服务才显示“本次未发现”。分享状态另取该设备的活动订阅，不将服务发现当作接收成功。

各协议的实现程度、真机检查结果、安卓伴侣与第三方互联接入方式见[设备服务与兼容性](protocol-support.md)。

## Windows 通知的处理流程

1. `UserNotificationListener.NotificationChanged` 在后台进程触发，`WindowsNotificationDriver` 将后续工作调度到后台 STA。
2. 实时新增事件按通知 ID 和指纹处理更新，系统移除事件撤回对应记录。手动扫描跳过最近 512 个已见 ID。
3. 先用 `NotificationSource` 判断应用身份。开启来源限制时，仅放行微软手机连接和 `WindowsRelays` 中明确选择的 Windows 发送方。优先使用包系列名，缺失时使用 AUMID，忽略大小写精确比较。其他来源不读取正文。通过来源限制后仍需经过统一应用白名单。
4. 按规则区分仅收通知、手动复制和自动复制。需要识别时才调用 `OtpParser.Extract`。
5. 自动模式或用户手动复制时由 `ClipboardService` 写入剪贴板。如果通知是 2 分钟内产生的，再通过 `DesktopIntegration` 在输入框旁显示浮窗；手动扫描到的旧通知只复制，不弹浮窗。
6. 写入一条 `MonitorRecord`。后台把它记入内存，并将处理分类与时间原子写入历史文件。
7. UI 需要时通过命名管道取一份快照，并在 UI 线程转换为可绑定的 `EventItem`。UI 使用后台持有的命名互斥量阻塞等待进程退出，不再定时连接管道探测存活；关闭 UI 后，快照与后台监听均保持可用。

`ListSenders` 在已启用 Windows 渠道且已有通知权限时按需查询当前 Toast 的发送方、标识和时间。它不读取文本、不写历史、不改变驱动去重集合。弹窗只将用户明确保存的应用标识通过 `SetWindowsRelays` 写入本地设置。显示名称和检测时间不落盘。

## 进程与线程边界

```mermaid
flowchart LR
    Notify[系统通知事件] --> BG[后台 STA]
    ANCS[iPhone 蓝牙事件] --> BG
    BG --> Pipe[当前用户命名管道]
    Pipe --> UI[按需 UI 进程]
    UI --> Command[控制请求]
    Command --> Pipe
    BG --> Desktop[托盘 / 快捷键 / 浮窗]
```

- 后台进程随登录、托盘或首次启动常驻，只创建原生隐藏窗口，不创建 WinUI 控件。
- UI 进程由托盘、应用入口或快捷键按需启动。关闭最后窗口后 UI 进程退出，后台继续监听。
- 管道使用 `PipeOptions.CurrentUserOnly`，单条消息上限 256 KiB，不暴露网络端口。
- WinRT 回调、异步续体和管道触发的桌面操作都回到后台 `BackgroundDispatcher` 的单一 STA 线程，避免跨线程创建或操作窗口对象。
- 原生消息泵必须先分发已排队的 `WM_*` 消息，再等待新的任务唤醒句柄；否则消息队列一直非空，空转 CPU。

## 验证码提取规则

规则由 `OtpParser` 实现，`tests/OtpClipboard.Core.Tests` 覆盖了每一条：

- 验证码是 4–8 位 ASCII 数字，前后不能紧挨任何数字，包括全角数字和其他文字的数字。这样不会从发送方的长号码里截出一段。
- 先在全文中找“关键词之后、相隔不超过 24 个非数字字符”的验证码。找不到时，再找“关键词之前、相隔不超过 12 个非数字字符”的验证码。
- 输入为空、超过 16,384 个字符，或正则匹配超时（250 毫秒）时，返回空。
- 摘要（`Preview`）：合并空白，把每段 4–8 位数字遮挡成“首两位 + • + 末两位”，默认截断到 120 字，内存通知摘要指定 160 字。省略号计入长度。

修改规则时，请先在测试中加入能说明问题的用例。

## 本地数据

保存在包的 `LocalState` 目录（`%LOCALAPPDATA%\Packages\<包系列名>\LocalState\`）：

| 文件 | 内容 |
|---|---|
| `preferences.json` | 用户设置 |
| `notification-history.json` | 最近 200 条处理分类与时间（仅 Kind / Time） |

两个文件都是串行写入同目录临时文件，再替换原文件，避免写到一半损坏。历史文件在 Core 层进行白名单校验，只接受已知分类和规定格式的时间。旧版文件中的 Code、Title、Detail 等字段被忽略，并在成功加载后立即重写移除。验证码与通知摘要只留在后台进程内存，并通过按需快照显示在 UI；重启后旧记录不能重新复制。

新增历史字段前必须先评估隐私边界，并补充 HistoryArchiveTests。剪贴板写入禁用 Windows 历史和漫游；应用不自动清除当前剪贴板，也无法控制第三方剪贴板管理器。

## 桌面集成的设计约束

`DesktopIntegration` 直接用 Win32 实现，没有用 WinForms 或 WPF：

- 浮窗设置了 `WS_EX_NOACTIVATE`，显示时不会抢走输入框的焦点。
- “点击填入”通过 `SendInput` 实现。浮窗显示期间会监听前台窗口和焦点的变化；发送前如果发现目标窗口变了，就放弃填入，只保留“已复制”提示。
- 托盘图标会在 Explorer 重启后（`TaskbarCreated` 消息）重新注册。托盘不可用时，主窗口不会被隐藏。
- 托盘、快捷键和浮窗由后台 STA 持有；关闭 WinUI 窗口不会销毁它们。
- 所有桌面方法必须在后台 STA 调用，进程退出时显式销毁隐藏宿主窗口、托盘图标与浮窗资源。
