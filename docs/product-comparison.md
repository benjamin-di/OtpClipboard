# 跨设备互联的产品边界

调研日期为 2026 年 12 月 15 日。依据为公开说明、商店页和可读源码，未对竞品做真机横评。下文的“未确认”指没有找到足够证据，不能据此判定竞品缺少该功能。

## 结论

已经有项目按几乎相同的思路建设 Windows 手机互联工具。最接近的是 [Fenpo](https://github.com/Milvasoft/fenpo)，它在 iPhone 上优先用 ANCS、AMS 和 MAP，在安卓上结合 MAP 和伴侣，并支持本地加密连接、设备能力协商、电话和媒体。它已经提供 [Android 应用](https://play.google.com/store/apps/details?id=com.fenpo.android)。单凭“本地优先、原生协议、多设备、无需云账号”不足以解释用户为什么要再安装一个软件。

如果目标是覆盖文件传输、投屏、摄像头、电话和通知，建议直接评估 Fenpo，把精力投入已有项目缺少的功能。若保留独立工具，建议把第一类用户定为同时使用工作手机和个人手机、希望在 Windows 处理新通知的人。最有用的承诺是“多台手机同时收，哪台能自动复制由你决定”。安装价值要靠真机数据验证。

| 对照 | 已公开的能力 | 产品决策 |
| --- | --- | --- |
| [Fenpo](https://github.com/Milvasoft/fenpo) | 跨平台手机互联，原生蓝牙和伴侣互补。[通知合并](https://github.com/Milvasoft/fenpo/blob/25fd5610198a6d93d9558214e1593ffa3e307bf3/windows/src/Fenpo.Core/Notifications/CombinedNotificationSource.cs)和[通知存储逻辑](https://github.com/Milvasoft/fenpo/blob/25fd5610198a6d93d9558214e1593ffa3e307bf3/windows/src/Fenpo.Core/Notifications/NotificationStore.cs)包含多来源、修改撤销及重连去重。 | 重点比较同平台多机同时在线、按手机分配处理权限，以及不同渠道携带同一验证码的处理。不能把普通通知去重视为独创。 |
| [SmsPop](https://github.com/fxaxg/sms-pop-rs) | iPhone 蓝牙通知、复制验证码、在输入框旁提供填入操作，也提供 HTTP 转发入口。 | 对比安卓无伴侣时的蓝牙短信可用率和主副机多渠道冲突。 |
| [码上来](https://github.com/DingYaoYao/sms-to-pc) | 安卓短信经加密局域网送达电脑，支持自动复制和通知。 | 仅提供局域网传输和自动复制已有替代品。优先验证短信免安装路径及多渠道冲突。 |
| [SMS Sync](https://github.com/GaIIagherdev/sms-sync) | 安卓提取短信或通知中的验证码，经 Cloudflare Worker 转发给电脑。 | 在无网络环境下比较可用性，也要比较首次安装和授权步骤。 |
| [iPhone Companion](https://github.com/312arjun/iphone-companion) | 免装手机端应用，支持通知、音乐、电量、来电及验证码复制。 | iPhone 单机的功能组合已有先例，音乐和电量应作为可选能力。 |
| [微软手机连接](https://support.microsoft.com/en-us/windows/apps/phonelink/setting-up-notifications-in-the-phone-link) 和 [KDE Connect](https://kdeconnect.kde.org/) | 已有桌面通知和跨设备交互。不同手机系统、授权和版本可见的内容不同。 | 复用能向 Windows 通知中心投递的已安装客户端。仅在私有窗口中显示的消息不属于这个入口。 |
| [TwinDesk](https://github.com/InukaAsith/TwinDesk) | 同时管理多设备、分设备启用功能、文件和剪贴板等。iPhone 网页接收电脑提醒和向电脑传递手机系统通知是两个方向。 | 不把广泛的多端连接本身当成独有功能。 |

[Fenpo 设备状态](https://github.com/Milvasoft/fenpo/blob/25fd5610198a6d93d9558214e1593ffa3e307bf3/windows/src/Fenpo.Bluetooth/Status/PhoneStatusTracker.cs)分别维护 iPhone 和 Android 的状态。[活动手机同步](https://github.com/Milvasoft/fenpo/blob/25fd5610198a6d93d9558214e1593ffa3e307bf3/windows/src/Fenpo.App/Services/ActivePhoneSync.cs)根据当前手机切换列表和播放器，暂时隐藏另一台的通知。这只说明展示策略，不能据此断言其他连接已停止。没有从这些资料确认同一平台多手机同时处理、不同来源的验证码级去重和逐机自动复制权限。

## 先验证三个场景

1. **跨系统并行**。一台 iPhone 和一台安卓手机同时配对，保持客户端在后台。各自收到新的虚构测试消息，其他设备的断线与重连不影响本机处理。额外用两台同型号手机验证重名、备注和重启恢复。
2. **不同来源，同一次操作**。让同一条测试短信同时经 MAP、伴侣和 Windows 到达。预期只自动复制一次。失败不计入成功去重，变更和撤销应按单条通知的身份进行处理。
3. **最少授权**。工作手机仅允许指定应用触发自动复制，私人手机仅作通知提示或完全关闭。联系人、媒体和音频均不应成为接收通知的前提。退出后检查本地设置、历史和诊断输出中没有虚构正文或验证码。

衡量首次配对成功率、重连时间、遗漏和重复处理数、从收到消息到复制的延迟、后台空闲内存及 CPU 使用率。严格记录手机型号、系统版本、通道与通知预览设置。测试中无法读取的内容记为受限，不能计作成功。

## 当前证据和判断标准

- 本机开发版同时连接了一台 iPhone 的 ANCS 和一台安卓手机的 MAP。概览能同时展示两台手机，iPhone 可读到型号与电量。这个结果验证了并行连接，未验证真实投递、同平台双机、重连成功率或登录流程。
- 合成事件测试覆盖同 ID 的跨设备隔离、不同渠道同码、通知更新与撤销、手动复制后的延迟到达、独立停止服务、复制失败和旧配对隔离。四渠道合成并发测试在完整测试后连续复跑 8 次均通过，未使用真实通知或系统剪贴板。安卓伴侣完成调试包构建、静态检查和签名检查，未在手机安装。
- Windows 转发可能缺少手机身份，无法逐机判断，代码默认采用全局、Windows 和所有已添加手机中最严格的复制模式。原手机白名单和分类无法在此恢复。若用户依赖这些限制，建议只启用能标识原手机的直连渠道。
- 先在同一对测试手机上与现有工具进行对照。若同一个现有工具已经满足全部三个场景，且配对步骤、可靠性和空闲开销相当，优先复用或参与上游。若双机并行和授权隔离仍有缺口，先把这两点做好，暂缓扩大协议范围。

## 复用取舍

优先依赖 Windows 的 GATT、RFCOMM、通知中心和音频接收接口。已经安装的互联软件可作为受用户控制的发送方。保留自研的连接协调、设备策略、消息生命周期与验证码处理。只有用户在真实组合中遇到无法覆盖的缺口时，才值得新增长期维护的传输协议。避免为了对齐竞品延伸到文件管理、远程桌面、虚拟摄像头等独立产品。
