using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

internal static class IsolatedUi
{
    // No SwitchDesktop, input injection, Explorer enumeration, or desktop takeover.
    // All child windows are created on a private, never displayed Windows desktop.
    internal static int Run(string executable, string dataDirectory, string? childMode = null, bool defaultRenderer = false)
    {
        executable = Path.GetFullPath(executable);
        dataDirectory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        var name = "OrganizerTest-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(name, null, 0, 0, 0x01FF, 0);
        if (desktop == 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot create isolated test desktop; no interactive fallback is allowed.");
        ProcessInformation child = default;
        try
        {
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = "winsta0\\" + name };
            var command = new StringBuilder(childMode is null
                ? $"{Quote(executable)} --demo --smoke --ui-check {(defaultRenderer ? "--default-render" : "")} --data-dir {Quote(dataDirectory)} --screenshot {Quote(Path.Combine(dataDirectory, "preview.png"))}"
                : $"{Quote(executable)} {childMode} {Quote(dataDirectory)}");
            if (!CreateProcess(executable, command, 0, 0, false, 0x08000000, 0, Path.GetDirectoryName(executable)!, ref startup, out child))
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "Cannot launch isolated UI checks.");
            // The full UI suite includes hundreds of rendering/resize checks.
            // A slower renderer must not terminate a still-progressing suite at 45 s.
            var timeout = childMode is null ? 90000u : 45000u;
            if (WaitForSingleObject(child.Process, timeout) != 0)
                throw new TimeoutException("Isolated UI checks timed out. See " + dataDirectory);
            if (!GetExitCodeProcess(child.Process, out var code)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            if (code != 0) throw new InvalidOperationException($"Isolated UI checks exited {code}. See {dataDirectory}");
            var report = Path.Combine(dataDirectory, childMode is null ? "smoke.json" : "native-probe.json");
            if (!File.Exists(report)) throw new IOException("Isolated UI report missing: " + report);
            Console.WriteLine(File.ReadAllText(report));
            Console.WriteLine("PASS isolated UI desktop; user's input desktop was never switched");
            return 0;
        }
        finally
        {
            if (child.Process != 0)
            {
                if (WaitForSingleObject(child.Process, 0) == 258) { TerminateProcess(child.Process, 1); WaitForSingleObject(child.Process, 5000); }
                CloseHandle(child.Process);
            }
            if (child.Thread != 0) CloseHandle(child.Thread);
            CloseDesktop(desktop);
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        internal ushort ShowWindow, ReservedSize;
        internal nint ReservedPointer, StandardInput, StandardOutput, StandardError;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { internal nint Process, Thread; internal uint ProcessId, ThreadId; }
    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, string? device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processAttributes, nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, nint environment, string directory, ref StartupInfo startup, out ProcessInformation process);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(nint process, out uint exitCode);
    [DllImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(nint process, uint exitCode);
    [DllImport("kernel32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(nint handle);
}
