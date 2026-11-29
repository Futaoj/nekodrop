// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace NekoDrop.Service;

// ServiceBase exposes power events but does not advertise SERVICE_ACCEPT_PRESHUTDOWN.
// SCM must keep networking and Plug and Play available during the vendor restore.
internal sealed class RadioServiceLifetime(IHostApplicationLifetime host, Supervisor radio,
                                          ILogger<RadioServiceLifetime> log) : IHostLifetime, IDisposable
{
    const string Name = "NekoDropService";
    const uint Stopped = 1, StartPending = 2, StopPending = 3, Running = 4;
    internal const uint Accepted = 1 | 4 | 0x40 | 0x100; // STOP, SHUTDOWN, POWEREVENT, PRESHUTDOWN
    internal static readonly TimeSpan RestoreTimeout = TimeSpan.FromMinutes(3);
    readonly object _lock = new();
    readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly TaskCompletionSource _dispatched = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly CancellationTokenRegistration[] _subscriptions = new CancellationTokenRegistration[2];
    Task _powerWork = Task.CompletedTask;
    ServiceStatus _status = new() { Type = 0x10 }; // SERVICE_WIN32_OWN_PROCESS
    IntPtr _handle;
    Handler? _handler;

    public Task WaitForStartAsync(CancellationToken cancellationToken)
    {
        _subscriptions[0] = host.ApplicationStarted.Register(() =>
        {
            lock (_lock) if (_status.State == StartPending) Report(Running);
        });
        _subscriptions[1] = host.ApplicationStopping.Register(() =>
        {
            lock (_lock) if (_status.State is Running or StartPending) Report(StopPending);
        });
        new Thread(Dispatch) { IsBackground = true, Name = "Windows service dispatcher" }.Start();
        return _ready.Task.WaitAsync(cancellationToken);
    }

    void Dispatch()
    {
        ServiceMain main = Run;
        var table = new[] { new ServiceEntry { Name = Name, Main = main }, new ServiceEntry() };
        try
        {
            if (!StartServiceCtrlDispatcherW(table)) throw new Win32Exception();
        }
        catch (Exception e) { _ready.TrySetException(e); }
        finally { GC.KeepAlive(main); _dispatched.TrySetResult(); }
    }

    void Run(uint argc, IntPtr argv)
    {
        uint error = 0;
        try
        {
            _handler = Handle;
            _handle = RegisterServiceCtrlHandlerExW(Name, _handler, IntPtr.Zero);
            if (_handle == IntPtr.Zero) throw new Win32Exception();
            lock (_lock) Report(StartPending);
            _ready.TrySetResult();
            _finished.Task.GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            error = e is Win32Exception w ? (uint)w.NativeErrorCode : 1064;
            _ready.TrySetException(e);
            log.LogError(e, "Windows service dispatcher failed");
        }
        finally { lock (_lock) if (_handle != IntPtr.Zero) Report(Stopped, error); }
    }

    uint Handle(uint control, uint eventType, IntPtr data, IntPtr context)
    {
        lock (_lock)
        {
            switch (control)
            {
                case 1:  // SERVICE_CONTROL_STOP
                case 5:  // SERVICE_CONTROL_SHUTDOWN
                case 15: // SERVICE_CONTROL_PRESHUTDOWN
                    if (_status.State is Running or StartPending)
                    {
                        Report(StopPending);
                        _ = Task.Run(host.StopApplication);
                    }
                    break;
                case 4: // SERVICE_CONTROL_INTERROGATE
                    break;
                case 13 when _status.State == Running: // SERVICE_CONTROL_POWEREVENT
                    var action = PowerAction((PowerBroadcastStatus)eventType);
                    if (action is not null)
                        _powerWork = _powerWork.ContinueWith(_ =>
                        {
                            try { if (action.Value) radio.Suspend(); else radio.Resume(); }
                            catch (Exception e) { log.LogError(e, "Handling a Windows power notification failed"); }
                        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                    break;
                default: return 120; // ERROR_CALL_NOT_IMPLEMENTED
            }
        }
        return 0;
    }

    internal static bool? PowerAction(PowerBroadcastStatus code) => code switch
    {
        PowerBroadcastStatus.Suspend => true,
        PowerBroadcastStatus.ResumeAutomatic or PowerBroadcastStatus.ResumeCritical or PowerBroadcastStatus.ResumeSuspend => false,
        _ => null
    };

    void Report(uint state, uint error = 0)
    {
        _status.State = state;
        _status.AcceptedControls = state == Running ? Accepted : 0;
        _status.Checkpoint = state is StartPending or StopPending ? 1u : 0;
        _status.WaitHint = _status.Checkpoint == 0 ? 0 : (uint)RestoreTimeout.TotalMilliseconds;
        _status.ExitCode = error;
        if (!SetServiceStatus(_handle, ref _status)) log.LogError("SetServiceStatus failed with {Error}", Marshal.GetLastWin32Error());
    }

    public Task WaitForPower()
    {
        lock (_lock) return _powerWork;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _finished.TrySetResult();
        await _dispatched.Task.WaitAsync(cancellationToken);
    }

    public static void ConfigurePreshutdown()
    {
        using var controller = new ServiceController(Name);
        using var handle = controller.ServiceHandle;
        uint ms = (uint)RestoreTimeout.TotalMilliseconds;
        if (!ChangeServiceConfig2W(handle, 7 /* SERVICE_CONFIG_PRESHUTDOWN_INFO */, ref ms)) throw new Win32Exception();
    }

    public void Dispose()
    {
        _finished.TrySetResult();
        foreach (var subscription in _subscriptions) subscription.Dispose();
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate void ServiceMain(uint argc, IntPtr argv);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate uint Handler(uint control, uint eventType, IntPtr data, IntPtr context);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ServiceEntry { public string? Name; public ServiceMain? Main; }
    [StructLayout(LayoutKind.Sequential)]
    struct ServiceStatus { public uint Type, State, AcceptedControls, ExitCode, SpecificExit, Checkpoint, WaitHint; }
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool StartServiceCtrlDispatcherW([In] ServiceEntry[] entries);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr RegisterServiceCtrlHandlerExW(string name, Handler handler, IntPtr context);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool SetServiceStatus(IntPtr handle, ref ServiceStatus status);
    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool ChangeServiceConfig2W(SafeHandle handle, uint level, ref uint value);
}
