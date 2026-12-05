param([switch]$AllowInteractiveDesktop)
$ErrorActionPreference = 'Stop'
if (-not $AllowInteractiveDesktop) { throw 'Explicit agreement is required for Explorer thread initialization.' }
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:TEMP = Join-Path $projectRoot 'artifacts\probe-temp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Path $env:TEMP -Force | Out-Null
$source = Join-Path $projectRoot 'artifacts\native\Organizer.NativeBridge.dll'
$version = (Get-FileHash -LiteralPath $source).Hash.Substring(0,16)
$folder = Join-Path $projectRoot ('artifacts\bridge-probes\' + $version)
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$library = Join-Path $folder 'Organizer.NativeBridge.dll'
if (-not (Test-Path -LiteralPath $library)) { Copy-Item -LiteralPath $source -Destination $library }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BridgeProbe {
    delegate bool EnumWindow(IntPtr window, IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Initialize(IntPtr view, out uint stage);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow callback, IntPtr data);
    [DllImport("user32.dll",EntryPoint="FindWindowExW",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr child, string name, string title);
    public static object Run(string library) {
        uint shellPid; GetWindowThreadProcessId(GetShellWindow(), out shellPid);
        IntPtr view = IntPtr.Zero;
        EnumWindows((window, data) => {
            var candidate = FindWindowEx(window, IntPtr.Zero, "SHELLDLL_DefView", null);
            uint pid; GetWindowThreadProcessId(candidate, out pid);
            if (candidate == IntPtr.Zero || pid != shellPid) return true;
            view = candidate; return false;
        }, IntPtr.Zero);
        if (view == IntPtr.Zero) throw new Exception("Native desktop view not found.");
        var module = NativeLibrary.Load(library);
        try {
            var init = Marshal.GetDelegateForFunctionPointer<Initialize>(NativeLibrary.GetExport(module, "OrganizerInitializeDesktop"));
            uint stage; var result = init(view, out stage);
            var broker = FindWindowEx(new IntPtr(-3), IntPtr.Zero, "Gexu.NativeDesktop.Broker.v5", null);
            uint brokerPid; var brokerThread = GetWindowThreadProcessId(broker, out brokerPid);
            uint viewPid; var viewThread = GetWindowThreadProcessId(view, out viewPid);
            return new { Result = "0x" + unchecked((uint)result).ToString("X8"), Stage = stage,
                View = view.ToInt64(), ExplorerPid = viewPid, ViewThread = viewThread, Broker = broker.ToInt64(),
                BrokerPid = brokerPid, BrokerThread = brokerThread, Library = library, FilesChanged = false, DesktopRefreshed = false };
        } finally { NativeLibrary.Free(module); }
    }
}
'@
[BridgeProbe]::Run($library) | ConvertTo-Json | Tee-Object -FilePath (Join-Path $projectRoot 'artifacts\bridge-probe.json')
