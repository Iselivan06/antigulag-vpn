namespace AntiGulag.Core;

public static class GeoDataUpdater
{
    public const string GeoIpUrl = "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geoip.dat";
    public const string GeoSiteUrl = "https://raw.githubusercontent.com/runetfreedom/russia-v2ray-rules-dat/release/geosite.dat";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static string GeoIpPath => Path.Combine(AppPaths.BinDir, "geoip.dat");
    public static string GeoSitePath => Path.Combine(AppPaths.BinDir, "geosite.dat");

    private static string GeoIpTempPath => GeoIpPath + ".tmp";
    private static string GeoSiteTempPath => GeoSitePath + ".tmp";

    public static string GetStatusSummary()
    {
        var ipInfo = FormatFileStatus("geoip.dat", GeoIpPath);
        var siteInfo = FormatFileStatus("geosite.dat", GeoSitePath);
        return $"{ipInfo}  •  {siteInfo}";
    }

    /// <summary>
    /// Шаг 1: скачивает базы во временные файлы (можно выполнять при включённом VPN).
    /// </summary>
    public static async Task DownloadStagedAsync(CancellationToken ct = default)
    {
        AppPaths.EnsureCreated();
        await DownloadAndVerifyAsync(GeoIpUrl, GeoIpTempPath, minBytes: 100_000, ct);
        await DownloadAndVerifyAsync(GeoSiteUrl, GeoSiteTempPath, minBytes: 100_000, ct);
    }

    /// <summary>
    /// Шаг 2: подменяет рабочие файлы (выполняется при остановленном xray.exe, чтобы Windows не блокировала файлы).
    /// </summary>
    public static void CommitStagedFiles()
    {
        if (File.Exists(GeoIpTempPath))
            File.Move(GeoIpTempPath, GeoIpPath, overwrite: true);

        if (File.Exists(GeoSiteTempPath))
            File.Move(GeoSiteTempPath, GeoSitePath, overwrite: true);
    }

    private static async Task DownloadAndVerifyAsync(string url, string destination, long minBytes, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using (var remoteStream = await response.Content.ReadAsStreamAsync(ct))
        await using (var fileStream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await remoteStream.CopyToAsync(fileStream, ct);
        }

        var info = new FileInfo(destination);
        if (!info.Exists || info.Length < minBytes)
        {
            if (info.Exists) info.Delete();
            throw new InvalidOperationException($"Скачанный файл {Path.GetFileName(destination)} повреждён или слишком мал.");
        }
    }

    private static string FormatFileStatus(string label, string path)
    {
        if (!File.Exists(path))
            return $"{label}: отсутствует";

        var fi = new FileInfo(path);
        var sizeMb = fi.Length / (1024.0 * 1024.0);
        return $"{label}: {sizeMb:F1} МБ (обн. {fi.LastWriteTime:dd.MM.yyyy HH:mm})";
    }
}