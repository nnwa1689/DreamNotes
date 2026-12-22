using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace DreamNotes.Services;

/// <summary>
/// Encrypts (Windows DPAPI) and persists iCloud / Apple ID cookies—including session-only
/// auth tokens—so DreamNotes stays signed in across restarts.
/// </summary>
public sealed class CookiePersistenceService
{
    private static readonly string[] AuthOrigins =
    [
        "https://www.icloud.com/",
        "https://icloud.com/",
        "https://idmsa.apple.com/",
        "https://appleid.apple.com/",
        "https://setup.icloud.com/"
    ];

    private static string SessionFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DreamNotes",
        "session.dpapi");

    private sealed class StoredCookie
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string Domain { get; set; } = string.Empty;
        public string Path { get; set; } = "/";
        public bool IsHttpOnly { get; set; }
        public bool IsSecure { get; set; }
        public bool IsSession { get; set; }
        public int SameSite { get; set; }
        public double ExpiresUnixSeconds { get; set; }
    }

    public async Task<int> RestoreCookiesAsync(CoreWebView2 core)
    {
        if (!File.Exists(SessionFilePath))
        {
            return 0;
        }

        try
        {
            var encrypted = await File.ReadAllBytesAsync(SessionFilePath);
            var plainBytes = UnprotectDpapi(encrypted);
            if (plainBytes is null)
            {
                return 0;
            }

            var json = Encoding.UTF8.GetString(plainBytes);
            var cookies = JsonSerializer.Deserialize<List<StoredCookie>>(json);
            if (cookies is null || cookies.Count == 0)
            {
                return 0;
            }

            var nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var restored = 0;

            foreach (var item in cookies)
            {
                if (string.IsNullOrEmpty(item.Name) || string.IsNullOrEmpty(item.Domain))
                {
                    continue;
                }

                // Skip cookies that have already genuinely expired
                if (!item.IsSession && item.ExpiresUnixSeconds > 0 && item.ExpiresUnixSeconds < nowUnix)
                {
                    continue;
                }

                try
                {
                    var ck = core.CookieManager.CreateCookie(item.Name, item.Value, item.Domain, item.Path);
                    ck.IsHttpOnly = item.IsHttpOnly;
                    ck.IsSecure = item.IsSecure;
                    ck.SameSite = (CoreWebView2CookieSameSiteKind)item.SameSite;

                    if (item.IsSession)
                    {
                        // Promote session-only auth cookies so WebView2 keeps them across restarts
                        ck.Expires = DateTime.UtcNow.AddDays(14);
                    }
                    else if (item.ExpiresUnixSeconds > nowUnix)
                    {
                        ck.Expires = DateTimeOffset.FromUnixTimeSeconds((long)item.ExpiresUnixSeconds).UtcDateTime;
                    }

                    core.CookieManager.AddOrUpdateCookie(ck);
                    restored++;
                }
                catch
                {
                    // Skip any malformed cookie
                }
            }

            return restored;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<int> SaveCookiesAsync(CoreWebView2 core, string? extraOrigin = null)
    {
        try
        {
            // Passing empty string returns ALL cookies across all Apple/iCloud subdomains in the profile
            var allCookies = await core.CookieManager.GetCookiesAsync(string.Empty);
            var map = new Dictionary<string, StoredCookie>(StringComparer.OrdinalIgnoreCase);
            var hasAuthToken = false;

            foreach (var c in allCookies)
            {
                if (!IsAppleCookieDomain(c.Domain))
                {
                    continue;
                }

                if (c.Name.StartsWith("X-APPLE-WEBAUTH-TOKEN", StringComparison.OrdinalIgnoreCase)
                    || c.Name.StartsWith("X-APPLE-WEBAUTH-USER", StringComparison.OrdinalIgnoreCase)
                    || c.Name.StartsWith("X-APPLE-WEBAUTH-LOGIN", StringComparison.OrdinalIgnoreCase))
                {
                    hasAuthToken = true;
                }

                var key = $"{c.Domain}|{c.Path}|{c.Name}";
                double expUnix = 0;
                if (!c.IsSession && c.Expires > DateTime.UnixEpoch)
                {
                    expUnix = new DateTimeOffset(c.Expires.ToUniversalTime()).ToUnixTimeSeconds();
                }

                map[key] = new StoredCookie
                {
                    Name = c.Name,
                    Value = c.Value,
                    Domain = c.Domain,
                    Path = c.Path,
                    IsHttpOnly = c.IsHttpOnly,
                    IsSecure = c.IsSecure,
                    IsSession = c.IsSession,
                    SameSite = (int)c.SameSite,
                    ExpiresUnixSeconds = expUnix
                };
            }

            // Never overwrite a saved logged-in session with logged-out cookies!
            if (map.Count == 0 || !hasAuthToken)
            {
                return 0;
            }

            var json = JsonSerializer.Serialize(map.Values.ToList());
            var encrypted = ProtectDpapi(Encoding.UTF8.GetBytes(json));
            if (encrypted is null)
            {
                return 0;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(SessionFilePath)!);
            await File.WriteAllBytesAsync(SessionFilePath, encrypted);
            return map.Count;
        }
        catch
        {
            return 0;
        }
    }

    private static bool IsAppleCookieDomain(string domain)
    {
        var d = domain.TrimStart('.');
        return d.Equals("icloud.com", StringComparison.OrdinalIgnoreCase)
            || d.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase)
            || d.Equals("apple.com", StringComparison.OrdinalIgnoreCase)
            || d.EndsWith(".apple.com", StringComparison.OrdinalIgnoreCase);
    }

    public void ClearSavedSession()
    {
        try
        {
            if (File.Exists(SessionFilePath))
            {
                File.Delete(SessionFilePath);
            }
        }
        catch
        {
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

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

            if (!CryptProtectData(ref input, "DreamNotesSession", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output))
            {
                return null;
            }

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

            if (!CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out output))
            {
                return null;
            }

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
