using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Organizer.Windows;

internal static class DesktopBackgroundMenu
{
    private const string VerbPath = @"Software\Classes\DesktopBackground\shell\Gexu.NewPanel";
    private const string LegacyHandlerPath = @"Software\Classes\DesktopBackground\shellex\ContextMenuHandlers";

    internal static void Register(string executable, string dataDirectory)
    {
        using var verb = Registry.CurrentUser.CreateSubKey(VerbPath);
        using var command = verb.CreateSubKey("command");
        var changed = SetDefaultIfChanged(command, BuildCommand(executable, dataDirectory));
        changed |= SetDefaultIfChanged(verb, "新建分区");
        changed |= RemoveLegacyHandlers();
        if (changed) SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0x2000 /* SHCNF_FLUSHNOWAIT */, 0, 0);
    }

    internal static string BuildCommand(string executable, string dataDirectory)
    {
        // Explorer expands percent placeholders in verb templates. Double literal percent signs in paths.
        executable = executable.Replace("%", "%%");
        dataDirectory = dataDirectory.Replace("%", "%%");
        // A closing quote must be preceded by pairs of backslashes to preserve a trailing separator.
        var trailingBackslashes = dataDirectory.Length - dataDirectory.TrimEnd('\\').Length;
        return $"\"{executable}\" --new-panel --data-dir \"{dataDirectory}{new string('\\', trailingBackslashes)}\"";
    }

    private static bool SetDefaultIfChanged(RegistryKey key, string value)
    {
        if (key.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string current && current == value
            && key.GetValueKind("") == RegistryValueKind.String) return false;
        key.SetValue("", value, RegistryValueKind.String);
        return true;
    }

    private static bool RemoveLegacyHandlers()
    {
        using var handlers = Registry.CurrentUser.OpenSubKey(LegacyHandlerPath, writable: true);
        if (handlers is null) return false;
        var changed = false;
        foreach (var name in handlers.GetSubKeyNames())
        {
            if (!IsLegacyName(name)) continue;
            using var handler = handlers.OpenSubKey(name, writable: true);
            if (!IsLegacyHandler(name, handler?.GetValue("") as string)) continue;
            if (handler!.SubKeyCount == 0 && handler.ValueCount == 1)
            {
                handler.Close();
                handlers.DeleteSubKey(name, throwOnMissingSubKey: false);
            }
            else handler.DeleteValue("", throwOnMissingValue: false);
            changed = true;
        }
        return changed;
    }

    internal static bool IsLegacyHandler(string name, string? value)
        => IsLegacyName(name) && Guid.TryParseExact(value, "B", out var clsid)
            && clsid.ToString("D").StartsWith("47e7b601-", StringComparison.Ordinal);

    private static bool IsLegacyName(string name)
        => name.Equals("Gexu.Native", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("Gexu.Native.", StringComparison.OrdinalIgnoreCase);

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint change, uint flags, nint first, nint second);
}
