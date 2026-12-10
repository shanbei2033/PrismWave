namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsText
{
    public string OutputDevice => T("输出设备", "輸出裝置", "Output device");
    public string SystemDefaultDevice => T("系统默认", "系統預設", "System default");
    public string UnavailableOutputDevice(string deviceId) =>
        T($"当前不可用（{deviceId}）", $"目前無法使用（{deviceId}）", $"Unavailable ({deviceId})");
}