using System.Runtime.InteropServices;

static partial class Program
{
    const string Name = "RadeonResetBugFixService";
    const uint Stop = 1, Interrogate = 4, PreShutdown = 15;
    const uint Stopped = 1, StopPending = 3, Running = 4;
    const uint AcceptStopAndPreShutdown = 0x101;
    static readonly ManualResetEventSlim Done = new(false);
    static readonly ActionMain Entry = ServiceMain;
    static readonly Handler Control = Handle;
    static IntPtr handle;
    static int reason;

    delegate void ActionMain(uint count, IntPtr argv);
    delegate uint Handler(uint code, uint type, IntPtr data, IntPtr context);
    [StructLayout(LayoutKind.Sequential)]
    struct Table { public IntPtr Name, Entry; }
    [StructLayout(LayoutKind.Sequential)]
    struct Status { public uint Type, State, Accept, Error, Specific, Checkpoint, Hint; }
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool StartServiceCtrlDispatcherW([In] Table[] table);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr RegisterServiceCtrlHandlerExW(string name, Handler handler, IntPtr context);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetServiceStatus(IntPtr handle, ref Status status);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr OpenSCManagerW(string? machine, string? database, uint access);
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial IntPtr OpenServiceW(IntPtr manager, string name, uint access);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ChangeServiceConfig2W(IntPtr service, uint level, ref uint value);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(IntPtr handle);

    static int ConfigureTimeout()
    {
        var manager = OpenSCManagerW(null, null, 1); // SC_MANAGER_CONNECT
        if (manager == IntPtr.Zero) return Marshal.GetLastWin32Error();
        try
        {
            var service = OpenServiceW(manager, Name, 2); // SERVICE_CHANGE_CONFIG
            if (service == IntPtr.Zero) return Marshal.GetLastWin32Error();
            try
            {
                uint milliseconds = 60000;
                // SERVICE_CONFIG_PRESHUTDOWN_INFO. WaitHint alone does not extend this.
                return ChangeServiceConfig2W(service, 7, ref milliseconds) ? 0 : Marshal.GetLastWin32Error();
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }

    internal static void Log(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "RadeonResetBugFixService.log"),
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception) { /* Logging must not interrupt service control. */ }
    }

    static bool Report(uint state)
    {
        var status = new Status { Type = 0x10, State = state,
            Accept = state == Running ? AcceptStopAndPreShutdown : 0,
            Checkpoint = state == StopPending ? 1u : 0,
            Hint = state == StopPending ? 55000u : 0 };
        if (SetServiceStatus(handle, ref status)) return true;
        Log($"SetServiceStatus failed: {Marshal.GetLastWin32Error()}");
        return false;
    }

    static uint Handle(uint code, uint type, IntPtr data, IntPtr context)
    {
        if (code == Interrogate) return 0;
        if (code != Stop && code != PreShutdown) return 120;
        if (Interlocked.CompareExchange(ref reason, (int)code, 0) == 0)
        {
            Report(StopPending);
            Done.Set();
        }
        return 0;
    }

    static void ServiceMain(uint count, IntPtr argv)
    {
        handle = RegisterServiceCtrlHandlerExW(Name, Control, IntPtr.Zero);
        if (handle == IntPtr.Zero || !Report(Running)) return;
        try
        {
            // A single worker serializes boot and pre-shutdown transitions.
            for (int attempt = 0; attempt < 10 && !Done.Wait(2000); attempt++)
            {
                try
                {
                    if (Display.Read().Any(d => d.Id.StartsWith(Display.Radeon, StringComparison.OrdinalIgnoreCase)
                        && (d.Started || d.Problem is 22 or 43))) break;
                }
                catch (InvalidOperationException e) { Log(e.Message); }
            }
            if (!Done.IsSet) RunTransition(false);
            Done.Wait();
            if (reason == PreShutdown) RunTransition(true);
        }
        catch (Exception e) { Log(e.ToString()); }
        finally { Report(Stopped); }
    }

    static void RunTransition(bool shutdown)
    {
        try
        {
            Log(shutdown ? "Pre-shutdown" : "Startup");
            Display.Apply(shutdown);
        }
        catch (Exception e) { Log(e.ToString()); }
    }

    static int Main(string[] args)
    {
        if (args is ["self-test"]) return Tests.Run();
        if (!OperatingSystem.IsWindows()) return 1;
        if (args is ["configure-timeout"]) return ConfigureTimeout();
        if (args is ["diagnose"])
        {
            foreach (var d in Display.Read()) Console.WriteLine(d);
            return 0;
        }
        if (args is not ["service"]) return 2;
        var name = Marshal.StringToHGlobalUni(Name);
        try
        {
            Table[] table = [new() { Name = name, Entry = Marshal.GetFunctionPointerForDelegate(Entry) }, default];
            return StartServiceCtrlDispatcherW(table) ? 0 : Marshal.GetLastWin32Error();
        }
        finally { Marshal.FreeHGlobal(name); }
    }
}
