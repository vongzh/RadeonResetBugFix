using System.Diagnostics;
using System.Runtime.InteropServices;

record Device(string Id, uint Problem, bool Started);

static partial class Display
{
    internal const string Radeon = @"PCI\VEN_1002&DEV_1900&";
    internal const string ConsoleGpu = @"PCI\VEN_1234&DEV_1111&";

    internal static Device? Select(Device[] devices, bool shutdown)
    {
        var targets = devices.Where(d => d.Id.StartsWith(Radeon, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (targets.Length != 1) return null;
        var gpu = targets[0];
        if (!shutdown) return gpu.Problem == 22 ? gpu : null;
        bool consoleReady = devices.Any(d => d.Id.StartsWith(ConsoleGpu, StringComparison.OrdinalIgnoreCase)
            && d.Started && d.Problem == 0);
        return consoleReady && gpu.Started && gpu.Problem == 0 ? gpu : null;
    }

    // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
    const uint PresentPci = 0x101;
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] ids, uint length, uint flags);
    [LibraryImport("cfgmgr32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [LibraryImport("cfgmgr32.dll")]
    private static partial uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);

    static void Check(uint result)
    {
        if (result != 0) throw new InvalidOperationException($"Configuration Manager CR=0x{result:X}");
    }

    internal static Device[] Read()
    {
        Check(CM_Get_Device_ID_List_SizeW(out var length, "PCI", PresentPci));
        var ids = new char[length];
        Check(CM_Get_Device_ID_ListW("PCI", ids, length, PresentPci));
        var result = new List<Device>();
        foreach (var id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!id.StartsWith(Radeon, StringComparison.OrdinalIgnoreCase)
                && !id.StartsWith(ConsoleGpu, StringComparison.OrdinalIgnoreCase)) continue;
            Check(CM_Locate_DevNodeW(out var node, id, 0));
            Check(CM_Get_DevNode_Status(out var status, out var problem, node, 0));
            result.Add(new(id, problem, (status & 8) != 0)); // DN_STARTED
        }
        return result.ToArray();
    }

    internal static void Apply(bool shutdown)
    {
        var devices = Read();
        foreach (var d in devices) Program.Log(d.ToString());
        var gpu = Select(devices, shutdown);
        if (gpu == null)
        {
            Program.Log("No eligible state transition. Leaving devices unchanged.");
            return;
        }
        var action = shutdown ? "/disable-device" : "/enable-device";
        Program.Log($"{action} {gpu.Id}");
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, ArgumentList = { action, gpu.Id }
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("PnPUtil failed to start");
        var timeout = TimeSpan.FromSeconds(shutdown ? 15 : 30);
        if (!process.WaitForExit(timeout))
            throw new TimeoutException($"PnPUtil {action} exceeded {timeout.TotalSeconds}s, state unknown");
        Program.Log($"PnPUtil exit={process.ExitCode}");
        for (int i = 0; i < 12; i++)
        {
            Thread.Sleep(500);
            var current = Read().SingleOrDefault(d => d.Id == gpu.Id);
            if (current != null && (shutdown ? current.Problem == 22 : current.Problem == 0 && current.Started))
            {
                Program.Log($"Verified: {current}");
                return;
            }
        }
        foreach (var d in Read()) Program.Log(d.ToString());
        throw new InvalidOperationException("Device did not reach expected state");
    }
}
