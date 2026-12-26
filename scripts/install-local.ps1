param([string]$ShortcutName = '桌面整理工具', [switch]$StageUpdate)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$packageRoot = & (Join-Path $PSScriptRoot 'resolve-package.ps1')
$installTarget = Join-Path $projectRoot 'installed\桌面整理工具'
$dataTarget = Join-Path $installTarget 'data\Desktop'
if ([string]::IsNullOrWhiteSpace($ShortcutName) -or $ShortcutName.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) { throw 'Invalid shortcut name.' }
# Skip the default Start menu and registry registration: this installation stays in the project.
if ($StageUpdate) { & (Join-Path $PSScriptRoot 'stage-update.ps1') -InstallDirectory $installTarget }
else { & (Join-Path $packageRoot 'install.ps1') -InstallDirectory $installTarget -SkipShortcuts }
if (-not (Test-Path -LiteralPath (Join-Path $installTarget 'Organizer.exe'))) { throw 'Installation failed.' }
Set-Content -LiteralPath (Join-Path $installTarget 'portable.mode') -Value 'Store application data next to the executable.' -Encoding UTF8
New-Item -ItemType Directory -Path $dataTarget -Force | Out-Null
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
if (-not (Test-Path -LiteralPath $desktop)) { throw 'Desktop directory not found.' }
$shortcutPath = Join-Path $desktop ($ShortcutName + '.lnk')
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
$targetLauncher = Join-Path $env:WINDIR 'System32\wscript.exe'
$targetArguments = '//B //Nologo "' + (Join-Path $installTarget 'Launch.vbs') + '"'
if (Test-Path -LiteralPath $shortcutPath) {
    $existing = [Gexu.UnicodeShellLink]::Read($shortcutPath)
    if ($existing.TargetPath -ne $targetLauncher -or $existing.Arguments -ne $targetArguments) {
        $backupDir = Join-Path $projectRoot ('installed\shortcut-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
        New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
        Copy-Item -LiteralPath $shortcutPath -Destination $backupDir
    }
}
[Gexu.UnicodeShellLink]::Create(
    $shortcutPath,
    $targetLauncher,
    $targetArguments,
    $installTarget,
    (Join-Path $installTarget 'Gexu.ico'),
    0,
    $ShortcutName
)
$verified = [Gexu.UnicodeShellLink]::Read($shortcutPath)
if ($verified.TargetPath -ne $targetLauncher -or $verified.Arguments -ne $targetArguments) { throw 'Shortcut verification failed.' }
[pscustomobject]@{Executable=$verified.TargetPath;Data=$dataTarget;Shortcut=$shortcutPath;Arguments=$verified.Arguments;Portable=(Test-Path -LiteralPath (Join-Path $installTarget 'portable.mode'))} | ConvertTo-Json
