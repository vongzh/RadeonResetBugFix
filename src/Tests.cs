static class Tests
{
    public static int Run()
    {
        Device gpu = new(Display.Radeon + "TEST", 0, true);
        Device console = new(Display.ConsoleGpu + "TEST", 0, true);
        Device off = gpu with { Problem = 22, Started = false };
        Device broken = gpu with { Problem = 43, Started = false };
        Device npu = new(@"PCI\VEN_1022&DEV_1502&TEST", 0, true);
        int count = 0;
        void Check(Device[] devices, bool shutdown, Device? expected)
        {
            if (Display.Select(devices, shutdown) != expected)
                throw new InvalidOperationException($"Failed case {count + 1}");
            count++;
        }
        Check([gpu, console, npu], true, gpu);
        Check([off, console], false, off);
        Check([gpu], true, null);
        Check([gpu, console with { Started = false }], true, null);
        Check([gpu, gpu, console], true, null);
        Check([broken, console], false, null);
        Check([broken, console], true, null);
        Check([gpu, console], false, null);
        Check([off, console], true, null);
        Check([npu, console], true, null);
        Console.WriteLine($"{count} policy tests passed");
        return 0;
    }
}
