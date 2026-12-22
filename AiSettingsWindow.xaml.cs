using System.Windows;
using DreamNotes.Services;

namespace DreamNotes;

public partial class AiSettingsWindow : Window
{
    private readonly AiSettingsService _settings;

    public AiSettingsWindow(AiSettingsService settings)
    {
        InitializeComponent();
        _settings = settings;

        ApiKeyBox.Password = _settings.ApiKey;
        ModelBox.Text = _settings.Model;
        KeyStatusHint.Text = _settings.HasApiKey
            ? "目前已設定 API Key（以 Windows DPAPI 加密儲存在本機）。清空後按儲存即可停用。"
            : "目前未設定 API Key，將僅使用 Windows 內建離線 OCR。";
    }

    private void ClearKeyButton_Click(object sender, RoutedEventArgs e)
    {
        ApiKeyBox.Clear();
        KeyStatusHint.Text = "已清空，按下「儲存」後將停用 Gemini 辨識。";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.SaveSettings(ApiKeyBox.Password, ModelBox.Text);
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
