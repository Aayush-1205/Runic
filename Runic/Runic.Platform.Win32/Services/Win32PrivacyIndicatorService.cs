using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Runic.Core.Contracts;

namespace Runic.Platform.Win32.Services;

/// <summary>
/// Event-driven Windows 11 privacy indicator service monitoring ConsentStore microphone
/// and webcam registry trees via RegNotifyChangeKeyValue (with a slow 5-second fallback wait
/// strictly while not suspended) to detect active LastUsedTimeStop == 0 entries.
/// </summary>
public sealed partial class Win32PrivacyIndicatorService : IPrivacyIndicatorService
{
    private const uint RegNotifyChangeName = 0x00000001;
    private const uint RegNotifyChangeLastSet = 0x00000004;
    private const int FallbackTimeoutMs = 5000;
    private const int DebounceMs = 200;

    private static readonly string[] s_micSubPaths =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged",
    ];

    private static readonly string[] s_camSubPaths =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged",
    ];

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _stopEvent = new(false);
    private readonly ManualResetEventSlim _resumeEvent = new(true);

    private PrivacySnapshot _current = PrivacySnapshot.Clear;
    private Thread? _watcherThread;
    private bool _suspended;
    private bool _started;
    private bool _disposed;

    public PrivacySnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public event EventHandler<PrivacySnapshot>? Changed;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_started)
            {
                return;
            }

            _started = true;
        }

        Refresh();

        _watcherThread = new Thread(WatcherThreadMain)
        {
            IsBackground = true,
            Name = "Runic.PrivacyRegWatcher",
        };
        _watcherThread.Start();
    }

    public void SetSuspended(bool suspended)
    {
        if (_disposed)
        {
            return;
        }

        _suspended = suspended;
        if (suspended)
        {
            _resumeEvent.Reset();
        }
        else
        {
            _resumeEvent.Set();
        }
    }

    private void WatcherThreadMain()
    {
        List<RegistryKey> watchedKeys = [];
        List<AutoResetEvent> keyEvents = [];
        try
        {
            OpenWatchHandles(Registry.CurrentUser, s_micSubPaths, watchedKeys, keyEvents);
            OpenWatchHandles(Registry.CurrentUser, s_camSubPaths, watchedKeys, keyEvents);
            OpenWatchHandles(Registry.LocalMachine, s_micSubPaths, watchedKeys, keyEvents);
            OpenWatchHandles(Registry.LocalMachine, s_camSubPaths, watchedKeys, keyEvents);

            bool hasNotifications = ArmNotifications(watchedKeys, keyEvents);

            WaitHandle[] waitHandles = new WaitHandle[keyEvents.Count + 1];
            waitHandles[0] = _stopEvent.WaitHandle;
            for (int i = 0; i < keyEvents.Count; i++)
            {
                waitHandles[i + 1] = keyEvents[i];
            }

            while (!_stopEvent.IsSet)
            {
                if (_suspended)
                {
                    int idx = WaitHandle.WaitAny([_stopEvent.WaitHandle, _resumeEvent.WaitHandle]);
                    if (idx == 0 || _stopEvent.IsSet)
                    {
                        break;
                    }

                    Refresh();
                    continue;
                }

                int signaled = WaitHandle.WaitAny(waitHandles, hasNotifications ? Timeout.Infinite : FallbackTimeoutMs);
                if (signaled == 0 || _stopEvent.IsSet)
                {
                    break;
                }

                if (signaled != WaitHandle.WaitTimeout)
                {
                    // Short debounce coalesces rapid multi-value ConsentStore writes.
                    if (_stopEvent.Wait(DebounceMs))
                    {
                        break;
                    }

                    hasNotifications = ArmNotifications(watchedKeys, keyEvents);
                }

                Refresh();
            }
        }
        finally
        {
            for (int i = 0; i < watchedKeys.Count; i++)
            {
                watchedKeys[i].Dispose();
            }

            for (int i = 0; i < keyEvents.Count; i++)
            {
                keyEvents[i].Dispose();
            }
        }
    }

    private static void OpenWatchHandles(RegistryKey hive, string[] subPaths, List<RegistryKey> keys, List<AutoResetEvent> events)
    {
        for (int i = 0; i < subPaths.Length; i++)
        {
            try
            {
                RegistryKey? key = hive.OpenSubKey(subPaths[i], writable: false);
                if (key is not null)
                {
                    keys.Add(key);
                    events.Add(new AutoResetEvent(false));
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // Skip restricted keys cleanly.
            }
        }
    }

    private static bool ArmNotifications(List<RegistryKey> keys, List<AutoResetEvent> events)
    {
        bool anyArmed = false;
        const uint filter = RegNotifyChangeName | RegNotifyChangeLastSet;

        for (int i = 0; i < keys.Count; i++)
        {
            nint hKey = keys[i].Handle.DangerousGetHandle();
            nint hEvent = events[i].SafeWaitHandle.DangerousGetHandle();
            int rc = NativeAdvapi32.RegNotifyChangeKeyValue(hKey, watchSubtree: true, filter, hEvent, asynchronous: true);
            if (rc == 0)
            {
                anyArmed = true;
            }
        }

        return anyArmed;
    }

    private void Refresh()
    {
        HashSet<string> activeApps = new(StringComparer.OrdinalIgnoreCase);
        bool micInUse = ScanTree(Registry.CurrentUser, s_micSubPaths, activeApps)
                     | ScanTree(Registry.LocalMachine, s_micSubPaths, activeApps);
        bool camInUse = ScanTree(Registry.CurrentUser, s_camSubPaths, activeApps)
                     | ScanTree(Registry.LocalMachine, s_camSubPaths, activeApps);

        string[] apps = activeApps.Count == 0 ? [] : [.. activeApps.OrderBy(static a => a, StringComparer.OrdinalIgnoreCase)];
        PrivacySnapshot next = new(micInUse, camInUse, apps);

        bool changed;
        lock (_gate)
        {
            changed = !SnapshotsEqual(_current, next);
            _current = next;
        }

        if (changed)
        {
            Changed?.Invoke(this, next);
        }
    }

    private static bool ScanTree(RegistryKey hive, string[] subPaths, HashSet<string> activeApps)
    {
        bool anyActive = false;

        for (int p = 0; p < subPaths.Length; p++)
        {
            bool isNonPackaged = subPaths[p].EndsWith("NonPackaged", StringComparison.OrdinalIgnoreCase);
            try
            {
                using RegistryKey? root = hive.OpenSubKey(subPaths[p], writable: false);
                if (root is null)
                {
                    continue;
                }

                string[] children = root.GetSubKeyNames();
                for (int i = 0; i < children.Length; i++)
                {
                    string childName = children[i];
                    if (string.Equals(childName, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    using RegistryKey? appKey = root.OpenSubKey(childName, writable: false);
                    if (appKey is null)
                    {
                        continue;
                    }

                    object? startObj = appKey.GetValue("LastUsedTimeStart");
                    object? stopObj = appKey.GetValue("LastUsedTimeStop");
                    long startVal = ToInt64(startObj);
                    long stopVal = ToInt64(stopObj);

                    if (startVal > 0 && stopVal == 0)
                    {
                        anyActive = true;
                        _ = activeApps.Add(FormatAppName(childName, isNonPackaged));
                    }
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                // Ignore restricted registry branches.
            }
        }

        return anyActive;
    }

    private static long ToInt64(object? raw) => raw switch
    {
        long l => l,
        int i => i,
        _ => -1,
    };

    private static string FormatAppName(string keyName, bool isNonPackaged)
    {
        if (isNonPackaged)
        {
            int lastHash = keyName.LastIndexOf('#');
            string exe = lastHash >= 0 && lastHash + 1 < keyName.Length
                ? keyName[(lastHash + 1)..]
                : keyName;
            return exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        }

        int underscore = keyName.IndexOf('_');
        return underscore > 0 ? keyName[..underscore] : keyName;
    }

    private static bool SnapshotsEqual(PrivacySnapshot a, PrivacySnapshot b)
    {
        if (a.IsMicrophoneInUse != b.IsMicrophoneInUse
            || a.IsCameraInUse != b.IsCameraInUse
            || a.ActiveApps.Count != b.ActiveApps.Count)
        {
            return false;
        }

        for (int i = 0; i < a.ActiveApps.Count; i++)
        {
            if (!string.Equals(a.ActiveApps[i], b.ActiveApps[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopEvent.Set();
        _resumeEvent.Set();

        if (_watcherThread is not null && _watcherThread.IsAlive)
        {
            _ = _watcherThread.Join(TimeSpan.FromSeconds(1));
        }

        _stopEvent.Dispose();
        _resumeEvent.Dispose();
    }

    private static partial class NativeAdvapi32
    {
        [LibraryImport("advapi32.dll")]
        internal static partial int RegNotifyChangeKeyValue(
            nint hKey,
            [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
            uint dwNotifyFilter,
            nint hEvent,
            [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
    }
}
