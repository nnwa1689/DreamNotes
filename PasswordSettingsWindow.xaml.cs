using System.Windows;
using DreamNotes.Services;

namespace DreamNotes;

public partial class PasswordSettingsWindow : Window
{
    private readonly AppLockService _lockService;

    public bool LockNowRequested { get; private set; }

    public PasswordSettingsWindow(AppLockService lockService)
    {
        InitializeComponent();
        _lockService = lockService;

        LockOnMinimizeCheckBox.IsChecked = _lockService.LockOnMinimize;

        if (_lockService.IsEnabled)
        {
            HeaderTitle.Text = "管理 DreamNotes 應用程式密碼鎖";
            CurrentPasswordPanel.Visibility = Visibility.Visible;
            RemovePasswordButton.Visibility = Visibility.Visible;
            LockNowButton.Visibility = Visibility.Visible;
            NewPasswordLabel.Text = "新密碼（若僅更改選項可留空）";
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var lockOnMinimize = LockOnMinimizeCheckBox.IsChecked == true;

        if (_lockService.IsEnabled)
        {
            if (!_lockService.VerifyPassword(CurrentPasswordBox.Password))
            {
                ShowError("目前密碼不正確。");
                return;
            }

            if (string.IsNullOrEmpty(NewPasswordBox.Password) && string.IsNullOrEmpty(ConfirmPasswordBox.Password))
            {
                _lockService.UpdateLockOnMinimize(lockOnMinimize);
                DialogResult = true;
                Close();
                return;
            }
        }

        if (string.IsNullOrWhiteSpace(NewPasswordBox.Password))
        {
            ShowError("請輸入密碼。");
            return;
        }

        if (NewPasswordBox.Password != ConfirmPasswordBox.Password)
        {
            ShowError("兩次輸入的密碼不一致。");
            return;
        }

        _lockService.SetPassword(NewPasswordBox.Password, lockOnMinimize);
        DialogResult = true;
        Close();
    }

    private void RemovePasswordButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_lockService.VerifyPassword(CurrentPasswordBox.Password))
        {
            ShowError("請先輸入正確的目前密碼才能移除密碼鎖。");
            return;
        }

        _lockService.DisablePassword();
        DialogResult = true;
        Close();
    }

    private void LockNowButton_Click(object sender, RoutedEventArgs e)
    {
        LockNowRequested = true;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
