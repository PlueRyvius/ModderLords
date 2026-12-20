using System;
using System.Runtime.InteropServices;

/// <summary>
/// Linux only: keeps the fault signals with the .NET runtime.
///
/// .NET on Linux turns an ordinary fault in managed code (a null dereference, for example) into a catchable
/// exception: its handlers for SIGSEGV, SIGBUS, SIGFPE, SIGILL and SIGTRAP recognise the fault and throw. TaleWorlds'
/// Linux engine (libRgl) installs its own crash handler for the same signals at start-up, after the runtime's, so on
/// a Linux dedicated server every such fault, even one the code catches, takes the server down. Harmony makes these
/// faults routinely while patching, so any mod that patches at load (Retinues, ModderLords.Compat) killed the server
/// with "attempted to call a UnmanagedCallersOnly method from managed code" (2026-12-20, on Ubuntu).
///
/// This saves the runtime's handlers before the engine starts and puts them back after the engine has replaced them:
/// at each assembly load, which first happens long before any module loads. A real native crash still ends the
/// process: the runtime passes faults it does not recognise as managed on to the default action. Nothing changes on
/// Windows, where the engine does not touch these signals.
/// </summary>
internal static class FaultSignals
{
    private static readonly int[] Signals = { 4, 5, 7, 8, 11 }; // SIGILL, SIGTRAP, SIGBUS, SIGFPE, SIGSEGV

    // struct sigaction is 152 bytes on glibc for x86-64 and arm64; the kernel never writes past it. The handler
    // pointer is its first field, which is all we compare.
    private const int SigactionSize = 256;

    private static IntPtr[]? _saved;
    private static int _told;

    [DllImport("libc", EntryPoint = "sigaction", SetLastError = true)]
    private static extern int Sigaction(int signal, IntPtr act, IntPtr oldact);

    public static void Keep()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return;
        if (Environment.GetEnvironmentVariable("MODDERLORDS_KEEP_FAULT_SIGNALS") == "0") return;
        try
        {
            var saved = new IntPtr[Signals.Length];
            for (var i = 0; i < Signals.Length; i++)
            {
                saved[i] = Marshal.AllocHGlobal(SigactionSize);
                if (Sigaction(Signals[i], IntPtr.Zero, saved[i]) != 0) return;
            }
            _saved = saved;
            AppDomain.CurrentDomain.AssemblyLoad += (_, e) => Restore(e.LoadedAssembly.GetName().Name);
        }
        catch (Exception ex)
        {
            Console.Out.WriteLine("[ModderLords.Hook] could not keep the fault signals: " + ex.Message);
        }
    }

    private static void Restore(string? at)
    {
        var saved = _saved;
        if (saved == null) return;
        var current = Marshal.AllocHGlobal(SigactionSize);
        try
        {
            for (var i = 0; i < Signals.Length; i++)
            {
                if (Sigaction(Signals[i], IntPtr.Zero, current) != 0) continue;
                if (Marshal.ReadIntPtr(current) == Marshal.ReadIntPtr(saved[i])) continue;
                Sigaction(Signals[i], saved[i], IntPtr.Zero);
                if (_told++ < Signals.Length)
                    Console.Out.WriteLine($"[ModderLords.Hook] gave signal {Signals[i]} back to .NET (the engine had taken it; at {at})");
            }
        }
        catch { }
        finally { Marshal.FreeHGlobal(current); }
    }
}
