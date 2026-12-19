using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace PoE2PriceCheck;

/// <summary>복사 키를 한 번 보내고, 끝나면 키보드 상태를 사용자가 실제로 쥐고 있는 대로 맞춘다.
/// 복사 키(Ctrl+Alt+C)에 Shift 가 섞이지 않게 쥐고 있는 Shift 를 잠깐 떼어 보내야 한다. 그 뒤 아직 쥐고 있으면 다시 누르고, 그사이 손을 뗐으면
/// 그대로 둔다. 어느 쪽인지는 윈도우의 키 입력 기록(Raw Input)으로 안다: 우리가 보낸 키에는 표식을 붙여 사용자 것과 가른다.</summary>
internal sealed class CopyKeys : IDisposable
{
    private const uint Mark = 0x50324350; // 'P2CP'
    private static readonly int[] Modifiers =
        [Native.VK_LSHIFT, Native.VK_RSHIFT, Native.VK_LCONTROL, Native.VK_RCONTROL, Native.VK_LMENU, Native.VK_RMENU];

    private readonly HwndSource _window;
    private readonly bool _watching;
    /// <summary>사용자가 실제로 쥐고 있는 수정키</summary>
    private readonly Dictionary<int, bool> _user;
    /// <summary>눌러 놓고 아직 떼지 않은 키를 떼는 차례</summary>
    private (int Vk, bool Down)[] _release = [];
    private bool _finished;

    public CopyKeys(HwndSource window)
    {
        _window = window;
        _window.AddHook(OnMessage);
        // 기록부터 켜고 지금 상태를 읽는다. 거꾸로 하면 그 사이에 뗀 것을 놓쳐, 뗀 키를 다시 눌러 버린다
        _watching = Listen(Native.RIDEV_INPUTSINK, window.Handle);
        _user = Modifiers.ToDictionary(k => k, Native.IsDown);
    }

    public void Dispose()
    {
        if (_watching) Listen(Native.RIDEV_REMOVE, IntPtr.Zero);
        _window.RemoveHook(OnMessage);
    }

    private static bool Listen(uint flags, IntPtr target) => // 1/6 = 키보드
        Native.RegisterRawInputDevices([new() { UsagePage = 1, Usage = 6, Flags = flags, Target = target }], 1, (uint)Marshal.SizeOf<Native.RAWINPUTDEVICE>());

    public async Task Send(bool advanced)
    {
        (var press, _release) = Plan(advanced, Native.IsDown);
        try
        {
            Send(press);
            await Task.Delay(15); // 게임이 놓치지 않게 잠깐 쥔다
        }
        finally { Release(); }
        for (int round = 0, matched = 0; round < Rounds && matched < 2 && !_finished; round++)
        {
            await Task.Delay(Pause);
            if (!_finished) matched = Match() ? matched + 1 : 0;
        }
    }

    /// <summary>앱이 꺼질 때 보내던 것을 이 자리에서 마저 끝낸다(보통 0.05초). 꺼지면 위의 기다림 뒤가 실행되지 않아, 그냥 두면 키가 눌린 채 남는다</summary>
    public void Finish()
    {
        _finished = true;
        Release();
        for (int round = 0, matched = 0; round < Rounds && matched < 2; round++)
        {
            Thread.Sleep(Pause);
            matched = Match() ? matched + 1 : 0;
        }
    }

    private void Release()
    {
        if (_release.Length > 0) Send(_release);
        _release = [];
    }

    /// <summary>보낼 키 순서. 누르는 묶음을 한 번에 보내 그 사이에 다른 입력이 끼지 않게 한다.
    /// 사용자가 쥐고 있는 Ctrl 은 그대로 쓰고, 복사에 없는 키(Shift 등)는 먼저 뗀다(되누르기는 Match 가 한다).</summary>
    internal static ((int Vk, bool Down)[] Press, (int Vk, bool Down)[] Release) Plan(bool advanced, Func<int, bool> isDown)
    {
        int[] drop = advanced ? [Native.VK_LSHIFT, Native.VK_RSHIFT] : [Native.VK_LSHIFT, Native.VK_RSHIFT, Native.VK_LMENU, Native.VK_RMENU];
        List<int> hold = [];
        if (!isDown(Native.VK_CONTROL)) hold.Add(Native.VK_LCONTROL);
        if (advanced && !isDown(Native.VK_MENU)) hold.Add(Native.VK_LMENU);
        return ([.. drop.Where(isDown).Select(k => (k, false)), .. hold.Select(k => (k, true)), (Native.VK_C, true)],
                [(Native.VK_C, false), .. Enumerable.Reverse(hold).Select(k => (k, false))]);
    }

    /// <summary>키 입력 기록이 도착하게 두는 사이(ms)와, 맞을 때까지 다시 보는 횟수</summary>
    private const int Pause = 20, Rounds = 20;

    /// <summary>윈도우가 아는 수정키 상태를 사용자가 쥔 상태와 맞춘다. 되누르는 바로 그때 손을 떼면 눌린 채 남을 수 있어,
    /// 두 번 이어서 맞을 때까지(보통 0.05초) 다시 부른다.</summary>
    /// <returns>이미 맞았으면 true</returns>
    private bool Match()
    {
        ReadPending();
        var wrong = Modifiers.Where(k => Native.IsDown(k) != _user[k]).Select(k => (Vk: k, Down: _user[k]))
            // 기록을 못 받으면 손을 뗐는지 알 수 없다. 눌린 채 남는 것보다 낫게, 되누르지 않는다
            .Where(k => _watching || !k.Down).ToArray();
        if (wrong.Length > 0) Send(wrong);
        return wrong.Length == 0;
    }

    /// <summary>도착해 있는 기록을 모두 읽는다. 윈도우는 입력을 다른 일보다 나중에 꺼내 주므로, 화면 일이 밀려 있으면 손을 뗀 기록이 늦게 온다</summary>
    private void ReadPending()
    {
        while (Native.PeekMessage(out var m, _window.Handle, Native.WM_INPUT, Native.WM_INPUT, 1)) Native.DispatchMessage(ref m); // 1 = 꺼내면서
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        uint size = (uint)Marshal.SizeOf<Native.RAWKEY>();
        if (msg != Native.WM_INPUT || Native.GetRawInputData(l, Native.RID_INPUT, out var key, ref size, 24) == uint.MaxValue || key.Extra == Mark) return IntPtr.Zero;
        bool right = (key.Flags & Native.RI_KEY_E0) != 0;
        int vk = key.VKey switch
        {
            Native.VK_SHIFT => key.MakeCode == 0x36 ? Native.VK_RSHIFT : Native.VK_LSHIFT,
            Native.VK_CONTROL => right ? Native.VK_RCONTROL : Native.VK_LCONTROL,
            Native.VK_MENU => right ? Native.VK_RMENU : Native.VK_LMENU,
            _ => 0,
        };
        if (vk != 0) _user[vk] = (key.Flags & Native.RI_KEY_BREAK) == 0;
        return IntPtr.Zero; // 윈도우의 기본 처리(기록 정리)는 그대로 둔다
    }

    private static void Send((int Vk, bool Down)[] keys)
    {
        var inputs = keys.Select(k => new Native.INPUT
        {
            Type = Native.INPUT_KEYBOARD,
            Key = new()
            {
                Vk = (ushort)k.Vk, Scan = (ushort)Native.MapVirtualKey((uint)k.Vk, 0), Extra = (nint)Mark,
                Flags = (k.Down ? 0 : Native.KEYEVENTF_KEYUP) | (k.Vk is Native.VK_RMENU or Native.VK_RCONTROL or Native.VK_RSHIFT ? Native.KEYEVENTF_EXTENDEDKEY : 0), // 오른쪽 키 표시
            },
        }).ToArray();
        Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
    }
}
