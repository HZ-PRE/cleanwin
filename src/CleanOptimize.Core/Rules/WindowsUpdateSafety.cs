using System.Runtime.InteropServices;
using Microsoft.Win32;
using CleanOptimize.Core.Store;

namespace CleanOptimize.Core.Rules;

internal static class WindowsUpdateSafety
{
    internal static string? BlockReason()
    {
        try
        {
            using var reboot = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
            using var servicing = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            if (reboot != null || servicing != null || !ServicesStopped()) return Message;
            return null;
        }
        catch { return Message; } // Unknown state must never allow removal of update payloads.
    }

    internal static string Message => CoreLocalizer.T("clean.update.busy", "更新服务正在运行、系统等待重启或无法确认更新状态，已跳过。请完成更新并重启后再试；不会强制停止更新服务。");
    internal static bool StateAllowsCleanup(uint state) => state == 1; // SERVICE_STOPPED, not pending/paused/running.

    private static bool ServicesStopped()
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero) return false;
        try
        {
            foreach (var name in new[] { "wuauserv", "BITS", "TrustedInstaller", "UsoSvc" })
            {
                var service = OpenService(manager, name, 4);
                if (service == IntPtr.Zero) { if (Marshal.GetLastWin32Error() == 1060) continue; return false; }
                try { if (!QueryServiceStatus(service, out var status) || !StateAllowsCleanup(status.CurrentState)) return false; }
                finally { CloseServiceHandle(service); }
            }
            return true;
        }
        finally { CloseServiceHandle(manager); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatus(IntPtr service, out ServiceStatus status);
    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr service);
}
