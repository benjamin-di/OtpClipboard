namespace OtpClipboard.Core;

/// <summary>由设备报告的只读信息，不用蓝牙地址猜测型号。</summary>
public sealed record DeviceDetails(string Manufacturer = "", string Model = "", int? Battery = null)
{
    public DeviceDetails Clean() => new(CleanText(Manufacturer), CleanText(Model), Battery is >= 0 and <= 100 ? Battery : null);

    public static string CleanText(string? value) => string.IsNullOrWhiteSpace(value) ||
        value.Length > 96 || value.Any(char.IsControl) ? "" : value.Trim();

    [System.Text.Json.Serialization.JsonIgnore]
    public string DisplayModel => Model switch
    {
        "iPhone12,1" => "iPhone 11", "iPhone12,3" => "iPhone 11 Pro", "iPhone12,5" => "iPhone 11 Pro Max",
        "iPhone12,8" => "iPhone SE 2", "iPhone13,1" => "iPhone 12 mini", "iPhone13,2" => "iPhone 12",
        "iPhone13,3" => "iPhone 12 Pro", "iPhone13,4" => "iPhone 12 Pro Max",
        "iPhone14,4" => "iPhone 13 mini", "iPhone14,5" => "iPhone 13", "iPhone14,2" => "iPhone 13 Pro",
        "iPhone14,3" => "iPhone 13 Pro Max", "iPhone14,6" => "iPhone SE 3",
        "iPhone14,7" => "iPhone 14", "iPhone14,8" => "iPhone 14 Plus",
        "iPhone15,2" => "iPhone 14 Pro", "iPhone15,3" => "iPhone 14 Pro Max",
        "iPhone15,4" => "iPhone 15", "iPhone15,5" => "iPhone 15 Plus",
        "iPhone16,1" => "iPhone 15 Pro", "iPhone16,2" => "iPhone 15 Pro Max",
        "iPhone17,1" => "iPhone 16 Pro", "iPhone17,2" => "iPhone 16 Pro Max",
        "iPhone17,3" => "iPhone 16", "iPhone17,4" => "iPhone 16 Plus", "iPhone17,5" => "iPhone 16e",
        "iPhone18,1" => "iPhone 17 Pro", "iPhone18,2" => "iPhone 17 Pro Max", "iPhone18,3" => "iPhone 17",
        "iPhone18,4" => "iPhone Air", "iPhone18,5" => "iPhone 17e",
        _ => Model,
    };
}
