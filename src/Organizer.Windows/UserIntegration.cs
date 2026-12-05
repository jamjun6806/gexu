using Microsoft.Win32;

namespace Organizer.Windows;

public static class UserIntegration
{
    public static void SetStartup(bool enabled, string executable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
        if (enabled) key.SetValue("DesktopOrganizer", "\"" + executable + "\" --desktop");
        else key.DeleteValue("DesktopOrganizer", false);
    }
}
