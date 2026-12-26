param([string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\Gexu'), [switch]$SkipShortcuts)
$ErrorActionPreference = 'Stop'
$installTarget = [System.IO.Path]::GetFullPath($InstallDirectory)
if ($installTarget -eq [IO.Path]::GetPathRoot($installTarget)) { throw 'Cannot install to a drive root.' }
if ((Test-Path -LiteralPath $installTarget) -and (Get-ChildItem -LiteralPath $installTarget -Force | Select-Object -First 1) -and -not (Test-Path -LiteralPath (Join-Path $installTarget '.gexu-install'))) { throw 'Choose an empty directory or an existing Gexu installation.' }
$sourceApp = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path -LiteralPath (Join-Path $sourceApp 'Organizer.exe'))) { throw 'Missing app/Organizer.exe. Extract the full package first.' }
if (Test-Path -LiteralPath (Join-Path $sourceApp 'data')) { throw 'Use a clean package without portable user data.' }
if (!(Test-Path -LiteralPath (Join-Path $sourceApp 'coreclr.dll'))) {
    $dotnet = Join-Path $env:ProgramW6432 'dotnet\dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet) -or !(& $dotnet --list-runtimes | Where-Object { $_ -match '^Microsoft.WindowsDesktop.App 10\.0\.\d+ ' })) {
        throw 'Install .NET 10 Desktop Runtime x64 or use the self-contained Gexu package.'
    }
    if (Test-Path -LiteralPath (Join-Path $installTarget 'coreclr.dll')) {
        throw 'Choose an empty directory when switching from the self-contained package.'
    }
}
$runningApp = Get-Process -Name Organizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $installTarget 'Organizer.exe') }
if ($runningApp) { throw 'Please quit Gexu from the tray before installing.' }
New-Item -ItemType Directory -Path $installTarget -Force | Out-Null
Get-ChildItem -LiteralPath $sourceApp -Force | Copy-Item -Destination $installTarget -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $installTarget -Force
Set-Content -LiteralPath (Join-Path $installTarget '.gexu-install') -Value $installTarget -Encoding UTF8
if (-not $SkipShortcuts) {
    if (-not ('Gexu.UnicodeShellLink' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Gexu {
    public sealed class ShortcutInfo {
        public string TargetPath { get; set; }
        public string Arguments { get; set; }
    }

    public static class UnicodeShellLink {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink {}

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int maxPath, IntPtr findData, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int maxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int maxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int maxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out ushort hotkey);
            void SetHotkey(ushort hotkey);
            void GetShowCmd(out int showCmd);
            void SetShowCmd(int showCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder iconPath, int maxPath, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pathRel, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory, string iconLocation, int iconIndex, string description) {
            var link = (IShellLinkW)new ShellLink();
            try {
                link.SetPath(targetPath);
                if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
                if (!string.IsNullOrEmpty(workingDirectory)) link.SetWorkingDirectory(workingDirectory);
                if (!string.IsNullOrEmpty(iconLocation)) link.SetIconLocation(iconLocation, iconIndex);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                ((IPersistFile)link).Save(shortcutPath, true);
            } finally { Marshal.ReleaseComObject(link); }
        }

        public static ShortcutInfo Read(string shortcutPath) {
            var link = (IShellLinkW)new ShellLink();
            try {
                ((IPersistFile)link).Load(shortcutPath, 0);
                var target = new StringBuilder(1024);
                var args = new StringBuilder(1024);
                link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
                link.GetArguments(args, args.Capacity);
                return new ShortcutInfo { TargetPath = target.ToString(), Arguments = args.ToString() };
            } finally { Marshal.ReleaseComObject(link); }
        }
    }
}
'@
    }
    $startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Gexu'
    New-Item -ItemType Directory -Path $startMenu -Force | Out-Null
    $shortcutPath = Join-Path $startMenu '格序.lnk'
    $targetExe = Join-Path $installTarget 'Organizer.exe'
    if (Test-Path -LiteralPath $shortcutPath) {
        $existing = [Gexu.UnicodeShellLink]::Read($shortcutPath)
        if ($existing.TargetPath -ne $targetExe -or -not [string]::IsNullOrEmpty($existing.Arguments)) {
            Copy-Item -LiteralPath $shortcutPath -Destination ($shortcutPath + '.bak') -Force
        }
    }
    [Gexu.UnicodeShellLink]::Create(
        $shortcutPath,
        $targetExe,
        '',
        $installTarget,
        (Join-Path $installTarget 'Gexu.ico'),
        0,
        '格序 · 桌面分区'
    )
    $verified = [Gexu.UnicodeShellLink]::Read($shortcutPath)
    if ($verified.TargetPath -ne $targetExe) { throw 'Start menu shortcut verification failed.' }
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Gexu'
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayName -Value '格序 · 桌面分区' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayVersion -Value '0.1.0' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name InstallLocation -Value $installTarget -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name UninstallString -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $installTarget 'uninstall.ps1') + '"') -PropertyType String -Force | Out-Null
}
Write-Output ('Installed: ' + (Join-Path $installTarget 'Organizer.exe'))
