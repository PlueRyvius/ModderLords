using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ModderLords.Core.Launch;

/// <summary>How the game's first window shows. Test runs use the last two, so the game never takes the player's focus.</summary>
public enum GameWindowStart
{
    /// <summary>As Windows and the game decide: in front, with the focus.</summary>
    Normal,
    /// <summary>Shown without the focus, behind the window the player is using.</summary>
    Behind,
    /// <summary>Minimized, without the focus.</summary>
    Minimized,
}

/// <summary>
/// Starts a program the way <see cref="ProcessStartInfo.UseShellExecute"/> does, but tells Windows how its first window
/// shows. Windows applies the starter's show command to a program's first <c>ShowWindow</c> call, so a game started
/// with <see cref="GameWindowStart.Minimized"/> opens minimized and never takes the focus or the mouse, instead of
/// taking them until something minimizes it.
/// </summary>
public static class BackgroundLaunch
{
    public static Process Start(string exe, string workingDirectory, IEnumerable<string> arguments, GameWindowStart window)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("BackgroundLaunch is Windows only");
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_FLAG_NO_UI,
            lpVerb = "open",
            lpFile = exe,
            lpParameters = CommandLine(arguments),
            lpDirectory = workingDirectory,
            nShow = window switch
            {
                GameWindowStart.Minimized => SW_SHOWMINNOACTIVE,
                GameWindowStart.Behind => SW_SHOWNOACTIVATE,
                _ => SW_SHOWNORMAL,
            },
        };
        if (!ShellExecuteEx(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows did not start " + exe);
        if (info.hProcess == IntPtr.Zero) throw new InvalidOperationException("Windows did not start " + exe);
        try { return Process.GetProcessById(GetProcessId(info.hProcess)); }
        finally { CloseHandle(info.hProcess); }
    }

    /// <summary>
    /// Joins arguments into one command line that the program splits back into the same list, by the rules
    /// <see cref="ProcessStartInfo.ArgumentList"/> follows: quotes around an argument with a space, a tab or a quote,
    /// or an empty one; a quote inside is escaped, and so are the backslashes before a quote.
    /// </summary>
    public static string CommandLine(IEnumerable<string> arguments)
    {
        var sb = new StringBuilder();
        foreach (var argument in arguments)
        {
            if (sb.Length > 0) sb.Append(' ');
            if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0) { sb.Append(argument); continue; }
            sb.Append('"');
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') sb.Append('\\', backslashes * 2 + 1);
                else sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2).Append('"');
        }
        return sb.ToString();
    }

    private const uint SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_FLAG_NO_UI = 0x400;
    private const int SW_SHOWNORMAL = 1, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        public string? lpVerb;
        public string lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIconOrMonitor;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO info);
    [DllImport("kernel32.dll")] private static extern int GetProcessId(IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
