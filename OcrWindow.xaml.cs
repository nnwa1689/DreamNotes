using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DreamNotes.Services;

namespace DreamNotes;

public sealed record CapturedNoteImage(string Url, byte[] Bytes);

public partial class OcrWindow : Window
{
    private readonly AiSettingsService _aiSettings = new();
    private byte[]? _currentImageBytes;
    private int _currentImageWidth;
    private int _currentImageHeight;
    private readonly byte[]? _initialImageBytes;
    private readonly string? _initialLabel;

    public bool PasteIntoNoteRequested { get; private set; }
    public string RecognizedText => ResultTextBox.Text;

    public OcrWindow(
        byte[]? initialImageBytes = null,
        string? initialLabel = null,
        IReadOnlyList<CapturedNoteImage>? recentNoteImages = null)
    {
        InitializeComponent();

        _initialImageBytes = initialImageBytes;
        _initialLabel = initialLabel;

        var langs = WindowsOcrService.GetAvailableLanguages();
        LanguageComboBox.ItemsSource = langs;

        var preferred = WindowsOcrService.GetPreferredLanguageTag();
        if (!string.IsNullOrEmpty(preferred))
        {
            LanguageComboBox.SelectedValue = preferred;
        }
        else if (langs.Count > 0)
        {
            LanguageComboBox.SelectedIndex = 0;
        }

        if (recentNoteImages is { Count: > 0 })
        {
            PopulateRecentNoteImages(recentNoteImages);
        }

        Loaded += async (_, _) =>
        {
            if (_initialImageBytes is { Length: > 0 })
            {
                await LoadAndRecognizeAsync(_initialImageBytes, _initialLabel ?? "備忘錄圖片");
            }
            else if (System.Windows.Clipboard.ContainsImage())
            {
                await RecognizeClipboardAsync();
            }
        };
    }

    private void PopulateRecentNoteImages(IReadOnlyList<CapturedNoteImage> images)
    {
        NoteImagesStrip.Children.Clear();
        var added = 0;

        for (var i = 0; i < images.Count; i++)
        {
            var imgEntry = images[i];
            var bmp = TryCreateBitmap(imgEntry.Bytes);
            if (bmp is null) continue;

            var idx = i + 1;
            var btn = new System.Windows.Controls.Button
            {
                Width = 68,
                Height = 56,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(2),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 245, 247)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 215, 222)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = $"點擊辨識備忘錄圖片 #{idx}",
                Content = new System.Windows.Controls.Image
                {
                    Source = bmp,
                    Stretch = Stretch.UniformToFill
                }
            };

            btn.Click += async (_, _) => await LoadAndRecognizeAsync(imgEntry.Bytes, $"備忘錄圖片 #{idx}");
            NoteImagesStrip.Children.Add(btn);
            added++;
        }

        if (added > 0)
        {
            NoteImagesPanel.Visibility = Visibility.Visible;
        }
    }

    private async void ClipboardOcrButton_Click(object sender, RoutedEventArgs e)
    {
        await RecognizeClipboardAsync();
    }

    private async Task RecognizeClipboardAsync()
    {
        var bytes = WindowsOcrService.GetClipboardImagePngBytes();
        if (bytes is null)
        {
            OcrStatusText.Text = "剪貼簿中目前沒有圖片（可點上方備忘錄縮圖或用 Win+Shift+S 截圖）。";
            return;
        }

        await LoadAndRecognizeAsync(bytes, "剪貼簿截圖");
    }

    private async void SelectFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "選擇要辨識文字的圖片",
            Filter = "圖片檔案|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|所有檔案|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(dialog.FileName);
                await LoadAndRecognizeAsync(bytes, Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex)
            {
                OcrStatusText.Text = $"讀取檔案失敗：{ex.Message}";
            }
        }
    }

    private async void Window_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
        {
            var files = e.Data.GetData(System.Windows.DataFormats.FileDrop) as string[];
            var first = files?.FirstOrDefault();
            if (!string.IsNullOrEmpty(first) && File.Exists(first))
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(first);
                    await LoadAndRecognizeAsync(bytes, Path.GetFileName(first));
                }
                catch (Exception ex)
                {
                    OcrStatusText.Text = $"讀取拖曳圖片失敗：{ex.Message}";
                }
            }
        }
    }

    private async void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && !ResultTextBox.IsFocused)
        {
            await RecognizeClipboardAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private async void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_currentImageBytes is not null)
        {
            await RunOcrAsync(_currentImageBytes);
        }
    }

    private async Task LoadAndRecognizeAsync(byte[] bytes, string sourceLabel)
    {
        _currentImageBytes = bytes;
        ShowPreview(bytes);
        OcrStatusText.Text = $"正在辨識「{sourceLabel}」...";
        await RunOcrAsync(bytes);
    }

    private async void AiSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new AiSettingsWindow(_aiSettings) { Owner = this };
        if (dialog.ShowDialog() == true && _currentImageBytes is not null)
        {
            OcrStatusText.Text = "正在重新辨識...";
            await RunOcrAsync(_currentImageBytes);
        }
    }

    private async Task RunOcrAsync(byte[] bytes)
    {
        HandwritingOcrButton.Visibility = Visibility.Collapsed;
        var langTag = LanguageComboBox.SelectedValue as string;

        // 1. Always try Windows built-in offline OCR first (0 tokens for printed/computer text)
        var (ok, text, error) = await WindowsOcrService.RecognizeImageBytesAsync(bytes, langTag);
        var usedGemini = false;

        // 2. Silently route to Gemini only if API key is configured AND Windows OCR indicates handwriting/low confidence
        if (_aiSettings.HasApiKey && ShouldFallbackToGemini(ok, text, _currentImageWidth, _currentImageHeight))
        {
            var (aiOk, aiText, _) = await GeminiOcrService.RecognizeImageBytesAsync(bytes, _aiSettings.ApiKey, _aiSettings.Model);
            if (aiOk && !string.IsNullOrWhiteSpace(aiText))
            {
                ok = true;
                text = aiText;
                error = null;
                usedGemini = true;
            }
        }

        if (ok)
        {
            ResultTextBox.Text = text;
            OcrStatusText.Text = string.IsNullOrEmpty(text)
                ? (error ?? "未偵測到文字")
                : $"辨識完成（共 {text.Length} 字）";

            // Only show "轉手寫辨識" button when classified as computer/printed text AND API key is configured
            HandwritingOcrButton.Visibility = (!usedGemini && _aiSettings.HasApiKey)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else
        {
            OcrStatusText.Text = error ?? "辨識失敗";
            HandwritingOcrButton.Visibility = _aiSettings.HasApiKey ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async void HandwritingOcrButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentImageBytes is null || !_aiSettings.HasApiKey) return;

        HandwritingOcrButton.Visibility = Visibility.Collapsed;
        OcrStatusText.Text = "正在進行手寫辨識...";

        var (aiOk, aiText, aiError) = await GeminiOcrService.RecognizeImageBytesAsync(
            _currentImageBytes,
            _aiSettings.ApiKey,
            _aiSettings.Model);

        if (aiOk)
        {
            ResultTextBox.Text = aiText;
            OcrStatusText.Text = string.IsNullOrEmpty(aiText)
                ? (aiError ?? "未偵測到文字")
                : $"辨識完成（共 {aiText.Length} 字）";
        }
        else
        {
            OcrStatusText.Text = aiError ?? "手寫辨識失敗";
            HandwritingOcrButton.Visibility = Visibility.Visible;
        }
    }

    private static bool ShouldFallbackToGemini(bool winOk, string winText, int width, int height)
    {
        if (!winOk || string.IsNullOrWhiteSpace(winText))
        {
            return true;
        }

        var compact = new string(winText.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (compact.Length < 4)
        {
            return true;
        }

        // Large image (e.g. full handwritten note page) with very few detected characters
        if (width >= 400 && height >= 400 && compact.Length < 15)
        {
            return true;
        }

        // High ratio of non-text noise symbols typical when printed OCR tries to read handwriting
        var validChars = compact.Count(c =>
            (c >= '\u4E00' && c <= '\u9FFF')
            || char.IsLetterOrDigit(c)
            || "，。！？、：；（）().,!?:;-%/+".Contains(c));

        var validRatio = (double)validChars / compact.Length;
        if (validRatio < 0.72)
        {
            return true;
        }

        // Fragmented short lines across multiple lines (typical handwriting scatter)
        var lines = winText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        if (lines.Count >= 3)
        {
            var avgLen = lines.Average(l => l.Length);
            if (avgLen <= 2.5)
            {
                return true;
            }
        }

        return false;
    }

    private void ShowPreview(byte[] bytes)
    {
        var bmp = TryCreateBitmap(bytes);
        if (bmp is not null)
        {
            _currentImageWidth = bmp.PixelWidth;
            _currentImageHeight = bmp.PixelHeight;
            PreviewImage.Source = bmp;
            PreviewImage.Visibility = Visibility.Visible;
            DropHintPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static BitmapImage? TryCreateBitmap(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private void CopyTextButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultTextBox.Text)) return;
        System.Windows.Clipboard.SetText(ResultTextBox.Text);
        OcrStatusText.Text = "已複製到剪貼簿！";
    }

    private void CopyAndPasteButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ResultTextBox.Text)) return;
        System.Windows.Clipboard.SetText(ResultTextBox.Text);
        PasteIntoNoteRequested = true;
        DialogResult = true;
        Close();
    }
}
