using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace DreamNotes.Services;

public sealed class AutoLoginService
{
    private sealed class CredentialsModel
    {
        public bool Enabled { get; set; }
        public string AppleId { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
    }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DreamNotes",
        "autologin.dpapi");

    private CredentialsModel _model;

    public bool IsEnabled => _model.Enabled
        && !string.IsNullOrWhiteSpace(_model.AppleId)
        && !string.IsNullOrWhiteSpace(_model.Password);

    public string AppleId => _model.AppleId;
    public string Password => _model.Password;

    public AutoLoginService()
    {
        _model = Load();
    }

    public void Save(bool enabled, string? appleId, string? password)
    {
        var id = (appleId ?? string.Empty).Trim();
        var pwd = password ?? string.Empty;

        if (!enabled || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(pwd))
        {
            Clear();
            return;
        }

        _model = new CredentialsModel
        {
            Enabled = true,
            AppleId = id,
            Password = pwd
        };

        try
        {
            var json = JsonSerializer.Serialize(_model);
            var encrypted = ProtectDpapi(Encoding.UTF8.GetBytes(json));
            if (encrypted is null) return;

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(FilePath, encrypted);
        }
        catch
        {
        }
    }

    public void Clear()
    {
        _model = new CredentialsModel();
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
        }
    }

    private static CredentialsModel Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var encrypted = File.ReadAllBytes(FilePath);
                var plain = UnprotectDpapi(encrypted);
                if (plain is not null)
                {
                    var parsed = JsonSerializer.Deserialize<CredentialsModel>(Encoding.UTF8.GetString(plain));
                    if (parsed is not null) return parsed;
                }
            }
        }
        catch
        {
        }

        return new CredentialsModel();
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
            if (!CryptProtectData(ref input, "DreamNotesAutoLogin", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output)) return null;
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
