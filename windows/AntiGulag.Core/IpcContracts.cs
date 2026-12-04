using AntiGulag.Core.Models;

namespace AntiGulag.Core;

public static class IpcConstants
{
    public const string PipeName = "AntiGulag_Service_IPC_v1";
}

public enum IpcCommandType
{
    GetStatus,
    Start,
    Stop,
    Restart,
    PingActive
}

public sealed class IpcRequest
{
    public IpcCommandType Command { get; set; }
}

public sealed class IpcResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public bool IsRunning { get; set; }
    public VpnMode ActiveMode { get; set; } = VpnMode.SystemProxy;
    public string ActiveProfileName { get; set; } = "";
    public int PingMs { get; set; } = -1;
    public long ProxyDownBytesPerSec { get; set; }
    public long ProxyUpBytesPerSec { get; set; }
    public long DirectDownBytesPerSec { get; set; }
    public long DirectUpBytesPerSec { get; set; }
    public string LastError { get; set; } = "";
    public List<string> RecentLogs { get; set; } = [];
}