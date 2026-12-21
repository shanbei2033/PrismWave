namespace PrismWave_WinUI.ViewModels.Settings;

public sealed partial class SettingsText
{
    public string EqualizerTitle => T("10段EQ", "10段EQ", "10-Band EQ");
    public string EqualizerShortTitle => T("EQ", "EQ", "EQ");
    public string EqClose => T("关闭", "關閉", "Close");
    public string EqCustom => T("自定义", "自訂", "Custom");
    public string EqPreset => T("预设", "預設", "Preset");
    public string EqName => T("预设名称", "預設名稱", "Preset name");
    public string EqSave => T("另存为预设", "另存為預設", "Save preset");
    public string EqDelete => T("删除", "刪除", "Delete");
    public string EqConfirm => T("确认删除", "確認刪除", "Confirm");
    public string EqShare => T("复制分享码", "複製分享碼", "Copy code");
    public string EqImport => T("从剪贴板导入", "從剪貼簿匯入", "Paste code");
    public string EqInvalid => T("分享码无效。", "分享碼無效。", "Invalid EQ code.");
    public string EqCopied => T("分享码已复制。", "分享碼已複製。", "Code copied.");
    public string EqClipboardError => T("无法访问剪贴板。", "無法存取剪貼簿。", "Clipboard unavailable.");
    public string EqNameError => T("请填写未使用的预设名称。", "請填寫未使用的預設名稱。", "Choose a unique preset name.");
    public string EqSaveError => T("无法保存 EQ 设置。", "無法儲存 EQ 設定。", "Could not save EQ settings.");
    public string EqPresetLabel(string name) => name switch
    {
        "平直" => T(name, name, "Flat"),
        "低音增强" => T(name, "低音增強", "Bass boost"),
        "清晰人声" => T(name, "清晰人聲", "Vocals"),
        "流行" => T(name, name, "Pop"),
        "摇滚" => T(name, "搖滾", "Rock"),
        "古典" => T(name, name, "Classical"),
        _ => name
    };
}
