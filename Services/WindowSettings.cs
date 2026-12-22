using System.IO;
using System.Text.Json;
using System.Windows;

namespace DreamNotes.Services;

public sealed class WindowSettings
{
    public double Width { get; set; } = 1120;
    public double Height { get; set; } = 740;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public bool IsMaximized { get; set; }
    public bool AlwaysOnTop { get; set; }
    public bool HideWebHeader { get; set; } = true;

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DreamNotes");

    private static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static WindowSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<WindowSettings>(json);
                if (settings is not null)
                {
                    return settings;
                }
            }
        }
        catch
        {
            // Fall back to defaults if settings file is unreadable.
        }

        return new WindowSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore persistence errors on exit.
        }
    }

    public void ApplyTo(Window window)
    {
        window.Width = Math.Clamp(Width, 420, SystemParameters.VirtualScreenWidth);
        window.Height = Math.Clamp(Height, 360, SystemParameters.VirtualScreenHeight);
        window.Topmost = AlwaysOnTop;

        if (Left.HasValue && Top.HasValue && IsWithinVirtualScreen(Left.Value, Top.Value, window.Width, window.Height))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = Left.Value;
            window.Top = Top.Value;
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    public void CaptureFrom(Window window)
    {
        IsMaximized = window.WindowState == WindowState.Maximized;
        AlwaysOnTop = window.Topmost;

        var bounds = window.WindowState == WindowState.Normal ? new Rect(window.Left, window.Top, window.Width, window.Height) : window.RestoreBounds;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            Width = bounds.Width;
            Height = bounds.Height;
            Left = bounds.Left;
            Top = bounds.Top;
        }
    }

    private static bool IsWithinVirtualScreen(double left, double top, double width, double height)
    {
        var screenLeft = SystemParameters.VirtualScreenLeft;
        var screenTop = SystemParameters.VirtualScreenTop;
        var screenRight = screenLeft + SystemParameters.VirtualScreenWidth;
        var screenBottom = screenTop + SystemParameters.VirtualScreenHeight;

        return left + width > screenLeft + 80
            && left < screenRight - 80
            && top + height > screenTop + 60
            && top < screenBottom - 60;
    }
}
