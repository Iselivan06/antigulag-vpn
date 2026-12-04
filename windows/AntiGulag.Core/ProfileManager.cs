using System.Text.Json;
using AntiGulag.Core.Models;
using System.Net.Http.Headers;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using AntiGulag.Core.Models;

namespace AntiGulag.Core;

public static class AppPaths
{
    public static string BaseDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "AntiGulag");

    public static string BinDir { get; } = Path.Combine(BaseDir, "bin");
    public static string ProfilesPath { get; } = Path.Combine(BaseDir, "profiles.json");
    public static string SettingsPath { get; } = Path.Combine(BaseDir, "settings.json");
    public static string RuntimeConfigPath { get; } = Path.Combine(BaseDir, "xray-config.json");
    public static string TunConfigPath { get; } = Path.Combine(BaseDir, "singbox-tun.json");
    public static string XrayExePath { get; } = Path.Combine(BinDir, "xray.exe");
    public static string SingBoxExePath { get; } = Path.Combine(BinDir, "sing-box.exe");
    public static string WintunDllPath { get; } = Path.Combine(BinDir, "wintun.dll");

    public static void EnsureCreated()
    {
        var dirInfo = Directory.CreateDirectory(BaseDir);
        Directory.CreateDirectory(BinDir);

        try
        {
            var security = dirInfo.GetAccessControl();
            var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            security.AddAccessRule(new FileSystemAccessRule(
                usersSid,
                FileSystemRights.Modify,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(security);
        }
        catch
        {
            // При запуске от обычного пользователя права на папку уже выданы службой или установщиком
        }
    }
}

public class ProfileManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public List<ProfileItem> Profiles { get; private set; } = [];
    public AppSettings Settings { get; private set; } = new();

    public ProfileManager()
    {
        AppPaths.EnsureCreated();
        Load();
    }

    public void Load()
    {
        if (File.Exists(AppPaths.ProfilesPath))
        {
            var json = File.ReadAllText(AppPaths.ProfilesPath);
            var loaded = JsonSerializer.Deserialize<List<ProfileItem>>(json) ?? [];

            for (int i = 0; i < loaded.Count; i++)
            {
                var item = loaded[i];
                if (!string.IsNullOrWhiteSpace(item.RawUri))
                {
                    var reparsed = VlessParser.Parse(item.RawUri, item.SubscriptionUrl);
                    if (reparsed != null)
                    {
                        reparsed.Id = item.Id;
                        reparsed.Name = item.Name;
                        loaded[i] = reparsed;
                    }
                }
            }

            Profiles = loaded;
        }

        if (File.Exists(AppPaths.SettingsPath))
        {
            var json = File.ReadAllText(AppPaths.SettingsPath);
            Settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();

            // Миграция старого списка ExcludedApps в AppRules
            if (Settings.ExcludedApps.Count > 0)
            {
                foreach (var legacyApp in Settings.ExcludedApps)
                {
                    if (!string.IsNullOrWhiteSpace(legacyApp) &&
                        !Settings.AppRules.Any(r => string.Equals(r.ProcessName, legacyApp.Trim(), StringComparison.OrdinalIgnoreCase)))
                    {
                        Settings.AppRules.Add(new AppRoutingRule
                        {
                            ProcessName = legacyApp.Trim(),
                            Outbound = "direct",
                            IsEnabled = true
                        });
                    }
                }
                Settings.ExcludedApps.Clear();
                Save();
            }
        }
    }

    public void Save()
    {
        AppPaths.EnsureCreated();
        File.WriteAllText(AppPaths.ProfilesPath, JsonSerializer.Serialize(Profiles, JsonOptions));
        File.WriteAllText(AppPaths.SettingsPath, JsonSerializer.Serialize(Settings, JsonOptions));
    }

    public ProfileItem? GetActiveProfile()
    {
        if (Profiles.Count == 0)
            return null;

        return Profiles.FirstOrDefault(p => p.Id == Settings.ActiveProfileId) ?? Profiles[0];
    }

    public void SetActiveProfile(string profileId)
    {
        if (Profiles.Any(p => p.Id == profileId))
        {
            Settings.ActiveProfileId = profileId;
            Save();
        }
    }

    public ProfileItem? AddFromUri(string rawUri)
    {
        var parsed = VlessParser.Parse(rawUri);
        if (parsed == null)
            return null;

        Profiles.Add(parsed);
        Settings.ActiveProfileId ??= parsed.Id;
        Save();
        return parsed;
    }

    public bool UpdateManualProfile(ProfileItem updated)
    {
        var index = Profiles.FindIndex(p => p.Id == updated.Id);
        if (index < 0)
            return false;

        if (Profiles[index].IsSubscription)
            return false;

        updated.SubscriptionUrl = null;
        updated.RawUri = VlessParser.ToUri(updated);
        Profiles[index] = updated;
        Save();
        return true;
    }

    public void RemoveProfile(string profileId)
    {
        Profiles.RemoveAll(p => p.Id == profileId);
        if (Settings.ActiveProfileId == profileId)
        {
            Settings.ActiveProfileId = Profiles.FirstOrDefault()?.Id;
        }
        Save();
    }

    public async Task<int> SyncSubscriptionsAsync(CancellationToken ct = default)
    {
        if (Settings.SubscriptionUrls.Count == 0)
            return 0;

        var activeBefore = GetActiveProfile();
        var addedTotal = 0;

        foreach (var subUrl in Settings.SubscriptionUrls.ToList())
        {
            try
            {
                var content = await Http.GetStringAsync(subUrl, ct);
                var fetched = VlessParser.ParseSubscription(content, subUrl);
                if (fetched.Count == 0)
                    continue;

                Profiles.RemoveAll(p => string.Equals(p.SubscriptionUrl, subUrl, StringComparison.OrdinalIgnoreCase));
                Profiles.AddRange(fetched);
                addedTotal += fetched.Count;
            }
            catch
            {
            }
        }

        if (activeBefore != null)
        {
            var matched = Profiles.FirstOrDefault(p => p.Id == activeBefore.Id)
                          ?? Profiles.FirstOrDefault(p => p.RawUri == activeBefore.RawUri)
                          ?? Profiles.FirstOrDefault(p => p.Name == activeBefore.Name);

            Settings.ActiveProfileId = matched?.Id ?? Profiles.FirstOrDefault()?.Id;
        }
        else
        {
            Settings.ActiveProfileId = Profiles.FirstOrDefault()?.Id;
        }

        Save();
        return addedTotal;
    }

    public bool WriteRuntimeConfig()
    {
        var active = GetActiveProfile();
        if (active == null)
            return false;

        var xrayJson = ConfigBuilder.BuildXrayConfig(active, Settings);
        File.WriteAllText(AppPaths.RuntimeConfigPath, xrayJson);

        if (Settings.Mode == VpnMode.Tun)
        {
            var tunJson = ConfigBuilder.BuildSingBoxTunConfig(active, Settings);
            File.WriteAllText(AppPaths.TunConfigPath, tunJson);
        }

        return true;
    }
}