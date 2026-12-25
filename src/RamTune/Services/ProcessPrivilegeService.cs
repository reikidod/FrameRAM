using System.Diagnostics;
using System.Runtime.InteropServices;
using RamTune.Interop;

namespace RamTune.Services;

/// <summary>
/// Enables SeDebugPrivilege for the current elevated process when Windows grants it.
/// This does not bypass protected-process, PPL, or Defender Tamper Protection boundaries.
/// </summary>
internal static class ProcessPrivilegeService
{
    private const int ErrorNotAllAssigned = 1300;
    private const uint TokenAccess = NativeMethods.TOKEN_ADJUST_PRIVILEGES | NativeMethods.TOKEN_QUERY;

    public static bool TryEnableDebugPrivilege(out string message)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            using var current = Process.GetCurrentProcess();
            if (!NativeMethods.OpenProcessToken(current.Handle, TokenAccess, out token))
            {
                message = $"Не удалось открыть токен процесса (Win32: {Marshal.GetLastWin32Error()}).";
                return false;
            }

            if (!NativeMethods.LookupPrivilegeValue(null, "SeDebugPrivilege", out var luid))
            {
                message = $"Windows не распознала SeDebugPrivilege (Win32: {Marshal.GetLastWin32Error()}).";
                return false;
            }

            var privileges = new NativeMethods.TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = NativeMethods.SE_PRIVILEGE_ENABLED
            };

            if (!NativeMethods.AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
            {
                message = $"Не удалось включить SeDebugPrivilege (Win32: {Marshal.GetLastWin32Error()}).";
                return false;
            }

            int error = Marshal.GetLastWin32Error();
            if (error == ErrorNotAllAssigned)
            {
                message = "Текущий токен не содержит SeDebugPrivilege. Запустите FrameRAM с правами администратора.";
                return false;
            }

            message = "SeDebugPrivilege включён. Ограничения защищённых процессов Windows остаются в силе.";
            return true;
        }
        finally
        {
            if (token != IntPtr.Zero)
                NativeMethods.CloseHandle(token);
        }
    }
}
