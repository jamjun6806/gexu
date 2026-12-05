using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Organizer.Windows;

public sealed class NativeDesktopBusyException() : IOException("原生桌面正在处理变化，请稍后重试。");

public sealed class NativeDesktopInitializationException(int result, uint stage)
    : IOException($"原生桌面线程初始化失败（0x{result:X8}，阶段 {stage}），已保留原生桌面。")
{
    public int Result { get; } = result;
    public uint Stage { get; } = stage;
    public bool IsTimeout => Result == unchecked((int)0x800705B4);
}

// Only IDs cross this boundary. Explorer creates and owns every native PIDL.
internal sealed class NativeBridgeClient(nint window, int processId)
{
    private const string WindowClass = "Gexu.NativeDesktop.Broker.v10";
    internal void Reconcile(IEnumerable<string> ids, int? owner = null) => Send(2, ids, owner ?? Environment.ProcessId);
    internal void Restore(bool shutdown = false, int? owner = null) => Send(shutdown ? 4u : 3u, [], owner ?? Environment.ProcessId);
    private void Send(uint operation, IEnumerable<string> ids, int owner)
    {
        GetWindowThreadProcessId(window, out var current);
        if (current != processId || !NativeMethods.IsWindow(window)) throw new IOException("原生桌面连接已失效，保留原生桌面。");
        var values = ids.Distinct(StringComparer.Ordinal).ToArray();
        if (values.Length > 4096 || values.Any(id => id.Length is < 1 or > 4096)) throw new IOException("分组数量超过原生接口限制。");
        using var stream = new MemoryStream(); using var writer = new BinaryWriter(stream, Encoding.Unicode, true);
        writer.Write(1u); writer.Write(operation); writer.Write((uint)owner); writer.Write((uint)values.Length);
        foreach (var id in values) { writer.Write((uint)id.Length); writer.Write(Encoding.Unicode.GetBytes(id)); }
        var bytes = stream.ToArray();
        if (bytes.Length > 4 * 1024 * 1024) throw new IOException("分组数据过大。");
        var pointer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            var data = new CopyData { Tag = 0x47585231, Length = bytes.Length, Data = pointer };
            var timeout = operation == 1 ? 1000u : 10000u;
            var sent = SendMessageTimeout(window, 0x4A, 0, ref data, 0x2, timeout, out var result);
            if (sent != 0 && unchecked((long)result) == -3) throw new NativeDesktopBusyException();
            if (sent == 0 || result != 1)
                throw new IOException("原生桌面接入暂不可用，未切换到模拟桌面。" + (long)result);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }
    internal static NativeBridgeClient? Find(bool includeLegacy = false)
    {
        var window = FindWindowEx(new nint(-3), 0, WindowClass, null);
        if (window == 0 && includeLegacy) window = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v9", null);
        if (window == 0 && includeLegacy) window = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v8", null);
        if (window == 0 && includeLegacy) window = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v7", null);
        if (window == 0 && includeLegacy) window = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v6", null);
        if (window == 0 && includeLegacy) window = FindWindowEx(new nint(-3), 0, "Gexu.NativeDesktop.Broker.v5", null);
        if (window == 0) return null;
        GetWindowThreadProcessId(window, out var pid);
        if (pid != DesktopHost.FindDesktop().ExplorerPid) return null;
        var client = new NativeBridgeClient(window, (int)pid);
        try { client.Send(1, [], 0); return client; }
        catch (IOException) when (!NativeMethods.IsWindow(window)) { return null; }
    }
    internal static NativeBridgeClient Connect(string dataDirectory)
    {
        var library = Register(dataDirectory); // Called only during a normal user launch; never by preview or tests.
        if (Find() is { } existing) return existing;
        // A marshaled background menu can retain the old handler. Bootstrap the exact
        // Explorer view thread instead, without opening a menu or refreshing the desktop.
        var module = NativeLibrary.Load(library);
        try
        {
            var initialize = Marshal.GetDelegateForFunctionPointer<InitializeDesktop>(NativeLibrary.GetExport(module, "OrganizerInitializeDesktop"));
            var result = initialize(DesktopHost.FindDesktop().ViewWindow, out var stage);
            if (result < 0) throw new NativeDesktopInitializationException(result, stage);
            return Find() ?? throw new IOException("原生桌面组件没有就绪，已保留原生桌面。");
        }
        finally { NativeLibrary.Free(module); }
    }
    private static string Register(string dataDirectory)
    {
        var source = Path.Combine(AppContext.BaseDirectory, "Organizer.NativeBridge.dll");
        if (!File.Exists(source)) throw new FileNotFoundException("缺少原生桌面组件，保留原生图标。", source);
        var hash = SHA256.HashData(File.ReadAllBytes(source)); var version = Convert.ToHexString(hash)[..16];
        var folder = Path.Combine(AppContext.BaseDirectory, "native-bridge", version); Directory.CreateDirectory(folder);
        var library = Path.Combine(folder, "Organizer.NativeBridge.dll"); if (!File.Exists(library)) File.Copy(source, library);
        // Versioned CLSID avoids Explorer reusing a cached factory from an older binary.
        var guidBytes = hash[..16]; BitConverter.GetBytes(0x47E7B601u).CopyTo(guidBytes, 0); var clsid = new Guid(guidBytes).ToString("B");
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\CLSID\" + clsid + @"\InprocServer32"))
        { key.SetValue("", library); key.SetValue("ThreadingModel", "Apartment"); }
        // Explorer caches handler objects by registration name as well as CLSID.
        // A new binary therefore gets a new handler name; remove only our previous registrations.
        using (var handlers = Registry.CurrentUser.CreateSubKey(@"Software\Classes\DesktopBackground\shellex\ContextMenuHandlers"))
        {
            var name = "Gexu.Native." + version;
            var changed = false;
            using (var key = handlers.CreateSubKey(name))
            {
                changed = !string.Equals(key.GetValue("") as string, clsid, StringComparison.OrdinalIgnoreCase);
                key.SetValue("", clsid);
            }
            foreach (var previous in handlers.GetSubKeyNames().Where(n => n != name &&
                (n == "Gexu.Native" || n.StartsWith("Gexu.Native.", StringComparison.Ordinal))))
            {
                using var key = handlers.OpenSubKey(previous);
                if (key?.GetValue("") is not string old || !old.StartsWith("{47e7b601-", StringComparison.OrdinalIgnoreCase)) continue;
                key.Close(); handlers.DeleteSubKey(previous); changed = true;
            }
            if (changed) SHChangeNotify(0x08000000, 0x2000, 0, 0);
        }
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Gexu\NativeBridge"))
        { key.SetValue("Application", Environment.ProcessPath!); key.SetValue("DataDirectory", dataDirectory); }
        return library;
    }
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InitializeDesktop(nint target, out uint stage);
    [StructLayout(LayoutKind.Sequential)] private struct CopyData { internal nuint Tag; internal int Length; internal nint Data; }
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint change, uint flags, nint first, nint second);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint child, string name, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", SetLastError = true)] private static extern nint SendMessageTimeout(nint window, uint message, nint sender, ref CopyData data, uint flags, uint timeout, out nuint result);
}
