using System.Diagnostics;
using Organizer.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--restore") return DesktopHost.RestoreLease(args[1]) ? 0 : 1;
        if (args.Length != 5) return 2;
        try
        {
            using var ready = EventWaitHandle.OpenExisting(args[3]);
            using var stop = EventWaitHandle.OpenExisting(args[4]);
            Process? parent = null;
            try { parent = Process.GetProcessById(int.Parse(args[0])); }
            catch (ArgumentException) { }
            if (parent is not null && parent.StartTime.ToUniversalTime().Ticks != long.Parse(args[1])) { parent.Dispose(); parent = null; }
            ready.Set();
            if (parent is not null) { using var waiter = new ParentWaitHandle(parent.Handle); WaitHandle.WaitAny([waiter, stop]); parent.Dispose(); }
            var restored = DesktopHost.RestoreLease(args[2]);
            if (restored && File.Exists(args[2])) File.Delete(args[2]);
            return restored ? 0 : 1;
        }
        
        catch (Exception e)
        {
            try { File.AppendAllText(args[2] + ".error", DateTimeOffset.Now + " " + e + Environment.NewLine); }
            catch (IOException) { }
            return 1;
        }
    }
}

internal sealed class ParentWaitHandle : WaitHandle
{
    public ParentWaitHandle(nint handle) => SafeWaitHandle = new Microsoft.Win32.SafeHandles.SafeWaitHandle(handle, false);
}
