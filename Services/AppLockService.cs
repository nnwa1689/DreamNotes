using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DreamNotes.Services;

public sealed class AppLockService
{
    private sealed class LockConfig
    {
        public bool IsEnabled { get; set; }
        public bool LockOnMinimize { get; set; } = true;
        public string SaltBase64 { get; set; } = string.Empty;
        public string HashBase64 { get; set; } = string.Empty;
    }

    private static string ConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DreamNotes",
        "applock.json");

    private LockConfig _config;

    public bool IsEnabled => _config.IsEnabled && !string.IsNullOrEmpty(_config.HashBase64);
    public bool LockOnMinimize => _config.LockOnMinimize;

    public AppLockService()
    {
        _config = Load();
    }

    public void SetPassword(string password, bool lockOnMinimize)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = ComputeHash(password, salt);

        _config = new LockConfig
        {
            IsEnabled = true,
            LockOnMinimize = lockOnMinimize,
            SaltBase64 = Convert.ToBase64String(salt),
            HashBase64 = Convert.ToBase64String(hash)
        };

        Save();
    }

    public void UpdateLockOnMinimize(bool lockOnMinimize)
    {
        _config.LockOnMinimize = lockOnMinimize;
        Save();
    }

    public bool VerifyPassword(string password)
    {
        if (!IsEnabled) return true;

        try
        {
            var salt = Convert.FromBase64String(_config.SaltBase64);
            var expected = Convert.FromBase64String(_config.HashBase64);
            var actual = ComputeHash(password, salt);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch
        {
            return false;
        }
    }

    public void DisablePassword()
    {
        _config = new LockConfig { IsEnabled = false, LockOnMinimize = true };
        Save();
    }

    private static byte[] ComputeHash(string password, byte[] salt)
    {
        var pwdBytes = Encoding.UTF8.GetBytes(password ?? string.Empty);
        var combined = new byte[salt.Length + pwdBytes.Length];
        Buffer.BlockCopy(salt, 0, combined, 0, salt.Length);
        Buffer.BlockCopy(pwdBytes, 0, combined, salt.Length, pwdBytes.Length);
        return SHA256.HashData(combined);
    }

    private static LockConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var cfg = JsonSerializer.Deserialize<LockConfig>(File.ReadAllText(ConfigPath));
                if (cfg is not null) return cfg;
            }
        }
        catch
        {
        }

        return new LockConfig();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }
}
