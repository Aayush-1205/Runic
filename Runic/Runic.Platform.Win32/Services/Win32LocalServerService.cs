using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// On-demand TCP listener scanner using GetExtendedTcpTable (with IPGlobalProperties fallback),
/// runtime/framework classification, and lightweight HTTP status probing strictly during Refresh().
/// Zero background polling.
/// </summary>
public sealed partial class Win32LocalServerService : ILocalServerService
{
    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidListener = 3;
    private const int Tcp6RowOwnerPidSize = 56;
    private static readonly int[] DefaultPorts = [3000, 3001, 4200, 5000, 5173, 5174, 8000, 8080, 8443];

    private readonly Lock _gate = new();
    private readonly HashSet<int> _portFilter = [.. DefaultPorts];
    private readonly HttpClient _probeClient;
    private List<LocalServerInfo> _servers = [];

    public IReadOnlyList<LocalServerInfo> Servers
    {
        get
        {
            lock (_gate)
            {
                return [.. _servers];
            }
        }
    }

    public event EventHandler<IReadOnlyList<LocalServerInfo>>? Changed;

    public Win32LocalServerService()
    {
        HttpClientHandler handler = new()
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = static (msg, _, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None || msg.RequestUri?.IsLoopback == true,
        };
        _probeClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(600),
        };
    }

    public void ConfigurePorts(string portsCsv)
    {
        HashSet<int> parsed = [];
        if (!string.IsNullOrWhiteSpace(portsCsv))
        {
            string[] parts = portsCsv.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (int.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int port) && port is >= 1 and <= 65535)
                {
                    _ = parsed.Add(port);
                }
            }
        }

        lock (_gate)
        {
            _portFilter.Clear();
            if (parsed.Count == 0)
            {
                foreach (int p in DefaultPorts)
                {
                    _ = _portFilter.Add(p);
                }
            }
            else
            {
                foreach (int p in parsed)
                {
                    _ = _portFilter.Add(p);
                }
            }
        }
    }

    public List<LocalServerInfo> Refresh()
    {
        HashSet<int> allowed;
        lock (_gate)
        {
            allowed = [.. _portFilter];
        }

        Dictionary<int, (string Address, int Pid)> byPort = [];

        if (!TryScanWithExtendedTcpTable(allowed, byPort))
        {
            ScanFallbackManaged(allowed, byPort);
        }

        List<LocalServerInfo> initial = new(byPort.Count);
        foreach (KeyValuePair<int, (string Address, int Pid)> kvp in byPort)
        {
            string procName = ResolveProcessName(kvp.Value.Pid);
            string runtime = ClassifyRuntime(procName, kvp.Key);
            initial.Add(new LocalServerInfo(kvp.Key, kvp.Value.Address, kvp.Value.Pid, procName, runtime, null, "Listening"));
        }

        initial.Sort(static (a, b) => a.Port.CompareTo(b.Port));

        lock (_gate)
        {
            _servers = initial;
        }

        Changed?.Invoke(this, [.. initial]);

        // Run a fast one-shot HTTP probe asynchronously so the UI renders immediately without blocking.
        if (initial.Count > 0)
        {
            _ = Task.Run(() => ProbeAllAsync(initial));
        }

        return initial;
    }

    private async Task ProbeAllAsync(List<LocalServerInfo> targets)
    {
        Task<LocalServerInfo>[] tasks = new Task<LocalServerInfo>[targets.Count];
        for (int i = 0; i < targets.Count; i++)
        {
            tasks[i] = ProbeSingleAsync(targets[i]);
        }

        LocalServerInfo[] probed = await Task.WhenAll(tasks).ConfigureAwait(false);
        List<LocalServerInfo> next = [.. probed];

        bool matchesCurrent;
        lock (_gate)
        {
            matchesCurrent = _servers.Count == next.Count;
            if (matchesCurrent)
            {
                for (int i = 0; i < next.Count; i++)
                {
                    if (_servers[i].Port != next[i].Port || _servers[i].ProcessId != next[i].ProcessId)
                    {
                        matchesCurrent = false;
                        break;
                    }
                }
            }

            if (matchesCurrent)
            {
                _servers = next;
            }
        }

        if (matchesCurrent)
        {
            Changed?.Invoke(this, [.. next]);
        }
    }

    private async Task<LocalServerInfo> ProbeSingleAsync(LocalServerInfo server)
    {
        string scheme = server.Port is 443 or 8443 ? "https" : "http";
        string host = server.Address.Contains(':', StringComparison.Ordinal) ? "[::1]" : "127.0.0.1";
        string url = string.Create(CultureInfo.InvariantCulture, $"{scheme}://{host}:{server.Port}/");
        try
        {
            using HttpRequestMessage headReq = new(HttpMethod.Head, url);
            using HttpResponseMessage headRes = await _probeClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            int code = (int)headRes.StatusCode;
            if (headRes.StatusCode == HttpStatusCode.MethodNotAllowed)
            {
                using HttpRequestMessage getReq = new(HttpMethod.Get, url);
                using HttpResponseMessage getRes = await _probeClient.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                code = (int)getRes.StatusCode;
            }

            string label = string.Create(CultureInfo.InvariantCulture, $"HTTP {code}");
            string? errDetail = code >= 500 ? string.Create(CultureInfo.InvariantCulture, $"Server error {code}") : null;
            return server with { HttpStatusCode = code, StatusLabel = label, ErrorDetail = errDetail };
        }
        catch (HttpRequestException ex)
        {
            return server with { HttpStatusCode = null, StatusLabel = "Listening", ErrorDetail = ex.Message };
        }
        catch (TaskCanceledException)
        {
            return server with { HttpStatusCode = null, StatusLabel = "Listening", ErrorDetail = null };
        }
        catch (ObjectDisposedException)
        {
            return server with { HttpStatusCode = null, StatusLabel = "Listening", ErrorDetail = null };
        }
    }

    private static string ClassifyRuntime(string processName, int port)
    {
        string lower = processName.ToLowerInvariant();
        if (lower.Contains("node", StringComparison.Ordinal)
            || lower.Contains("vite", StringComparison.Ordinal)
            || lower.Contains("bun", StringComparison.Ordinal)
            || lower.Contains("deno", StringComparison.Ordinal))
        {
            return "Node";
        }

        if (lower.Contains("dotnet", StringComparison.Ordinal)
            || lower.Contains("iisexpress", StringComparison.Ordinal)
            || lower.Contains("kestrel", StringComparison.Ordinal))
        {
            return ".NET";
        }

        if (lower.Contains("python", StringComparison.Ordinal)
            || lower.Contains("uvicorn", StringComparison.Ordinal)
            || lower.Contains("gunicorn", StringComparison.Ordinal)
            || lower.Contains("flask", StringComparison.Ordinal))
        {
            return "Python";
        }

        if (lower.Contains("docker", StringComparison.Ordinal)
            || lower.Contains("wslrelay", StringComparison.Ordinal)
            || lower.Contains("com.docker", StringComparison.Ordinal))
        {
            return "Docker";
        }

        if (lower.Equals("go", StringComparison.Ordinal)
            || lower.Contains("air", StringComparison.Ordinal)
            || lower.Contains("hugo", StringComparison.Ordinal))
        {
            return "Go";
        }

        return port is 3000 or 3001 or 4200 or 5173 or 5174 ? "Node" : "Generic";
    }

    public bool OpenInBrowser(int port, out string? errorMessage)
    {
        errorMessage = null;
        if (port is < 1 or > 65535)
        {
            errorMessage = "Invalid port.";
            return false;
        }

        try
        {
            string scheme = port is 443 or 8443 ? "https" : "http";
            string url = string.Create(CultureInfo.InvariantCulture, $"{scheme}://localhost:{port}");
            _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public bool StopProcess(int processId, out string? errorMessage)
    {
        errorMessage = null;
        if (processId <= 0)
        {
            errorMessage = "No PID available for this listener.";
            return false;
        }

        if (processId == Environment.ProcessId)
        {
            errorMessage = "Refusing to stop Runic itself.";
            return false;
        }

        try
        {
            using Process proc = Process.GetProcessById(processId);
            proc.Kill(entireProcessTree: false);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    private static bool TryScanWithExtendedTcpTable(HashSet<int> allowed, Dictionary<int, (string Address, int Pid)> byPort)
    {
        bool v4Ok = TryScanFamily(AfInet, allowed, byPort);
        bool v6Ok = TryScanFamily(AfInet6, allowed, byPort);
        return v4Ok || v6Ok;
    }

    private static bool TryScanFamily(int addressFamily, HashSet<int> allowed, Dictionary<int, (string Address, int Pid)> byPort)
    {
        try
        {
            int size = 0;
            _ = NativeMethods.GetExtendedTcpTable(0, ref size, true, addressFamily, TcpTableOwnerPidListener, 0);
            if (size <= 0 || size > 4_194_304)
            {
                return false;
            }

            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint err = NativeMethods.GetExtendedTcpTable(buffer, ref size, true, addressFamily, TcpTableOwnerPidListener, 0);
                if (err != 0)
                {
                    return false;
                }

                int count = Marshal.ReadInt32(buffer, 0);
                int rowOffset = 4;

                if (addressFamily == AfInet)
                {
                    int rowSize = Marshal.SizeOf<TcpRowOwnerPid>();
                    for (int i = 0; i < count; i++)
                    {
                        TcpRowOwnerPid row = Marshal.PtrToStructure<TcpRowOwnerPid>(buffer + rowOffset + (i * rowSize));
                        int port = ((row.LocalPort & 0xFF) << 8) | ((row.LocalPort >> 8) & 0xFF);
                        if (!allowed.Contains(port) || byPort.ContainsKey(port))
                        {
                            continue;
                        }

                        string addr = new IPAddress(row.LocalAddr).ToString();
                        byPort[port] = (addr, (int)row.OwningPid);
                    }
                }
                else
                {
                    // MIB_TCP6ROW_OWNER_PID: LocalAddr[16]@0, ScopeId@16, LocalPort@20, RemoteAddr[16]@24, RemoteScopeId@40, RemotePort@44, State@48, OwningPid@52.
                    byte[] addrBytes = new byte[16];
                    for (int i = 0; i < count; i++)
                    {
                        nint rowPtr = buffer + rowOffset + (i * Tcp6RowOwnerPidSize);
                        int rawPort = Marshal.ReadInt32(rowPtr, 20);
                        int port = ((rawPort & 0xFF) << 8) | ((rawPort >> 8) & 0xFF);
                        if (!allowed.Contains(port) || byPort.ContainsKey(port))
                        {
                            continue;
                        }

                        Marshal.Copy(rowPtr, addrBytes, 0, 16);
                        int pid = Marshal.ReadInt32(rowPtr, 52);
                        string addr = new IPAddress(addrBytes).ToString();
                        byPort[port] = (addr, pid);
                    }
                }

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    private static void ScanFallbackManaged(HashSet<int> allowed, Dictionary<int, (string Address, int Pid)> byPort)
    {
        try
        {
            IPEndPoint[] endpoints = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
            for (int i = 0; i < endpoints.Length; i++)
            {
                int port = endpoints[i].Port;
                if (allowed.Contains(port) && !byPort.ContainsKey(port))
                {
                    byPort[port] = (endpoints[i].Address.ToString(), 0);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Ignore transient network query error.
        }
    }

    private static string ResolveProcessName(int pid)
    {
        if (pid <= 0)
        {
            return "Unknown";
        }

        try
        {
            using Process p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return string.Create(CultureInfo.InvariantCulture, $"PID {pid}");
        }
    }

    public void Dispose()
    {
        _probeClient.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public int LocalPort;
        public uint RemoteAddr;
        public int RemotePort;
        public uint OwningPid;
    }

    private static partial class NativeMethods
    {
        [LibraryImport("iphlpapi.dll")]
        internal static partial uint GetExtendedTcpTable(
            nint pTcpTable,
            ref int pdwSize,
            [MarshalAs(UnmanagedType.Bool)] bool bOrder,
            int ulAf,
            int tableClass,
            uint reserved);
    }
}
