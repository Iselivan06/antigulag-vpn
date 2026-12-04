using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace AntiGulag.Service;

[SupportedOSPlatform("windows")]
public static class SystemProxyManager
{
    private const string InternetSettingsSubKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
    private const string BypassList = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;*.ru;*.su;*.xn--p1ai;<local>";

    public static void Enable(int httpPort)
    {
        var server = $"127.0.0.1:{httpPort}";
        ApplyToAllLoadedUserHives(key =>
        {
            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", server, RegistryValueKind.String);
            key.SetValue("ProxyOverride", BypassList, RegistryValueKind.String);
        });
        NotifySystem();
    }

    public static void Disable()
    {
        ApplyToAllLoadedUserHives(key =>
        {
            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        });
        NotifySystem();
    }

    private static void ApplyToAllLoadedUserHives(Action<RegistryKey> action)
    {
        // 1. Текущий пользователь (работает при запуске от имени пользователя)
        try
        {
            using var currentKey = Registry.CurrentUser.OpenSubKey(InternetSettingsSubKey, writable: true);
            if (currentKey != null)
                action(currentKey);
        }
        catch { }

        // 2. Все активные пользовательские сессии (работает при запуске службы от LocalSystem)
        try
        {
            foreach (var sid in Registry.Users.GetSubKeyNames())
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase) ||
                    sid.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var userKey = Registry.Users.OpenSubKey($@"{sid}\{InternetSettingsSubKey}", writable: true);
                if (userKey != null)
                    action(userKey);
            }
        }
        catch { }
    }

    private static void NotifySystem()
    {
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
        InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
    }

    private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
    private const int INTERNET_OPTION_REFRESH = 37;

    [DllImport("wininet.dll", SetLastError = true)]
    private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);
}