using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DreamNotes.Services;
using Microsoft.Web.WebView2.Core;

namespace DreamNotes;

public partial class MainWindow : Window
{
    private const string ICloudNotesUrl = "https://www.icloud.com/notes/";

    private const string ScrollbarCss = """
        (function() {
            if (document.getElementById('dreamnotes-scrollbar-style')) return;
            const style = document.createElement('style');
            style.id = 'dreamnotes-scrollbar-style';
            style.textContent = `
                ::-webkit-scrollbar { width: 7px; height: 7px; }
                ::-webkit-scrollbar-track { background: transparent; }
                ::-webkit-scrollbar-thumb { background: rgba(0, 0, 0, 0.2); border-radius: 4px; }
                ::-webkit-scrollbar-thumb:hover { background: rgba(0, 0, 0, 0.35); }
            `;
            (document.head || document.documentElement).appendChild(style);
        })();
        """;

    private static readonly HttpClient ImageHttp = new();

    private readonly WindowSettings _settings;
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly TrayService _trayService = new();
    private readonly CookiePersistenceService _cookieService = new();
    private readonly AppLockService _appLockService = new();
    private readonly List<CoreWebView2Frame> _notesFrames = [];
    private readonly List<CapturedNoteImage> _recentNoteImages = [];
    private readonly object _imageLock = new();
    private readonly DispatcherTimer _keepAliveTimer = new() { Interval = TimeSpan.FromMinutes(15) };

    private bool _isRealExit;
    private bool _hasShownTrayHint;
    private bool _isWebViewReady;
    private bool _isLocked;

    public MainWindow()
    {
        InitializeComponent();

        _settings = WindowSettings.Load();
        _settings.ApplyTo(this);
        PinToggleButton.IsChecked = _settings.AlwaysOnTop;

        _trayService.ShowRequested += (_, _) => Dispatcher.Invoke(ShowAndActivate);
        _trayService.ReloadRequested += (_, _) => Dispatcher.Invoke(ReloadNotes);
        _trayService.AboutRequested += (_, _) => Dispatcher.Invoke(ShowAboutWindow);
        _trayService.ExitRequested += (_, _) => Dispatcher.Invoke(ExitApplication);

        _hotkeyService.HotkeyPressed += (_, _) => Dispatcher.Invoke(ToggleVisibility);

        _keepAliveTimer.Tick += async (_, _) => await SendSessionKeepAliveAsync();
        _keepAliveTimer.Start();

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        SizeChanged += async (_, _) => await TriggerWebResizeAsync();
        StateChanged += async (_, _) =>
        {
            await Task.Delay(150);
            await ApplyHideTopBarEverywhereAsync();
            await TriggerWebResizeAsync();
        };
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _hotkeyService.RegisterToggleHotkey(this);
        UpdatePasswordButtonLabel();
        if (_appLockService.IsEnabled)
        {
            LockApp();
        }

        await InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        ErrorOverlay.Visibility = Visibility.Collapsed;
        LoadingBar.Visibility = Visibility.Visible;
        StatusText.Text = "正在初始化...";

        try
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DreamNotes",
                "WebView2Data");

            Directory.CreateDirectory(userDataFolder);

            var environment = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await NotesWebView.EnsureCoreWebView2Async(environment);

            var core = NotesWebView.CoreWebView2;
            core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
            core.Settings.IsPasswordAutosaveEnabled = true;
            core.Settings.IsGeneralAutofillEnabled = true;
            core.Settings.AreDevToolsEnabled = true;

            core.PermissionRequested += Core_PermissionRequested;
            core.ContextMenuRequested += Core_ContextMenuRequested;
            core.NavigationStarting += Core_NavigationStarting;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.NewWindowRequested += Core_NewWindowRequested;
            core.FrameCreated += Core_FrameCreated;
            core.WebResourceResponseReceived += Core_WebResourceResponseReceived;

            await core.AddScriptToExecuteOnDocumentCreatedAsync(ScrollbarCss);

            var restored = await _cookieService.RestoreCookiesAsync(core);
            if (restored > 0)
            {
                StatusText.Text = "已還原登入狀態，載入中...";
            }

            _isWebViewReady = true;
            core.Navigate(ICloudNotesUrl);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            LoadingBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "缺少 WebView2 Runtime";
            ErrorMessageText.Text = "系統尚未安裝 Microsoft Edge WebView2 Runtime。";
            ErrorOverlay.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            LoadingBar.Visibility = Visibility.Collapsed;
            StatusText.Text = "初始化失敗";
            ErrorMessageText.Text = $"建立 WebView2 時發生錯誤：\n{ex.Message}";
            ErrorOverlay.Visibility = Visibility.Visible;
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private const byte VkControl = 0x11;
    private const uint KeyeventfKeyup = 0x0002;

    private async Task SendCtrlKeyAsync(byte vk)
    {
        await Task.Delay(60);
        NotesWebView.Focus();
        keybd_event(VkControl, 0, 0, UIntPtr.Zero);
        try
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KeyeventfKeyup, UIntPtr.Zero);
        }
        finally
        {
            keybd_event(VkControl, 0, KeyeventfKeyup, UIntPtr.Zero);
        }
    }

    private void Core_ContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (NotesWebView.CoreWebView2 is null) return;

        // Apple notes3 renders its editor on an HTML5 <canvas>, so Chromium's default right-click menu
        // only shows "Save image / Copy image". Replace with real Copy / Cut / Paste / Select All items!
        var items = e.MenuItems;
        var hasImageItem = items.Any(i => i.Name is "copyImage" or "saveImageAs");
        if (!hasImageItem)
        {
            return;
        }

        // Remove misleading canvas image items
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (items[i].Name is "copyImage" or "saveImageAs" or "copyImageLocation" or "inspectElement")
            {
                items.RemoveAt(i);
            }
        }

        var env = NotesWebView.CoreWebView2.Environment;

        CoreWebView2ContextMenuItem MakeActionItem(string label, byte vk)
        {
            var item = env.CreateContextMenuItem(label, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += async (_, _) => await SendCtrlKeyAsync(vk);
            return item;
        }

        items.Insert(0, MakeActionItem("複製 (Ctrl+C)", 0x43));
        items.Insert(1, MakeActionItem("剪下 (Ctrl+X)", 0x58));
        items.Insert(2, MakeActionItem("貼上 (Ctrl+V)", 0x56));
        items.Insert(3, env.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator));
        items.Insert(4, MakeActionItem("全選 (Ctrl+A)", 0x41));
        items.Insert(5, env.CreateContextMenuItem(string.Empty, null, CoreWebView2ContextMenuItemKind.Separator));

        var sourceUri = e.ContextMenuTarget.HasSourceUri ? e.ContextMenuTarget.SourceUri : null;
        var ocrItem = env.CreateContextMenuItem("📷 辨識選取的圖片文字 (OCR)", null, CoreWebView2ContextMenuItemKind.Command);
        ocrItem.CustomItemSelected += async (_, _) => await RecognizeSelectedNoteImageAsync(sourceUri);
        items.Insert(6, ocrItem);
    }

    private async Task RecognizeSelectedNoteImageAsync(string? sourceUri)
    {
        byte[]? imageBytes = null;

        // 1. If right-clicked on a direct http(s) image element (e.g. thumbnail / attachment img)
        if (!string.IsNullOrEmpty(sourceUri)
            && (sourceUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || sourceUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                imageBytes = await ImageHttp.GetByteArrayAsync(sourceUri);
            }
            catch
            {
            }
        }

        // 2. Otherwise (selected image inside notes3 <canvas>), try Ctrl+C to grab clipboard image
        if (imageBytes is null)
        {
            try { System.Windows.Clipboard.Clear(); } catch { }
            await SendCtrlKeyAsync(0x43); // Ctrl+C
            await Task.Delay(300);
            imageBytes = WindowsOcrService.GetClipboardImagePngBytes();
        }

        // 3. Fallback: if notes3 canvas didn't put a bitmap on clipboard, use the latest captured note image from iCloud CDN
        string label = "備忘錄圖片";
        if (imageBytes is null)
        {
            lock (_imageLock)
            {
                if (_recentNoteImages.Count > 0)
                {
                    imageBytes = _recentNoteImages[0].Bytes;
                    label = "備忘錄近期圖片 #1（可點上方縮圖切換）";
                }
            }
        }

        await OpenOcrWindowAsync(imageBytes, label);
    }

    private void Core_PermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        // Explicitly allow ClipboardRead so Ctrl+C / Ctrl+V and right-click Copy/Paste work seamlessly inside iCloud Notes
        if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.Handled = true;
        }
    }

    private void Core_FrameCreated(object? sender, CoreWebView2FrameCreatedEventArgs e)
    {
        var frame = e.Frame;
        frame.PermissionRequested += (_, args) =>
        {
            if (args.PermissionKind == CoreWebView2PermissionKind.ClipboardRead)
            {
                args.State = CoreWebView2PermissionState.Allow;
                args.Handled = true;
            }
        };

        frame.Destroyed += (_, _) => _notesFrames.Remove(frame);
        _notesFrames.Add(frame);

        frame.NavigationCompleted += async (_, _) =>
        {
            try
            {
                await frame.ExecuteScriptAsync(ScrollbarCss);
                await ApplyHideTopBarToFrameAsync(frame);
                // Re-apply after SPA renders its header
                await Task.Delay(1200);
                await ApplyHideTopBarToFrameAsync(frame);
            }
            catch
            {
            }
        };
    }

    private async void Core_WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        var url = e.Request.Uri;
        if (e.Response.StatusCode < 200 || e.Response.StatusCode >= 300) return;

        if (url.Contains("ckdatabasews", StringComparison.OrdinalIgnoreCase)
            && NotesWebView.CoreWebView2 is not null)
        {
            await _cookieService.SaveCookiesAsync(NotesWebView.CoreWebView2, url);
            return;
        }

        // Automatically capture real note images loaded from iCloud content CDN (cvws.icloud-content.com).
        // Note: Apple CDN often serves CKAsset images as application/octet-stream, so verify by image magic bytes!
        if (url.Contains("icloud-content.com", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var stream = await e.Response.GetContentAsync();
                if (stream is null) return;
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms);
                var bytes = ms.ToArray();
                if (bytes.Length >= 4096 && LooksLikeImageBytes(bytes))
                {
                    lock (_imageLock)
                    {
                        _recentNoteImages.RemoveAll(x => string.Equals(x.Url, url, StringComparison.OrdinalIgnoreCase));
                        _recentNoteImages.Insert(0, new CapturedNoteImage(url, bytes));
                        if (_recentNoteImages.Count > 12) _recentNoteImages.RemoveAt(_recentNoteImages.Count - 1);
                    }
                }
            }
            catch
            {
            }
        }
    }

    private static bool LooksLikeImageBytes(byte[] b)
    {
        if (b.Length < 12) return false;
        // PNG: 89 50 4E 47
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return true;
        // JPEG: FF D8 FF
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return true;
        // GIF: 47 49 46 38
        if (b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38) return true;
        // BMP: 42 4D
        if (b[0] == 0x42 && b[1] == 0x4D) return true;
        // WEBP: RIFF....WEBP
        if (b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46
            && b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50) return true;
        return false;
    }

    private async Task ApplyHideTopBarEverywhereAsync()
    {
        if (!_isWebViewReady || NotesWebView.CoreWebView2 is null) return;

        // Apply on outer shell
        await ApplyHideTopBarToScriptHostAsync(script => NotesWebView.CoreWebView2.ExecuteScriptAsync(script));

        // Apply inside notes3 child iframe(s) without using position:fixed or z-index hacks that break clipboard/focus
        foreach (var frame in _notesFrames.ToList())
        {
            await ApplyHideTopBarToFrameAsync(frame);
        }
    }

    private async Task ApplyHideTopBarToFrameAsync(CoreWebView2Frame frame)
    {
        await ApplyHideTopBarToScriptHostAsync(script => frame.ExecuteScriptAsync(script));
    }

    private async Task ApplyHideTopBarToScriptHostAsync(Func<string, Task<string>> execute)
    {
        const string script = """
            (function() {
                const styleId = 'dreamnotes-hide-icloud-bar';
                let style = document.getElementById(styleId);
                if (!style) {
                    style = document.createElement('style');
                    style.id = styleId;
                    (document.head || document.documentElement).appendChild(style);
                }

                // Always keep outer page & notes iframe stretched to 100vh with zero bottom gap
                style.textContent = `
                    :root {
                        --header-height: 0px !important;
                        --cloudos-toolbar-height: 0px !important;
                    }
                    html, body {
                        height: 100% !important;
                        margin: 0 !important;
                        padding: 0 !important;
                        overflow: hidden !important;
                    }
                    header.cloudos-toolbar,
                    .cloudos-toolbar,
                    [data-testid="global-header"],
                    ui-header,
                    .icloud-header {
                        display: none !important;
                        height: 0 !important;
                    }
                    iframe[src*="notes"],
                    iframe.child-application {
                        top: 0 !important;
                        bottom: 0 !important;
                        height: 100vh !important;
                        max-height: 100vh !important;
                    }
                `;

                function fixLayout() {
                    // 1. Inside notes3 iframe, hide the top iCloud bar containing "建立 / 快速存取 / 帳號"
                    const icloudBtn = document.querySelector('button.icloud-mouse');
                    if (icloudBtn) {
                        let bar = icloudBtn.parentElement;
                        while (bar && bar !== document.body) {
                            const rect = bar.getBoundingClientRect();
                            if (rect.top <= 5 && rect.width >= window.innerWidth * 0.8 && rect.height > 0 && rect.height <= 64) {
                                bar.style.setProperty('display', 'none', 'important');
                                bar.style.setProperty('height', '0px', 'important');
                                bar.setAttribute('data-dn-hidden', '1');
                                break;
                            }
                            bar = bar.parentElement;
                        }
                    }

                    // 2. Stretch ANY full-height wrapper or iframe that still leaves a 20~70px gap at the bottom
                    const vh = window.innerHeight;
                    const candidates = document.querySelectorAll('iframe, div, main, section');
                    for (const el of candidates) {
                        if (el.getAttribute('data-dn-hidden') === '1') continue;
                        const rect = el.getBoundingClientRect();
                        if (rect.height < vh * 0.6 || rect.width < window.innerWidth * 0.2) continue;

                        const cs = getComputedStyle(el);
                        const topPx = parseFloat(cs.top || '0');
                        const gap = vh - rect.bottom;

                        if ((cs.position === 'absolute' || cs.position === 'fixed') && topPx >= 30 && topPx <= 64) {
                            el.style.setProperty('top', '0px', 'important');
                            el.style.setProperty('bottom', '0px', 'important');
                            el.style.setProperty('height', '100vh', 'important');
                        } else if (rect.top <= 5 && gap >= 20 && gap <= 70) {
                            el.style.setProperty('height', '100vh', 'important');
                            el.style.setProperty('max-height', '100vh', 'important');
                            el.style.setProperty('bottom', '0px', 'important');
                        }
                    }

                    window.dispatchEvent(new Event('resize'));
                }

                fixLayout();
                setTimeout(fixLayout, 500);

                if (!window.__dnHeaderObserver) {
                    let timer = null;
                    window.__dnHeaderObserver = new MutationObserver(() => {
                        if (timer) return;
                        timer = setTimeout(() => { timer = null; fixLayout(); }, 150);
                    });
                    window.__dnHeaderObserver.observe(document.documentElement, { childList: true, subtree: true });
                }
            })();
            """;

        try
        {
            await execute(script);
        }
        catch
        {
        }
    }

    private async Task TriggerWebResizeAsync()
    {
        if (!_isWebViewReady || NotesWebView.CoreWebView2 is null) return;
        const string resizeJs = "window.dispatchEvent(new Event('resize'));";
        try { await NotesWebView.CoreWebView2.ExecuteScriptAsync(resizeJs); } catch { }
        foreach (var f in _notesFrames.ToList())
        {
            try { await f.ExecuteScriptAsync(resizeJs); } catch { }
        }
    }

    private void Core_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        LoadingBar.Visibility = Visibility.Visible;
        StatusText.Text = "載入中...";
    }

    private async void Core_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        LoadingBar.Visibility = Visibility.Collapsed;
        if (e.IsSuccess)
        {
            if (NotesWebView.CoreWebView2 is not null)
            {
                await _cookieService.SaveCookiesAsync(NotesWebView.CoreWebView2);
            }

            await ApplyHideTopBarEverywhereAsync();
            StatusText.Text = _hotkeyService.IsRegistered ? "iCloud 即時同步 · Ctrl+Alt+N" : "iCloud 即時同步";
        }
        else
        {
            StatusText.Text = $"載入中斷 ({e.WebErrorStatus})";
        }
    }

    private void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri))
        {
            e.Handled = true;
            if (IsAppleDomain(uri.Host))
            {
                NotesWebView.CoreWebView2?.Navigate(e.Uri);
            }
            else
            {
                try { Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
            }
        }
    }

    private static bool IsAppleDomain(string host)
        => host.Equals("icloud.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase)
        || host.Equals("apple.com", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".apple.com", StringComparison.OrdinalIgnoreCase);

    private void HomeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isWebViewReady) NotesWebView.CoreWebView2?.Navigate(ICloudNotesUrl);
    }

    private void ReloadButton_Click(object sender, RoutedEventArgs e) => ReloadNotes();

    private void ReloadNotes()
    {
        if (_isWebViewReady) NotesWebView.CoreWebView2?.Reload();
    }

    private async void RetryInitButton_Click(object sender, RoutedEventArgs e) => await InitializeWebViewAsync();

    private async void OcrButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenOcrWindowAsync(null, null);
    }

    private async Task OpenOcrWindowAsync(byte[]? initialBytes, string? label)
    {
        List<CapturedNoteImage> snapshot;
        lock (_imageLock)
        {
            snapshot = [.. _recentNoteImages];
        }

        var ocrWindow = new OcrWindow(initialBytes, label, snapshot) { Owner = this };
        if (ocrWindow.ShowDialog() == true && ocrWindow.PasteIntoNoteRequested)
        {
            await SendCtrlKeyAsync(0x56); // Ctrl+V directly into the active note
        }
    }

    private void AboutButton_Click(object sender, RoutedEventArgs e) => ShowAboutWindow();

    private void ShowAboutWindow()
    {
        ShowAndActivate();
        var about = new AboutWindow { Owner = this };
        about.ShowDialog();
    }

    private void PasswordLockButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new PasswordSettingsWindow(_appLockService) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            UpdatePasswordButtonLabel();
            if (dialog.LockNowRequested && _appLockService.IsEnabled)
            {
                LockApp();
            }
        }
    }

    private void UpdatePasswordButtonLabel()
    {
        PasswordLockButton.Content = _appLockService.IsEnabled ? "🔒 已啟用密碼鎖" : "🔓 設定密碼鎖";
    }

    private void LockApp()
    {
        _isLocked = true;
        NotesWebView.Visibility = Visibility.Collapsed;
        UnlockPasswordBox.Clear();
        UnlockErrorText.Visibility = Visibility.Collapsed;
        LockOverlay.Visibility = Visibility.Visible;
        Dispatcher.BeginInvoke(() => UnlockPasswordBox.Focus());
    }

    private void UnlockButton_Click(object sender, RoutedEventArgs e) => TryUnlock();

    private void UnlockPasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            TryUnlock();
            e.Handled = true;
        }
    }

    private void TryUnlock()
    {
        if (_appLockService.VerifyPassword(UnlockPasswordBox.Password))
        {
            _isLocked = false;
            UnlockPasswordBox.Clear();
            UnlockErrorText.Visibility = Visibility.Collapsed;
            LockOverlay.Visibility = Visibility.Collapsed;
            NotesWebView.Visibility = Visibility.Visible;
        }
        else
        {
            UnlockErrorText.Visibility = Visibility.Visible;
            UnlockPasswordBox.SelectAll();
            UnlockPasswordBox.Focus();
        }
    }

    private void PinToggleButton_Changed(object sender, RoutedEventArgs e) => Topmost = PinToggleButton.IsChecked == true;
    private void MinimizeToTrayButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Only handle F5; let Ctrl+C / Ctrl+V / Ctrl+X / Ctrl+A pass straight to WebView2!
        if (e.Key == Key.F5)
        {
            ReloadNotes();
            e.Handled = true;
        }
    }

    private void ToggleVisibility() { if (IsVisible && WindowState != WindowState.Minimized && IsActive) HideToTray(); else ShowAndActivate(); }
    private void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Focus();
        if (_isLocked)
        {
            Dispatcher.BeginInvoke(() => UnlockPasswordBox.Focus());
        }
    }

    private void HideToTray()
    {
        if (_appLockService.IsEnabled && _appLockService.LockOnMinimize)
        {
            LockApp();
        }

        Hide();
        if (!_hasShownTrayHint) { _hasShownTrayHint = true; _trayService.ShowMinimizedHint(); }
    }

    private async void ExitApplication()
    {
        if (_isWebViewReady && NotesWebView.CoreWebView2 is not null)
        {
            await _cookieService.SaveCookiesAsync(NotesWebView.CoreWebView2);
        }

        _isRealExit = true;
        Close();
    }

    private async Task SendSessionKeepAliveAsync()
    {
        if (!_isWebViewReady || NotesWebView.CoreWebView2 is null) return;
        try
        {
            await NotesWebView.CoreWebView2.ExecuteScriptAsync(
                "fetch('https://setup.icloud.com/setup/ws/1/validate', { method: 'POST', credentials: 'include' }).catch(() => {});");
            await _cookieService.SaveCookiesAsync(NotesWebView.CoreWebView2);
        }
        catch
        {
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!_isRealExit)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _keepAliveTimer.Stop();
        _settings.CaptureFrom(this);
        _settings.Save();

        _hotkeyService.Dispose();
        _trayService.Dispose();
        NotesWebView.Dispose();
    }
}
