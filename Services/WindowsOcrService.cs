using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace DreamNotes.Services;

public sealed record OcrLanguageOption(string Tag, string DisplayName);

public static class WindowsOcrService
{
    public static List<OcrLanguageOption> GetAvailableLanguages()
    {
        return OcrEngine.AvailableRecognizerLanguages
            .Select(lang => new OcrLanguageOption(lang.LanguageTag, $"{lang.DisplayName} ({lang.LanguageTag})"))
            .ToList();
    }

    public static string? GetPreferredLanguageTag()
    {
        var langs = OcrEngine.AvailableRecognizerLanguages;
        var zhHant = langs.FirstOrDefault(l =>
            l.LanguageTag.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
            || l.LanguageTag.Equals("zh-TW", StringComparison.OrdinalIgnoreCase));

        if (zhHant is not null) return zhHant.LanguageTag;

        var zh = langs.FirstOrDefault(l => l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
        if (zh is not null) return zh.LanguageTag;

        return langs.FirstOrDefault()?.LanguageTag;
    }

    public static byte[]? GetClipboardImagePngBytes()
    {
        if (!System.Windows.Clipboard.ContainsImage()) return null;

        var source = System.Windows.Clipboard.GetImage();
        if (source is null) return null;

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static async Task<(bool Success, string Text, string? Error)> RecognizeImageBytesAsync(
        byte[] imageBytes,
        string? languageTag = null)
    {
        if (imageBytes.Length == 0)
        {
            return (false, string.Empty, "圖片資料為空。");
        }

        try
        {
            OcrEngine? engine = null;
            if (!string.IsNullOrWhiteSpace(languageTag))
            {
                var lang = new Language(languageTag);
                if (OcrEngine.IsLanguageSupported(lang))
                {
                    engine = OcrEngine.TryCreateFromLanguage(lang);
                }
            }

            engine ??= OcrEngine.TryCreateFromUserProfileLanguages();

            if (engine is null)
            {
                var first = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault();
                if (first is not null)
                {
                    engine = OcrEngine.TryCreateFromLanguage(first);
                }
            }

            if (engine is null)
            {
                return (false, string.Empty, "系統尚未安裝任何 Windows OCR 語言套件，請至「Windows 設定 → 時間與語言 → 語言」確認已安裝繁體中文或英文語言套件。");
            }

            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(imageBytes.AsBuffer());
            stream.Seek(0);

            var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied);

            var result = await engine.RecognizeAsync(softwareBitmap);
            var sb = new StringBuilder();

            foreach (var line in result.Lines)
            {
                var cleaned = CleanCjkSpaces(line.Text);
                sb.AppendLine(cleaned);
            }

            var finalText = sb.ToString().Trim();
            if (string.IsNullOrEmpty(finalText))
            {
                return (true, string.Empty, "未在圖片中偵測到文字。");
            }

            return (true, finalText, null);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, $"OCR 辨識失敗：{ex.Message}");
        }
    }

    /// <summary>
    /// Windows OCR inserts spaces between every CJK character; remove spaces between CJK chars
    /// while preserving spaces between English words/numbers.
    /// </summary>
    private static string CleanCjkSpaces(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return Regex.Replace(
            input,
            @"(?<=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])\s+(?=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])",
            string.Empty);
    }
}
