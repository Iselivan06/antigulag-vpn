using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AntiGulag.Core;

namespace AntiGulag.UI;

public static class ServiceClient
{
    public static async Task<IpcResponse> SendCommandAsync(IpcCommandType command, int timeoutMs = 2500)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                IpcConstants.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous);

            using var cts = new CancellationTokenSource(timeoutMs);
            await client.ConnectAsync(cts.Token);

            using var writer = new StreamWriter(client, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);

            var requestJson = JsonSerializer.Serialize(new IpcRequest { Command = command });
            await writer.WriteLineAsync(requestJson);

            var responseLine = await reader.ReadLineAsync(cts.Token);
            if (string.IsNullOrWhiteSpace(responseLine))
            {
                return new IpcResponse
                {
                    Success = false,
                    Message = "Пустой ответ от службы."
                };
            }

            return JsonSerializer.Deserialize<IpcResponse>(responseLine)
                   ?? new IpcResponse { Success = false, Message = "Ошибка разбора ответа." };
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return new IpcResponse
            {
                Success = false,
                IsRunning = false,
                Message = "Фоновая служба AntiGulag.Service не запущена."
            };
        }
        catch (Exception ex)
        {
            return new IpcResponse
            {
                Success = false,
                IsRunning = false,
                Message = $"Нет связи со службой: {ex.Message}"
            };
        }
    }

    public static async Task<(bool Ok, string Error)> EnsureServiceRunningAsync(bool requireAdmin)
    {
        // Проверяем, отвечает ли уже запущенная служба
        var ping = await SendCommandAsync(IpcCommandType.GetStatus, timeoutMs: 400);
        if (ping.Success || !ping.Message.Contains("не запущена", StringComparison.OrdinalIgnoreCase))
            return (true, "");

        var serviceExe = FindServiceExecutable();
        if (serviceExe == null)
        {
            return (false, "Не найден AntiGulag.Service.exe. Соберите решение (Ctrl+Shift+B) или запустите службу из Visual Studio.");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = serviceExe,
                WorkingDirectory = Path.GetDirectoryName(serviceExe)!,
                UseShellExecute = true,
                Verb = requireAdmin ? "runas" : "",
                WindowStyle = ProcessWindowStyle.Minimized
            };

            Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Запуск отменён: для режима TUN требуются права администратора.");
        }
        catch (Exception ex)
        {
            return (false, $"Не удалось запустить службу: {ex.Message}");
        }

        // Ждём до 4 секунд, пока служба поднимет Named Pipe
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(250);
            var check = await SendCommandAsync(IpcCommandType.GetStatus, timeoutMs: 300);
            if (check.Success || !check.Message.Contains("не запущена", StringComparison.OrdinalIgnoreCase))
                return (true, "");
        }

        return (false, "Служба запустилась, но не успела открыть канал связи.");
    }

    private static string? FindServiceExecutable()
    {
        // 1. Рабочая папка в ProgramData (для готовой сборки)
        var installedPath = Path.Combine(AppPaths.BinDir, "AntiGulag.Service.exe");
        if (File.Exists(installedPath))
            return installedPath;

        // 2. Поиск скомпилированного exe внутри папки решения при разработке в Visual Studio
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var serviceBinDir = Path.Combine(dir.FullName, "AntiGulag.Service", "bin");
            if (Directory.Exists(serviceBinDir))
            {
                var found = Directory.GetFiles(serviceBinDir, "AntiGulag.Service.exe", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();

                if (found != null)
                    return found;
            }
            dir = dir.Parent;
        }

        return null;
    }
}