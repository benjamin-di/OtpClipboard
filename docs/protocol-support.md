# 设备服务与兼容性

当前源码面向多台手机共用一台 Windows 电脑的场景。本文区分服务目录、实际连接和端到端验证。某项显示“已发现”说明本次查询可以看到服务，可能还需授权或客户端配合。

## 可选择的服务

| 服务 | 当前实现 | 仍要核实的条件 |
| --- | --- | --- |
| iPhone ANCS | 订阅新通知、更新和撤销，连接中断后退避重试。 | 在手机上允许共享系统通知。锁屏预览、应用设置和系统限制可能让文本为空。 |
| 蓝牙 MAP | RFCOMM 和 OBEX 访问收件箱，连接时建立基线，每 10 秒检查新短信。安卓或 iPhone 发现服务后可选。 | 需要消息访问授权。仅解析可读的 GSM 和 CDMA 短信。当前未实现 MMS、邮件或聊天推送。 |
| 安卓伴侣 | 已配对的加密蓝牙连接。用户在手机上勾选应用，支持更新、撤销和电量上报。 | 依赖通知访问、蓝牙和后台运行。[Android 15 及以上可能隐去验证码](https://developer.android.com/about/versions/15/behavior-changes-all#otp-redaction)。应用只处理系统实际交付的文本。 |
| Windows 通知 | [通知监听器](https://learn.microsoft.com/en-us/windows/uwp/design/shell/tiles-and-notifications/notification-listener)接收手机连接、选定互联应用或本地应用的 Toast。可手动扫描。 | 必须有通知访问权限。应用内部私有窗口的消息未必进入通知中心。通常只能识别电脑端发送者。 |
| BAS 电量 | 单独读取或订阅电池服务。无法订阅但可读时每两分钟刷新。 | Windows 设备属性或伴侣也可能提供电量。未知电量不显示为 0%。 |
| [Apple AMS](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleMediaService_Reference/Specification/Specification.html) | 订阅播放器、歌曲和状态，按照当前可用命令启用播放、暂停、切歌和音量。 | 需要设备和播放器支持。每台手机独立发送命令。未在本次真机检查中控制播放器。 |
| [Windows A2DP 音频接收](https://learn.microsoft.com/en-us/windows/apps/develop/media-playback/enable-remote-audio-playback) | 通过系统 AudioPlaybackConnection 接收手机声音，手动开启，仅限本次会话。 | 需要 Windows 10 2004 或以上版本、匹配的系统音频端点和手机端许可。本次未切换播放路由。 |
| 来电提醒 | 来自已授权 ANCS 或伴侣的来电、未接来电通知，撤销或断线时更新。 | 受应用、类别及通知可见性限制。未提供拨号、接听或录音。 |

### iPhone 实际传送哪些字段

按照 [Apple ANCS 规范](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/Specification/Specification.html)及其[字段附录](https://developer.apple.com/library/archive/documentation/CoreBluetooth/Reference/AppleNotificationCenterServiceSpecification/Appendix/Appendix.html)，事件头和应请求返回的属性是分开的。

| 信息 | 协议提供 | 本应用如何使用 |
| --- | --- | --- |
| 事件头 | 事件类型、标志、类别、同类数量、通知 UID | 按连接和 UID 跟踪新增、修改、移除。跳过连接前已有的消息，识别类别。未展示同类计数。 |
| 通知文本属性 | 应用标识、标题、副标题、消息 | 请求以上四项。标题和副标题各限 256 字节，消息限 2048 字节。达到请求上限的文本不参与识别。 |
| 其余通知属性 | 消息长度、日期、正向和负向操作文字 | 目前不请求，界面时间取电脑接收时间。未代替用户执行通知操作。 |
| 应用属性 | 应用显示名称 | 需另发应用属性请求，目前使用应用标识进行筛选。 |
| 型号、厂商、电量 | 分属设备信息和电池服务 | 与通知独立获取。蓝牙地址仅作连接线索，界面最多显示尾号。 |

设备名可能因 Windows 采用不同的蓝牙端点而不同。本机观察到同一容器的 BLE 名称为一串字母数字，而经典蓝牙名称与 GATT 设备名相同。应用按本机备注、实际报告的型号、可用蓝牙名称依次显示。没有依据把这类字符串认定为 MAC、字符编码错误或某一种系统隐私算法。

## 本次真机检查

2026 年 12 月 15 日使用本机已配对、已订阅的两台手机。未采集通知正文或真实验证码作为测试样本。

| 设备 | 同时在线的服务 | 另行可见的服务 | 不能据此推出的结论 |
| --- | --- | --- | --- |
| iPhone 17 | ANCS 订阅成功，BAS 读到电量，设备信息可读 | AMS、MAP、A2DP、AVRCP、HFP、PBAP。此次未发现 ANS。 | 未验证 MAP 短信、音乐指令、音频接收和通讯录访问。 |
| HUAWEI Mate 40 Pro | MAP 已连接并建立收件箱基线 | A2DP、AVRCP、HFP、PBAP。此次 BLE 查询不可达。 | 无法从本次 BLE 失败判断是否支持 ANS 或 BAS。未验证短信投递、安卓伴侣和媒体操作。 |

两台都能在 Windows 中唯一匹配到系统音频端点。应用未接管音频或通话。以上结果仅代表这次配对和授权组合，不外推到同一品牌的其他设备。

## 探测与复用范围

- [蓝牙 ANS](https://www.bluetooth.com/specifications/specs/alert-notification-service-1-0/) 仅探测。它可以携带类别、数量和有限文字。不能保证邮件正文或验证码可见。
- AVRCP、HFP、PBAP 仅通过 SDP 服务类别探测。[Windows 支持的蓝牙配置文件](https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/general-bluetooth-support-in-windows/)和第三方程序可以按设备调用的接口应分别验证。当前不向整个 Windows 会话模拟媒体按键，不获取联系人。
- [KDE Connect](https://kdeconnect.kde.org/)、[小米互联](https://pc.mi.com/xiaomishare_help)、[荣耀智慧互联](https://www.honor.com/cn/support/content/zh-cn15886752/)、[vivo 办公套件](https://pc.vivo.com.cn/suite)和 [OPPO 跨屏互联](https://www.oppo.com/cn/smartphones/series-reno/reno15c/)均可通过“设备 → 检测互联应用”核对是否有 Windows 发送方。核对顺序为发送方出现、正文可读、虚构通知可识别。未接入专有协议，未逐厂商实测。
- 伴侣目前只使用已配对蓝牙。局域网加密通道属于可选扩展。当前版本不启动网络监听，不要求邮箱、云服务或额外系统角色。[Android 电脑伴侣角色](https://source.android.com/docs/core/permissions/android-roles)有系统授予条件，不能作为普通应用的默认前提。

## 车机路线

[CarPlay 车机系统](https://developer.apple.com/carplay/)和 [iAP2](https://mfi.apple.com/en/faqs.html)涉及苹果配件合作体系。[Android Auto Desktop Head Unit](https://developer.android.com/training/cars/testing/dhu)是开发机上的车载应用测试工具。[华为 HiCar](https://developer.huawei.com/consumer/cn/doc/HiCar-Guides/cooperation-overview-0000001563814577/)公开了车企合作与认证流程。[百度 CarLife+](https://online.carlife.baidu.com/carlife/moreengines)与[小米 CarWith](https://carwith.link.mi.com/)公布了车型适配信息。现有资料不足以确认普通 Windows 工具能经这些入口获得通用通知。暂不把车机协议作为通知渠道，也不向用户索取车机授权。
