using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using AntiGulag.Core;
using AntiGulag.Core.Models;

namespace AntiGulag.Service;

[SupportedOSPlatform("windows")]
public sealed class VpnEngineManager : IDisposable
{
    private readonly object _sync = new();
    private readonly object _statsSync = new();
    private readonly JobObjectManager _jobManager = new();
    private readonly Queue<string> _logs = new();
    private Process? _xrayProcess;
    private Process? _tunProcess;

    private long _prevProxyDown;
    private long _prevProxyUp;
    private long _prevDirectDown;
    private long _prevDirectUp;
    private DateTime _lastStatsTime = DateTime.MinValue;

    private long _proxyDownRate;
    private long _proxyUpRate;
    private long _directDownRate;
    private long _directUpRate;

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _xrayProcess is { HasExited: false };
            }
        }
    }

    public string LastError { get; private set; } = "";
    public int LastPingMs { get; private set; } = -1;

    public IpcResponse Start()
    {
        int httpPortForWarmup;

        lock (_sync)
        {
            StopInternal();
            LastError = "";

            var manager = new ProfileManager();
            var active = manager.GetActiveProfile();
            if (active == null)
            {
                LastError = "Нет доступных явок. Добавьте хотя бы один профиль.";
                return BuildStatus(false, LastError);
            }

            if (!File.Exists(AppPaths.XrayExePath))
            {
                LastError = $"Не найден файл ядра: {AppPaths.XrayExePath}";
                AddLog(LastError);
                return BuildStatus(false, LastError);
            }

            if (manager.Settings.Mode == VpnMode.Tun)
            {
                if (!IsAdministrator())
                {
                    LastError = "Для режима TUN запустите AntiGulag.Service от имени администратора (или как службу Windows).";
                    AddLog(LastError);
                    return BuildStatus(false, LastError);
                }

                if (!File.Exists(AppPaths.SingBoxExePath) || !File.Exists(AppPaths.WintunDllPath))
                {
                    LastError = $"Для режима TUN нужны sing-box.exe и wintun.dll в папке {AppPaths.BinDir}";
                    AddLog(LastError);
                    return BuildStatus(false, LastError);
                }
            }

            EnsurePortsAvailable(manager);
            httpPortForWarmup = manager.Settings.HttpPort;

            if (!manager.WriteRuntimeConfig())
            {
                LastError = "Не удалось сформировать конфигурацию Xray.";
                return BuildStatus(false, LastError);
            }

            try
            {
                _xrayProcess = StartManagedProcess(
                    AppPaths.XrayExePath,
                    $"run -c \"{AppPaths.RuntimeConfigPath}\"",
                    "xray");

                if (_xrayProcess == null)
                {
                    LastError = "Не удалось запустить процесс xray.exe.";
                    return BuildStatus(false, LastError);
                }

                Thread.Sleep(350);
                if (_xrayProcess.HasExited)
                {
                    LastError = ExtractLastError("xray") ?? "Процесс xray.exe завершился сразу после запуска.";
                    StopInternal();
                    return BuildStatus(false, LastError);
                }

                if (manager.Settings.Mode == VpnMode.Tun)
                {
                    _tunProcess = StartManagedProcess(
                        AppPaths.SingBoxExePath,
                        $"run -c \"{AppPaths.TunConfigPath}\"",
                        "tun");

                    Thread.Sleep(400);
                    if (_tunProcess == null || _tunProcess.HasExited)
                    {
                        LastError = ExtractLastError("tun") ?? "Не удалось поднять TUN-интерфейс (проверьте журнал ядра).";
                        StopInternal();
                        return BuildStatus(false, LastError);
                    }

                    AddLog("Режим TUN активирован (интерфейс AntiGulagTun / Wintun).");
                }
                else
                {
                    SystemProxyManager.Enable(manager.Settings.HttpPort);
                    AddLog($"Системный прокси включён (127.0.0.1:{manager.Settings.HttpPort}).");
                }

                AddLog($"Туннель запущен: {active.Name} ({active.Address}:{active.Port})");
            }
            catch (Exception ex)
            {
                StopInternal();
                LastError = $"Ошибка запуска: {ex.Message}";
                AddLog(LastError);
                return BuildStatus(false, LastError);
            }
        }

        // Фоновый прогрев TLS/XHTTP-соединения и DNS-кэша сразу после поднятия интерфейсов
        _ = WarmUpTunnelAsync(httpPortForWarmup);

        return BuildStatus(true, "Гойда объявлена!");
    }

    public IpcResponse Stop()
    {
        lock (_sync)
        {
            StopInternal();
            AddLog("Туннель остановлен, сетевые настройки возвращены в норму.");
            return BuildStatus(true, "Туннель остановлен.");
        }
    }

    public async Task<IpcResponse> PingActiveAsync(CancellationToken ct = default)
    {
        var manager = new ProfileManager();
        var active = manager.GetActiveProfile();
        if (active == null)
            return BuildStatus(false, "Нет активного профиля.");

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            if (IsRunning)
            {
                using var handler = new HttpClientHandler
                {
                    Proxy = new WebProxy($"http://127.0.0.1:{manager.Settings.HttpPort}"),
                    UseProxy = true
                };
                using var http = new HttpClient(handler);
                var sw = Stopwatch.StartNew();
                using var response = await http.GetAsync("http://www.gstatic.com/generate_204", timeoutCts.Token);
                sw.Stop();

                LastPingMs = (int)sw.ElapsedMilliseconds;
                return BuildStatus(true, $"Пинг туннеля: {LastPingMs} мс");
            }
            else
            {
                using var tcp = new TcpClient();
                var sw = Stopwatch.StartNew();
                await tcp.ConnectAsync(active.Address, active.Port, timeoutCts.Token);
                sw.Stop();
                LastPingMs = (int)sw.ElapsedMilliseconds;
                return BuildStatus(true, $"TCP-пинг: {LastPingMs} мс");
            }
        }
        catch
        {
            LastPingMs = -1;
            return BuildStatus(false, IsRunning ? "Нет ответа через туннель" : "Сервер не отвечает");
        }
    }

    public IpcResponse BuildStatus(bool success = true, string message = "")
    {
        var manager = new ProfileManager();
        var active = manager.GetActiveProfile();
        var running = IsRunning;

        if (running)
        {
            RefreshTrafficStats(manager.Settings.ApiPort);
        }

        long pDown, pUp, dDown, dUp;
        lock (_statsSync)
        {
            pDown = running ? _proxyDownRate : 0;
            pUp = running ? _proxyUpRate : 0;
            dDown = running ? _directDownRate : 0;
            dUp = running ? _directUpRate : 0;
        }

        List<string> logsCopy;
        lock (_logs)
        {
            logsCopy = [.. _logs];
        }

        return new IpcResponse
        {
            Success = success,
            Message = message,
            IsRunning = running,
            ActiveMode = manager.Settings.Mode,
            ActiveProfileName = active?.Name ?? "Не выбрано",
            PingMs = LastPingMs,
            ProxyDownBytesPerSec = pDown,
            ProxyUpBytesPerSec = pUp,
            DirectDownBytesPerSec = dDown,
            DirectUpBytesPerSec = dUp,
            LastError = LastError,
            RecentLogs = logsCopy
        };
    }

    private async Task WarmUpTunnelAsync(int httpPort)
    {
        try
        {
            await Task.Delay(500);
            if (!IsRunning) return;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var handler = new HttpClientHandler
            {
                Proxy = new WebProxy($"http://127.0.0.1:{httpPort}"),
                UseProxy = true
            };
            using var http = new HttpClient(handler);
            using var _ = await http.GetAsync("http://www.gstatic.com/generate_204", cts.Token);
        }
        catch
        {
        }
    }

    private void RefreshTrafficStats(int apiPort)
    {
        if (!File.Exists(AppPaths.XrayExePath))
            return;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = AppPaths.XrayExePath,
                Arguments = $"api statsquery --server=127.0.0.1:{apiPort}",
                WorkingDirectory = AppPaths.BinDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return;

            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(500))
            {
                try { proc.Kill(); } catch { }
                return;
            }

            if (string.IsNullOrWhiteSpace(output))
                return;

            using var doc = JsonDocument.Parse(output);
            if (!doc.RootElement.TryGetProperty("stat", out var statArray) || statArray.ValueKind != JsonValueKind.Array)
                return;

            long curProxyDown = 0, curProxyUp = 0, curDirectDown = 0, curDirectUp = 0;

            foreach (var item in statArray.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameProp))
                    continue;

                var name = nameProp.GetString();
                long val = 0;
                if (item.TryGetProperty("value", out var valProp))
                {
                    if (valProp.ValueKind == JsonValueKind.Number)
                        valProp.TryGetInt64(out val);
                    else if (valProp.ValueKind == JsonValueKind.String)
                        long.TryParse(valProp.GetString(), out val);
                }

                switch (name)
                {
                    case "outbound>>>proxy>>>traffic>>>downlink":
                        curProxyDown = val;
                        break;
                    case "outbound>>>proxy>>>traffic>>>uplink":
                        curProxyUp = val;
                        break;
                    case "outbound>>>direct>>>traffic>>>downlink":
                        curDirectDown = val;
                        break;
                    case "outbound>>>direct>>>traffic>>>uplink":
                        curDirectUp = val;
                        break;
                }
            }

            var now = DateTime.UtcNow;
            lock (_statsSync)
            {
                if (_lastStatsTime != DateTime.MinValue)
                {
                    var elapsedSec = (now - _lastStatsTime).TotalSeconds;
                    if (elapsedSec >= 0.2)
                    {
                        _proxyDownRate = Math.Max(0, (long)((curProxyDown - _prevProxyDown) / elapsedSec));
                        _proxyUpRate = Math.Max(0, (long)((curProxyUp - _prevProxyUp) / elapsedSec));
                        _directDownRate = Math.Max(0, (long)((curDirectDown - _prevDirectDown) / elapsedSec));
                        _directUpRate = Math.Max(0, (long)((curDirectUp - _prevDirectUp) / elapsedSec));
                    }
                }

                _prevProxyDown = curProxyDown;
                _prevProxyUp = curProxyUp;
                _prevDirectDown = curDirectDown;
                _prevDirectUp = curDirectUp;
                _lastStatsTime = now;
            }
        }
        catch
        {
        }
    }

    private void ResetTrafficStats()
    {
        lock (_statsSync)
        {
            _prevProxyDown = 0;
            _prevProxyUp = 0;
            _prevDirectDown = 0;
            _prevDirectUp = 0;
            _proxyDownRate = 0;
            _proxyUpRate = 0;
            _directDownRate = 0;
            _directUpRate = 0;
            _lastStatsTime = DateTime.MinValue;
        }
    }

    private void EnsurePortsAvailable(ProfileManager manager)
    {
        var busyPorts = IPGlobalProperties.GetIPGlobalProperties()
            .GetActiveTcpListeners()
            .Select(ep => ep.Port)
            .ToHashSet();

        var reserved = new HashSet<int>();
        bool changed = false;

        int freeSocks = FindFreePort(manager.Settings.SocksPort, 20808, busyPorts, reserved);
        if (freeSocks != manager.Settings.SocksPort)
        {
            AddLog($"Порт SOCKS {manager.Settings.SocksPort} занят — переключено на {freeSocks}.");
            manager.Settings.SocksPort = freeSocks;
            changed = true;
        }

        int freeHttp = FindFreePort(manager.Settings.HttpPort, 20809, busyPorts, reserved);
        if (freeHttp != manager.Settings.HttpPort)
        {
            AddLog($"Порт HTTP {manager.Settings.HttpPort} занят — переключено на {freeHttp}.");
            manager.Settings.HttpPort = freeHttp;
            changed = true;
        }

        int freeApi = FindFreePort(manager.Settings.ApiPort, 20810, busyPorts, reserved);
        if (freeApi != manager.Settings.ApiPort)
        {
            manager.Settings.ApiPort = freeApi;
            changed = true;
        }

        int freeForceProxy = FindFreePort(manager.Settings.ForceProxySocksPort, 20811, busyPorts, reserved);
        if (freeForceProxy != manager.Settings.ForceProxySocksPort)
        {
            manager.Settings.ForceProxySocksPort = freeForceProxy;
            changed = true;
        }

        if (changed)
        {
            manager.Save();
        }
    }

    private static int FindFreePort(int currentPort, int fallbackStart, HashSet<int> busyPorts, HashSet<int> reserved)
    {
        if (!busyPorts.Contains(currentPort) && !reserved.Contains(currentPort))
        {
            reserved.Add(currentPort);
            return currentPort;
        }

        int candidate = fallbackStart;
        while (busyPorts.Contains(candidate) || reserved.Contains(candidate))
        {
            candidate++;
        }

        reserved.Add(candidate);
        return candidate;
    }

    private string? ExtractLastError(string tag)
    {
        lock (_logs)
        {
            var line = _logs.LastOrDefault(l =>
                l.Contains($"[{tag}]", StringComparison.OrdinalIgnoreCase) &&
                (l.Contains("Failed", StringComparison.OrdinalIgnoreCase) ||
                 l.Contains("FATAL", StringComparison.OrdinalIgnoreCase) ||
                 l.Contains("error", StringComparison.OrdinalIgnoreCase)));

            return line;
        }
    }

    private Process? StartManagedProcess(string exePath, string args, string tag)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = args,
            WorkingDirectory = AppPaths.BinDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AddLog($"[{tag}] {e.Data}"); };
        proc.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) AddLog($"[{tag}] {e.Data}"); };
        proc.Exited += (_, _) => AddLog($"Процесс {tag} завершил работу.");

        if (!proc.Start())
            return null;

        _jobManager.AssignProcess(proc);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return proc;
    }

    private void StopInternal()
    {
        KillProcessSafe(ref _tunProcess);

        try
        {
            SystemProxyManager.Disable();
        }
        catch { }

        KillProcessSafe(ref _xrayProcess);
        ResetTrafficStats();
    }

    private static void KillProcessSafe(ref Process? proc)
    {
        if (proc == null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(2000);
            }
        }
        catch { }
        finally
        {
            proc.Dispose();
            proc = null;
        }
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    private void AddLog(string line)
    {
        lock (_logs)
        {
            _logs.Enqueue($"[{DateTime.Now:HH:mm:ss}] {line}");
            while (_logs.Count > 120)
                _logs.Dequeue();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            StopInternal();
        }
        _jobManager.Dispose();
    }
}