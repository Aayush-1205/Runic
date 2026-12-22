using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// On-demand TCP listener scanner using GetExtendedTcpTable (with IPGlobalProperties fallback)
/// filtered to common/configured dev-server ports. Zero background polling.
/// </summary>
public sealed partial class Win32LocalServerService : ILocalServerService
{
    private const int AfInet = 2;
    private const int TcpTableOwnerPidListener = 3;
    private static readonly int[] DefaultPorts = [3000, 3001, 4200, 5000, 5173, 5174, 8000, 8080, 8443];

    private readonly Lock _gate = new();
    private readonly HashSet<int> _portFilter = [.. DefaultPorts];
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

        List<LocalServerInfo> result = new(byPort.Count);
        foreach (KeyValuePair<int, (string Address, int Pid)> kvp in byPort)
        {
            string procName = ResolveProcessName(kvp.Value.Pid);
            result.Add(new LocalServerInfo(kvp.Key, kvp.Value.Address, kvp.Value.Pid, procName));
        }

        result.Sort(static (a, b) => a.Port.CompareTo(b.Port));

        lock (_gate)
        {
            _servers = result;
        }

        Changed?.Invoke(this, [.. result]);
        return result;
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
            string url = string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}");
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
        try
        {
            int size = 0;
            _ = NativeMethods.GetExtendedTcpTable(0, ref size, true, AfInet, TcpTableOwnerPidListener, 0);
            if (size <= 0 || size > 4_194_304)
            {
                return false;
            }

            nint buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint err = NativeMethods.GetExtendedTcpTable(buffer, ref size, true, AfInet, TcpTableOwnerPidListener, 0);
                if (err != 0)
                {
                    return false;
                }

                int count = Marshal.ReadInt32(buffer, 0);
                int rowOffset = 4;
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
        // On-demand scanner; nothing to dispose.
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
