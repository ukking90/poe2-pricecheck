using System.Runtime.InteropServices;

namespace PoE2PriceCheck;

/// <summary>지금 앞에 있는 창이 게임인지 본다. 창 제목·종류 이름, 그래도 모르면 실행 파일 이름만 본다(메모리·파일은 건드리지 않음).</summary>
internal static class GameWindow
{
    // 카카오 클라이언트의 실행 파일은 PathOfExile_KG.exe 로 알려져 있다(추정: 공식 포럼 글). 제목·종류 이름은 실제 윈도우에서 확인 전.
    private static readonly string[] Titles = ["Path of Exile 2", "Path of Exile", "패스 오브 엑자일 2"];
    private const string WindowClass = "POEWindowClass";
    private const string ProcessPrefix = "PathOfExile";

    public static bool IsActive => IsGame(Native.GetForegroundWindow());

    private static bool IsGame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var buffer = new char[256];
        if (new string(buffer, 0, Native.GetClassName(hwnd, buffer, buffer.Length)) == WindowClass) return true;
        if (Titles.Contains(new string(buffer, 0, Native.GetWindowText(hwnd, buffer, buffer.Length)).Trim())) return true;
        return ProcessName(hwnd).StartsWith(ProcessPrefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string ProcessName(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return "";
        try
        {
            var path = new char[1024];
            uint size = (uint)path.Length;
            return Native.QueryFullProcessImageName(process, 0, path, ref size) ? Path.GetFileNameWithoutExtension(new string(path, 0, (int)size)) : "";
        }
        finally { Native.CloseHandle(process); }
    }

    /// <summary>앞에 있는 창이 관리자 권한으로 떠 있고 이 앱은 아니면 true: 윈도우가 낮은 권한 프로그램의 키 입력을 막는다</summary>
    public static bool BlocksOurKeys()
    {
        if (Environment.IsPrivilegedProcess) return false;
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out var pid);
        const int accessDenied = 5;
        var process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return Marshal.GetLastWin32Error() == accessDenied;
        try
        {
            if (!Native.OpenProcessToken(process, Native.TOKEN_QUERY, out var token)) return Marshal.GetLastWin32Error() == accessDenied;
            try { return Native.GetTokenInformation(token, Native.TokenElevation, out int elevated, sizeof(int), out _) && elevated != 0; }
            finally { Native.CloseHandle(token); }
        }
        finally { Native.CloseHandle(process); }
    }
}
