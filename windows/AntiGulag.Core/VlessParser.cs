using System.Text;
using AntiGulag.Core.Models;

namespace AntiGulag.Core;

public static class VlessParser
{
    public static ProfileItem? Parse(string rawUri, string? subscriptionUrl = null)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
            return null;

        var trimmed = rawUri.Trim();
        if (!trimmed.StartsWith("vless://", StringComparison.OrdinalIgnoreCase))
            return null;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return null;

        var uuid = Uri.UnescapeDataString(uri.UserInfo);
        if (string.IsNullOrWhiteSpace(uuid) || string.IsNullOrWhiteSpace(uri.Host))
            return null;

        var query = ParseQuery(uri.Query);
        var fragment = uri.Fragment.TrimStart('#');
        var name = string.IsNullOrWhiteSpace(fragment)
            ? $"{uri.Host}:{uri.Port}"
            : Uri.UnescapeDataString(fragment);

        return new ProfileItem
        {
            Name = name,
            RawUri = trimmed,
            Uuid = uuid,
            Address = uri.Host.Trim('[', ']'),
            Port = uri.Port > 0 ? uri.Port : 443,
            Security = GetParam(query, "security", "none"),
            Network = GetParam(query, "type", "tcp"),
            Flow = GetParam(query, "flow", ""),
            Sni = GetParam(query, "sni", ""),
            PublicKey = GetParam(query, "pbk", ""),
            ShortId = GetParam(query, "sid", ""),
            Fingerprint = GetParam(query, "fp", "chrome"),
            Path = GetParam(query, "path", "/"),
            Host = GetParam(query, "host", ""),
            ServiceName = GetParam(query, "serviceName", ""),
            XhttpMode = GetParam(query, "mode", "auto"),
            XhttpExtra = GetParam(query, "extra", ""),
            SubscriptionUrl = subscriptionUrl
        };
    }

    public static string ToUri(ProfileItem profile)
    {
        var queryParams = new List<string>
        {
            "encryption=none",
            $"security={Uri.EscapeDataString(profile.Security)}",
            $"type={Uri.EscapeDataString(profile.Network)}"
        };

        if (!string.IsNullOrWhiteSpace(profile.Flow))
            queryParams.Add($"flow={Uri.EscapeDataString(profile.Flow)}");

        if (!string.IsNullOrWhiteSpace(profile.Sni))
            queryParams.Add($"sni={Uri.EscapeDataString(profile.Sni)}");

        if (!string.IsNullOrWhiteSpace(profile.Fingerprint))
            queryParams.Add($"fp={Uri.EscapeDataString(profile.Fingerprint)}");

        if (profile.Security.Equals("reality", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(profile.PublicKey))
                queryParams.Add($"pbk={Uri.EscapeDataString(profile.PublicKey)}");
            if (!string.IsNullOrWhiteSpace(profile.ShortId))
                queryParams.Add($"sid={Uri.EscapeDataString(profile.ShortId)}");
        }

        if (!string.IsNullOrWhiteSpace(profile.Host))
            queryParams.Add($"host={Uri.EscapeDataString(profile.Host)}");

        if (!string.IsNullOrWhiteSpace(profile.Path))
            queryParams.Add($"path={Uri.EscapeDataString(profile.Path)}");

        if (profile.Network.Equals("grpc", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(profile.ServiceName))
        {
            queryParams.Add($"serviceName={Uri.EscapeDataString(profile.ServiceName)}");
        }

        if (profile.Network.Equals("xhttp", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(profile.XhttpMode))
                queryParams.Add($"mode={Uri.EscapeDataString(profile.XhttpMode)}");
            if (!string.IsNullOrWhiteSpace(profile.XhttpExtra))
                queryParams.Add($"extra={Uri.EscapeDataString(profile.XhttpExtra)}");
        }

        var hostFormatted = profile.Address.Contains(':') && !profile.Address.StartsWith('[')
            ? $"[{profile.Address}]"
            : profile.Address;

        var query = string.Join("&", queryParams);
        var fragment = Uri.EscapeDataString(profile.Name);
        return $"vless://{Uri.EscapeDataString(profile.Uuid)}@{hostFormatted}:{profile.Port}?{query}#{fragment}";
    }

    public static List<ProfileItem> ParseSubscription(string content, string sourceUrl)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        var text = content.Trim();

        if (!text.Contains("vless://", StringComparison.OrdinalIgnoreCase))
        {
            text = TryDecodeBase64(text) ?? text;
        }

        var result = new List<ProfileItem>();
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

        foreach (var line in lines)
        {
            var profile = Parse(line, sourceUrl);
            if (profile != null)
                result.Add(profile);
        }

        return result;
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
            return dict;

        var pairs = query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var pair in pairs)
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;

            var key = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
            var val = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            dict[key] = val;
        }
        return dict;
    }

    private static string GetParam(Dictionary<string, string> query, string key, string fallback) =>
        query.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : fallback;

    private static string? TryDecodeBase64(string input)
    {
        try
        {
            var normalized = input.Replace('-', '+').Replace('_', '/');
            var pad = normalized.Length % 4;
            if (pad > 0) normalized += new string('=', 4 - pad);
            return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch
        {
            return null;
        }
    }
}