using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DreamNotes.Services;

public sealed class AiSettingsService
{
    private sealed class SettingsModel
    {
        public string ApiKey { get; set; } = string.Empty;
        public string Model { get; set; } = "gemini-2.5-flash";
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DreamNotes",
        "ai_settings.dpapi");

    private SettingsModel _model;

    public string ApiKey => _model.ApiKey;
    public string Model => string.IsNullOrWhiteSpace(_model.Model) ? "gemini-2.5-flash" : _model.Model;
    public bool HasApiKey => !string.IsNullOrWhiteSpace(_model.ApiKey);

    public AiSettingsService()
    {
        _model = Load();
    }

    public void SaveSettings(string? apiKey, string? model)
    {
        _model = new SettingsModel
        {
            ApiKey = (apiKey ?? string.Empty).Trim(),
            Model = string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model.Trim()
        };

        try
        {
            if (string.IsNullOrEmpty(_model.ApiKey))
            {
                if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
                return;
            }

            var json = JsonSerializer.Serialize(_model);
            var encrypted = ProtectDpapi(Encoding.UTF8.GetBytes(json));
            if (encrypted is null) return;

            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllBytes(SettingsPath, encrypted);
        }
        catch
        {
        }
    }

    private static SettingsModel Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var encrypted = File.ReadAllBytes(SettingsPath);
                var plain = UnprotectDpapi(encrypted);
                if (plain is not null)
                {
                    var parsed = JsonSerializer.Deserialize<SettingsModel>(Encoding.UTF8.GetString(plain));
                    if (parsed is not null) return parsed;
                }
            }
        }
        catch
        {
        }

        return new SettingsModel();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob pDataIn, string? szDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob pDataIn, IntPtr ppszDataDescr, IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static byte[]? ProtectDpapi(byte[] plainBytes)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        try
        {
            input.cbData = plainBytes.Length;
            input.pbData = Marshal.AllocHGlobal(plainBytes.Length);
            Marshal.Copy(plainBytes, 0, input.pbData, plainBytes.Length);
            if (!CryptProtectData(ref input, "DreamNotesAiSettings", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output)) return null;
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (input.pbData != IntPtr.Zero) Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }

    private static byte[]? UnprotectDpapi(byte[] encryptedBytes)
    {
        var input = new DataBlob();
        var output = new DataBlob();
        try
        {
            input.cbData = encryptedBytes.Length;
            input.pbData = Marshal.AllocHGlobal(encryptedBytes.Length);
            Marshal.Copy(encryptedBytes, 0, input.pbData, encryptedBytes.Length);
            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output)) return null;
            var result = new byte[output.cbData];
            Marshal.Copy(output.pbData, result, 0, output.cbData);
            return result;
        }
        finally
        {
            if (input.pbData != IntPtr.Zero) Marshal.FreeHGlobal(input.pbData);
            if (output.pbData != IntPtr.Zero) LocalFree(output.pbData);
        }
    }
}
