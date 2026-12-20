using System;
using System.Runtime.InteropServices;

public static class LowLauncher
{
    [StructLayout(LayoutKind.Sequential)]
    struct SidAndAttributes { public IntPtr Sid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ProcessInformation { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool DuplicateTokenEx(IntPtr existing, uint access, IntPtr attributes, int impersonation, int type, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool ConvertStringSidToSid(string text, out IntPtr sid);
    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool SetTokenInformation(IntPtr token, int cls, ref SidAndAttributes info, int length);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string app, string commandLine, uint flags, IntPtr environment, string cwd, ref StartupInfo si, out ProcessInformation pi);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUserW(IntPtr token, string app, string commandLine, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr environment, string cwd, ref StartupInfo si, out ProcessInformation pi);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    public static int Launch(string app, string commandLine, string cwd)
    {
        IntPtr token, lowToken, sid;
        if (!OpenProcessToken(GetCurrentProcess(), 0xF01FF, out token)) return -Marshal.GetLastWin32Error();
        if (!DuplicateTokenEx(token, 0xF01FF, IntPtr.Zero, 2, 1, out lowToken)) return -Marshal.GetLastWin32Error();
        if (!ConvertStringSidToSid("S-1-16-4096", out sid)) return -Marshal.GetLastWin32Error();
        var label = new SidAndAttributes { Sid = sid, Attributes = 0x20 };
        if (!SetTokenInformation(lowToken, 25, ref label, Marshal.SizeOf(typeof(SidAndAttributes)))) return -Marshal.GetLastWin32Error();
        var si = new StartupInfo { cb = Marshal.SizeOf(typeof(StartupInfo)) };
        ProcessInformation pi;
        bool ok = CreateProcessWithTokenW(lowToken, 0, app, commandLine, 0, IntPtr.Zero, cwd, ref si, out pi);
        if (!ok) ok = CreateProcessAsUserW(lowToken, app, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, cwd, ref si, out pi);
        if (!ok) return -Marshal.GetLastWin32Error();
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return pi.dwProcessId;
    }
}
