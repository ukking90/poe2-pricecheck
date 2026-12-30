using System.Security;
using Microsoft.Win32;

namespace PoE2PriceCheck;

/// <summary>윈도우 켤 때 저절로 시작: 지금 사용자의 시작 목록(HKCU 의 Run)에 이 앱을 적거나 지운다. 관리자 권한이 필요 없다.
/// 켜졌는지를 설정 파일에 따로 적지 않고 늘 윈도우에서 읽는다: 작업 관리자에서 끄거나 켠 것과 어긋나지 않게.
/// 적는 경로는 업데이트해도 그대로인 current 폴더의 앱이다(Velopack 은 그 폴더의 내용만 바꿔 끼운다).</summary>
/// <remarks>simplified: 윈도우가 켜진 직후 인터넷이 아직 안 되면 켤 때의 저절로 업데이트를 건너뛰고, 한 시간 뒤 확인해 빨간 점으로만 알린다(README 에 적음).
/// 자주 겪으면 Updater.Start 의 첫 확인이 연결 실패일 때 몇 분 동안 다시 해 보게 한다.</remarks>
internal static class StartAtLogin
{
    /// <summary>윈도우가 켠 것임을 알리는 표시. 이때는 창을 띄우지 않고 트레이에만 뜬다</summary>
    public const string Argument = "--startup";
    private const string Name = "PoE2PriceCheck";
    /// <summary>윈도우는 이보다 긴 줄을 실행하지 않는다</summary>
    private const int LongestCommand = 260;

    public enum Status
    {
        Off, On,
        /// <summary>등록돼 있지만 작업 관리자(또는 윈도우 설정)의 시작 앱에서 꺼 둠</summary>
        TurnedOffInWindows,
    }

    /// <summary>시험에서는 바꿔 쓴다</summary>
    internal static string Root { get; set; } = @"Software\Microsoft\Windows\CurrentVersion";
    private static string RunKey => Root + @"\Run";
    /// <summary>작업 관리자가 시작 앱을 켜고 끈 것을 적는 곳. 공개된 규격은 없고, 첫 바이트가 홀수면 꺼 둔 것이다(02·06 켬, 03·07 끔)</summary>
    private static string ApprovedKey => Root + @"\Explorer\StartupApproved\Run";

    private static string Quoted => $"\"{Path.GetFullPath(Environment.ProcessPath!)}\"";

    public static Status Now
    {
        get
        {
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(RunKey);
                if (!IsOurs(run)) return Status.Off;
                using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return approved?.GetValue(Name) is byte[] { Length: > 0 } mark && mark[0] % 2 == 1 ? Status.TurnedOffInWindows : Status.On;
            }
            catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return Status.Off; }
        }
    }

    /// <summary>등록하거나 지운다. 사용자가 이 앱에서 직접 켜면 작업 관리자에서 꺼 둔 표시도 지워 정말 켜지게 한다.
    /// 다른 자리에 있는 같은 앱(zip 으로 푼 것 등)이 적은 것은 지우지 않는다.</summary>
    /// <returns>못 했으면 false</returns>
    public static bool Set(bool on)
    {
        try
        {
            var command = $"{Quoted} {Argument}";
            if (on && command.Length > LongestCommand) return false;
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            if (!on && !IsOurs(run)) return true;
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
            approved?.DeleteValue(Name, throwOnMissingValue: false);
            if (on) run.SetValue(Name, command); else run.DeleteValue(Name, throwOnMissingValue: false);
            return true;
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    private static bool IsOurs(RegistryKey? run) => run?.GetValue(Name) is string s && s.StartsWith(Quoted, StringComparison.OrdinalIgnoreCase);
}
