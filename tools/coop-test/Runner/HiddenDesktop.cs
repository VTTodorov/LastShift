using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LastShift.CoopTest;

/// <summary>
/// Starts programs on a Windows desktop of their own, which is never shown. They draw as always, but their windows,
/// mouse and keyboard are not on the user's desktop. All of them end with this program.
/// </summary>
internal sealed unsafe class HiddenDesktop : IDisposable
{
    private const uint AllAccess = 0x10000000;
    private const uint BelowNormal = 0x4000;
    private const uint Suspended = 0x4;
    private const uint NoWindow = 0x08000000;
    private const uint KillOnJobClose = 0x2000;

    private readonly string _name = "LastShiftTest" + Environment.ProcessId;
    private readonly nint _desktop;
    private readonly nint _job;

    public HiddenDesktop()
    {
        _desktop = CreateDesktopW(_name, 0, 0, 0, AllAccess, 0);
        _job = CreateJobObjectW(0, null);
        var limits = new JobLimits { LimitFlags = KillOnJobClose };
        if (_desktop == 0 || _job == 0 || !SetInformationJobObject(_job, 9, &limits, (uint)sizeof(JobLimits)))
        {
            throw new Win32Exception();
        }
    }

    public System.Diagnostics.Process Start(string file, string arguments, string folder, bool console = false)
    {
        fixed (char* desktop = "WinSta0\\" + _name)
        {
            var start = new StartupInfo { Size = sizeof(StartupInfo), Desktop = desktop };
            var flags = Suspended | BelowNormal | (console ? NoWindow : 0);
            if (!CreateProcessW(file, $"\"{file}\" {arguments}\0".ToCharArray(), 0, 0, false, flags, 0, folder, ref start, out var made))
            {
                throw new Win32Exception();
            }

            // Before it runs, so that it can never be left behind.
            AssignProcessToJobObject(_job, made.Process);
            var process = System.Diagnostics.Process.GetProcessById(made.ProcessId);
            _ = process.Handle;
            ResumeThread(made.Thread);
            CloseHandle(made.Thread);
            CloseHandle(made.Process);
            return process;
        }
    }

    public void Dispose()
    {
        CloseHandle(_job);
        CloseDesktop(_desktop);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public char* Reserved;
        public char* Desktop;
        public char* Title;
        public int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        public short Show, ReservedSize;
        public nint ReservedBytes, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct JobLimits
    {
        [FieldOffset(16)] public uint LimitFlags;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32")]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string file, char[] line, nint process, nint thread, bool inherit, uint flags, nint environment, string folder, ref StartupInfo start, out ProcessInfo made);

    [DllImport("kernel32")]
    private static extern uint ResumeThread(nint thread);

    [DllImport("kernel32")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint security, string name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint job, int kind, void* information, uint length);

    [DllImport("kernel32")]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
}
