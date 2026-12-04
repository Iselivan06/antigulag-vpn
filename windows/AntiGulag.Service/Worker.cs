using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using AntiGulag.Core;

namespace AntiGulag.Service;

[SupportedOSPlatform("windows")]
public sealed class Worker(ILogger<Worker> logger) : BackgroundService
{
    private readonly VpnEngineManager _engine = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        AppPaths.EnsureCreated();
        logger.LogInformation("Служба AntiGulag запущена. Ожидание команд по каналу {Pipe}...", IpcConstants.PipeName);

        // При запуске сбрасываем возможный залипший прокси от прошлого аварийного выключения ПК
        SystemProxyManager.Disable();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var server = CreateSecurePipeServer();
                await server.WaitForConnectionAsync(stoppingToken);
                await HandleClientAsync(server, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Ошибка в цикле Named Pipe");
                await Task.Delay(300, stoppingToken);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
        using var writer = new StreamWriter(server, Encoding.UTF8, leaveOpen: true) { AutoFlush = true };

        var line = await reader.ReadLineAsync(ct);
        if (string.IsNullOrWhiteSpace(line))
            return;

        IpcResponse response;
        try
        {
            var request = JsonSerializer.Deserialize<IpcRequest>(line);
            response = request?.Command switch
            {
                IpcCommandType.Start => _engine.Start(),
                IpcCommandType.Stop => _engine.Stop(),
                IpcCommandType.Restart => _engine.Start(),
                IpcCommandType.PingActive => await _engine.PingActiveAsync(ct),
                _ => _engine.BuildStatus()
            };
        }
        catch (Exception ex)
        {
            response = new IpcResponse { Success = false, Message = ex.Message };
        }

        await writer.WriteLineAsync(JsonSerializer.Serialize(response));
    }

    private static NamedPipeServerStream CreateSecurePipeServer()
    {
        var pipeSecurity = new PipeSecurity();
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        pipeSecurity.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            IpcConstants.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            inBufferSize: 4096,
            outBufferSize: 32768,
            pipeSecurity);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Остановка службы AntiGulag, откат маршрутов и прокси...");
        _engine.Dispose();
        return base.StopAsync(cancellationToken);
    }
}