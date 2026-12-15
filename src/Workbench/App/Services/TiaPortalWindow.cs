using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using TiaOpenness.Core.Environment;

namespace TiaOpenness.Gui.Services;

/// <summary>
/// Puts a TIA Portal window in front after the user asked for it. Windows may refuse, and nothing in the window is clicked or read: the
/// question whether a program may have access is the user's to answer.
/// </summary>
internal static class TiaPortalWindow
{
    private const int Restore = 9;

    internal static bool BringToFront()
    {
        var processes = Process.GetProcessesByName(OpennessDoctor.PortalProcessName);
        try
        {
            IntPtr main = processes.Select(process => process.MainWindowHandle).FirstOrDefault(handle => handle != IntPtr.Zero);
            if (main == IntPtr.Zero) return false;
            if (IsIconic(main)) ShowWindow(main, Restore);
            // The question is the window that was active last and keeps the main window waiting.
            return SetForegroundWindow(GetLastActivePopup(main));
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetLastActivePopup(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
}
