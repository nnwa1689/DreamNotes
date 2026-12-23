using System.Windows;
using DreamNotes.Services;

namespace DreamNotes;

public partial class AutoLoginSettingsWindow : Window
{
    private readonly AutoLoginService _service;

    public AutoLoginSettingsWindow(AutoLoginService service)
    {
        InitializeComponent();
        _service = service;

        EnableCheckBox.IsChecked = _service.IsEnabled;
        AppleIdBox.Text = _service.AppleId;
        PasswordBox.Password = _service.Password;
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _service.Clear();
        EnableCheckBox.IsChecked = false;
        AppleIdBox.Clear();
        PasswordBox.Clear();
        DialogResult = true;
        Close();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var enabled = EnableCheckBox.IsChecked == true;

        if (!enabled)
        {
            _service.Clear();
            DialogResult = true;
            Close();
            return;
        }

        if (string.IsNullOrWhiteSpace(AppleIdBox.Text) || string.IsNullOrWhiteSpace(PasswordBox.Password))
        {
            ErrorText.Text = "啟用自動登入時，請填寫完整的 Apple 帳號與密碼。";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        _service.Save(true, AppleIdBox.Text, PasswordBox.Password);
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
