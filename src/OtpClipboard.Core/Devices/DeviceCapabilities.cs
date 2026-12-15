namespace OtpClipboard.Core;

// 同名手机、空容器和多个可能的对端均不能作为配对依据。
public sealed record PairedEndpoint(string Id, Guid Container, bool LowEnergy)
{
    public PairedEndpoint? Counterpart(IEnumerable<PairedEndpoint> paired)
    {
        if (Container == Guid.Empty) return null;
        var matches = paired.Where(p => p.Container == Container).ToArray();
        return matches.Length == 2 && matches.Contains(this)
            ? matches.FirstOrDefault(p => p.LowEnergy != LowEnergy) : null;
    }
}

public enum ServiceDiscovery { Found, Missing, NoEndpoint, Denied, Unavailable, Timeout, Failed, Unknown }

public sealed record DeviceCapabilities(ServiceDiscovery Ancs, ServiceDiscovery Ans, ServiceDiscovery Map,
    ServiceDiscovery Ams = ServiceDiscovery.Unknown, ServiceDiscovery Bas = ServiceDiscovery.Unknown,
    ServiceDiscovery A2dp = ServiceDiscovery.Unknown, ServiceDiscovery Avrcp = ServiceDiscovery.Unknown,
    ServiceDiscovery Hfp = ServiceDiscovery.Unknown, ServiceDiscovery Pbap = ServiceDiscovery.Unknown,
    ServiceDiscovery Companion = ServiceDiscovery.Unknown)
{
    public static string Describe(ServiceDiscovery result) => result switch
    {
        ServiceDiscovery.Found => "已发现",
        ServiceDiscovery.Missing => "本次未发现",
        ServiceDiscovery.NoEndpoint => "无对应配对端点",
        ServiceDiscovery.Denied => "访问受限",
        ServiceDiscovery.Unavailable => "设备或蓝牙不可用",
        ServiceDiscovery.Timeout => "检测超时",
        ServiceDiscovery.Unknown => "待检测",
        _ => "检测失败",
    };

    public string SmsSharing(bool mapConnected) => mapConnected ? "MAP 收件箱已连接" :
        Map == ServiceDiscovery.Found ? "需连接 MAP 验证" : "未验证";

    public string AppSharing(bool ancsConnected, bool companionConnected) =>
        ancsConnected ? "ANCS 已订阅" : companionConnected ? "安卓伴侣已连接" :
        Ancs == ServiceDiscovery.Found ? "需连接 ANCS 验证" :
        Ans == ServiceDiscovery.Found ? "仅发现 ANS，内容未验证" : "未验证";
}
