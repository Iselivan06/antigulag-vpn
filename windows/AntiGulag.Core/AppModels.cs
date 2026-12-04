using System.Text.Json.Serialization;

namespace AntiGulag.Core.Models;

public enum VpnMode
{
    SystemProxy,
    Tun
}

public enum RoutingProfile
{
    BypassRussia,   // Всё, кроме РФ
    BlockedOnly,    // Заблокированное
    Global          // Всё
}

public class ProfileItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Новая явка";
    public string RawUri { get; set; } = "";

    public string Uuid { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; } = 443;

    // Параметры транспорта и маскировки
    public string Security { get; set; } = "none";       // reality, tls, none
    public string Network { get; set; } = "tcp";         // tcp, xhttp, ws, grpc
    public string Flow { get; set; } = "";               // xtls-rprx-vision
    public string Sni { get; set; } = "";
    public string PublicKey { get; set; } = "";          // pbk (Reality)
    public string ShortId { get; set; } = "";            // sid (Reality)
    public string Fingerprint { get; set; } = "chrome";  // fp
    public string Path { get; set; } = "/";              // ws / xhttp
    public string Host { get; set; } = "";               // ws / xhttp host
    public string ServiceName { get; set; } = "";        // grpc
    public string XhttpMode { get; set; } = "auto";      // xhttp mode
    public string XhttpExtra { get; set; } = "";         // JSON-параметр extra для xhttp

    // Для синхронизации с Gist / подписками
    public string? SubscriptionUrl { get; set; }

    [JsonIgnore]
    public bool IsSubscription => !string.IsNullOrWhiteSpace(SubscriptionUrl);

    [JsonIgnore]
    public bool CanEdit => string.IsNullOrWhiteSpace(SubscriptionUrl);

    [JsonIgnore]
    public int PingMs { get; set; } = -1;
}

public class RoutingRule
{
    public string Pattern { get; set; } = "";
    public string Outbound { get; set; } = "proxy";
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore]
    public string OutboundLabel => string.Equals(Outbound, "direct", StringComparison.OrdinalIgnoreCase)
        ? "В обход"
        : "В туннель";
}

public class AppRoutingRule
{
    public string ProcessName { get; set; } = "";
    public string Outbound { get; set; } = "direct"; // "proxy" или "direct"
    public bool IsEnabled { get; set; } = true;

    [JsonIgnore]
    public string OutboundLabel => string.Equals(Outbound, "direct", StringComparison.OrdinalIgnoreCase)
        ? "В обход"
        : "В туннель";
}

public class AppSettings
{
    public string? ActiveProfileId { get; set; }
    public VpnMode Mode { get; set; } = VpnMode.Tun;
    public RoutingProfile RoutingMode { get; set; } = RoutingProfile.BypassRussia;

    // Единый игровой режим (жёстко фиксирует профиль BlockedOnly, прямой P2P и LAN)
    public bool GamingMode { get; set; } = false;

    // Фильтр рекламы (работает независимо от выбранного профиля маршрутизации)
    public bool GeoBlockAds { get; set; } = false;

    public bool AutoStart { get; set; } = false;

    public int SocksPort { get; set; } = 10808;
    public int HttpPort { get; set; } = 10809;
    public int ApiPort { get; set; } = 10810;
    public int ForceProxySocksPort { get; set; } = 10811;

    public string CustomDns { get; set; } = "1.1.1.1";
    public List<string> SubscriptionUrls { get; set; } = [];
    public List<RoutingRule> CustomRules { get; set; } = [];
    public List<AppRoutingRule> AppRules { get; set; } = [];

    // Устаревшее поле для автоматической миграции старого settings.json
    public List<string> ExcludedApps { get; set; } = [];
}