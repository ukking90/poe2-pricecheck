using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PoE2PriceCheck;

/// <summary>단축키 하나(가상 키 코드 + 수정키)</summary>
public sealed record HotKey(uint Vk, uint Modifiers)
{
    public static readonly HotKey Preview = new('D', Native.MOD_CONTROL);
    public static readonly HotKey Detail = new('D', Native.MOD_CONTROL | Native.MOD_SHIFT);
    /// <summary>장착한 템 위에서 "내 장비로 기억"</summary>
    public static readonly HotKey Remember = new('E', Native.MOD_CONTROL | Native.MOD_SHIFT);

    /// <summary>눌린 키에서 단축키를 만든다. 수정키만 눌렀거나 수정키가 없으면 null(게임 입력을 가로채지 않게)</summary>
    public static HotKey? From(Key key, ModifierKeys modifiers)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin
            || modifiers == ModifierKeys.None) return null;
        // ModifierKeys 의 값은 MOD_ALT·MOD_CONTROL·MOD_SHIFT·MOD_WIN 과 같다
        return KeyInterop.VirtualKeyFromKey(key) is var vk and not 0 ? new HotKey((uint)vk, (uint)modifiers) : null;
    }

    /// <summary>C 키는 게임에 복사 키를 보낼 때 쓴다. 단축키로 잡으면 앱이 제가 보낸 복사 키를 가로채 늘 실패한다</summary>
    public bool UsesCopyKey => Vk == Native.VK_C;

    public override string ToString()
    {
        const uint vkToChar = 2;
        char ch = (char)(Native.MapVirtualKey(Vk, vkToChar) & 0x7FFF);
        var name = Vk is >= 0x70 and <= 0x87 ? $"F{Vk - 0x6F}" : ch > ' ' ? char.ToUpperInvariant(ch).ToString() : KeyInterop.KeyFromVirtualKey((int)Vk).ToString();
        return (Has(Native.MOD_CONTROL) ? "Ctrl+" : "") + (Has(Native.MOD_ALT) ? "Alt+" : "") + (Has(Native.MOD_SHIFT) ? "Shift+" : "")
            + (Has(Native.MOD_WIN) ? "Win+" : "") + name;
    }
    private bool Has(uint m) => (Modifiers & m) != 0;
}

/// <summary>단축키가 눌린 그때의 사정</summary>
/// <param name="Window">앞에 있던 창. 복사 키는 이 창이 그대로 앞일 때만 보낸다</param>
internal sealed record HotKeyPress(HotKey Key, IntPtr Window);

/// <summary>전역 단축키(RegisterHotKey). 기본은 게임 창이 앞에 있을 때만 등록해 다른 프로그램의 Ctrl+D 를 뺏지 않는다.
/// 앞 창이 바뀔 때 윈도우가 알려 주므로(SetWinEventHook) 계속 들여다보지 않는다. 키보드 후킹은 쓰지 않는다.</summary>
internal sealed class HotKeyCenter : IDisposable
{
    private readonly HwndSource _window = new(new HwndSourceParameters("PoE2PriceCheck") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 });
    private readonly Native.WinEventProc _onForeground; // 부르는 동안 가비지로 치워지지 않게 잡아 둔다
    private readonly IntPtr[] _hooks;
    private IReadOnlyList<(HotKey Key, Action<HotKeyPress> Run)> _keys = [];
    private bool _registered, _suspended, _stopped;
    /// <summary>눌린 채로 있는 단축키 글자 키. 뗄 때까지 같은 키는 다시 받지 않는다(길게 눌러 생기는 반복 무시)</summary>
    private uint _held;
    /// <summary>복사 키를 보내는 동안의 단축키 글자 키</summary>
    private uint _copying;
    /// <summary>게임에 새지 않게 받아 버리고 있는 조합</summary>
    private HashSet<(uint Vk, uint Modifiers)> _guards = [];
    private readonly DispatcherTimer _heldWatch = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(15) };

    /// <summary>등록하지 못한 단축키(다른 프로그램이 이미 쓰는 등). 비면 문제 없음</summary>
    public IReadOnlyList<HotKey> Failed { get; private set; } = [];
    public bool OnlyInGame { get; private set; } = true;
    /// <summary>단축키 글자 키를 아직 누르고 있는지</summary>
    public bool Holding => _held != 0;
    /// <summary>키 입력 기록을 받는 창</summary>
    public HwndSource Window => _window;

    public HotKeyCenter()
    {
        _window.AddHook(OnMessage);
        _onForeground = (_, _, _, _, _, _, _) => Refresh();
        _hooks = [.. new[] { Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_MINIMIZEEND }
            .Select(ev => Native.SetWinEventHook(ev, ev, IntPtr.Zero, _onForeground, 0, 0, 0))];
        _heldWatch.Tick += (_, _) => { if (!Native.IsDown((int)_held)) { _held = 0; _heldWatch.Stop(); Guard(); } };
    }

    public void Set(IReadOnlyList<(HotKey, Action<HotKeyPress>)> keys, bool onlyInGame)
    {
        Unregister();
        (_keys, OnlyInGame) = (keys, onlyInGame);
        Register(); // 다른 프로그램과 겹치는지 바로 알 수 있게 한 번 등록해 보고, 게임이 앞에 없으면 푼다
        Refresh();
    }

    /// <summary>설정 창에서 새 단축키를 누르는 동안 잠깐 멈춘다</summary>
    public void Suspend(bool on) { _suspended = on; Refresh(); }

    /// <summary>앱을 끄기로 했을 때: 더는 단축키를 받지 않고, 막 받은 것도 복사 키를 보내지 않게 한다. 화면이 멈춘 사이 눌려 쌓여 있던 것도 무시한다</summary>
    public void Stop() { _stopped = true; Refresh(); }

    /// <summary>단축키를 누른 그 창이 그대로 앞에 있고, 게임에서만 쓰기로 했으면 그 창이 게임인지(끄기로 했으면 늘 아니다)</summary>
    public bool StillThere(HotKeyPress press) =>
        !_stopped && press.Window != IntPtr.Zero && Native.GetForegroundWindow() == press.Window && (!OnlyInGame || GameWindow.IsActive);

    /// <summary>복사 키를 보내느라 Shift·Alt 상태가 잠깐 달라지는 동안, 사용자가 쥐고 있는 글자 키(길게 누르기·다시 누르기)가
    /// 다른 조합으로 게임에 새지 않게 그 글자 키의 Ctrl·Alt 조합을 모두 받아 버린다. 풀면 원래대로.</summary>
    public IDisposable Swallow(HotKey key)
    {
        _copying = key.Vk;
        Guard();
        return new Undo(() => { _copying = 0; Guard(); });
    }

    /// <summary>받아 버릴 조합을 지금 사정에 맞춘다. 누르고 있는 단축키 글자 키는 뗄 때까지 모든 조합이다:
    /// Ctrl·Shift 부터 떼면 그 뒤의 반복이 맨 글자로 게임에 들어가기 때문이다.</summary>
    private void Guard()
    {
        HashSet<(uint Vk, uint Modifiers)> want = [];
        if (_held != 0) want.UnionWith(Enumerable.Range(0, 8).Select(m => (_held, (uint)m))); // Alt 1, Ctrl 2, Shift 4 의 모든 조합
        if (_copying != 0) want.UnionWith(new uint[] { 1, 2, 3, 5, 6, 7 }.Select(m => (_copying, m))); // 맨 글자와 Shift+글자는 그대로 넘긴다
        want.ExceptWith(_keys.Select(k => (k.Key.Vk, k.Key.Modifiers))); // 단축키 자신은 이미 등록돼 있다
        foreach (var g in _guards.Except(want)) Native.UnregisterHotKey(_window.Handle, GuardId(g));
        foreach (var g in want.Except(_guards)) Native.RegisterHotKey(_window.Handle, GuardId(g), g.Modifiers, g.Vk);
        _guards = want;
    }

    private static int GuardId((uint Vk, uint Modifiers) g) => 100 + (int)(g.Vk * 8 + g.Modifiers);

    private sealed class Undo(Action undo) : IDisposable { public void Dispose() => undo(); }

    private void Refresh()
    {
        bool want = !_stopped && !_suspended && (!OnlyInGame || GameWindow.IsActive);
        if (want && !_registered) Register();
        else if (!want && _registered) Unregister();
    }

    private void Register()
    {
        _registered = true;
        Failed = [.. _keys.Where((k, i) => !Native.RegisterHotKey(_window.Handle, i + 1, k.Key.Modifiers | Native.MOD_NOREPEAT, k.Key.Vk)).Select(k => k.Key)];
    }

    private void Unregister()
    {
        for (int i = 0; i < _keys.Count; i++) Native.UnregisterHotKey(_window.Handle, i + 1);
        _registered = false;
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg != Native.WM_HOTKEY) return IntPtr.Zero;
        handled = true;
        int i = (int)w - 1;
        if (_stopped || i < 0 || i >= _keys.Count || _held == _keys[i].Key.Vk) return IntPtr.Zero;
        _held = _keys[i].Key.Vk;
        _heldWatch.Start();
        Guard();
        _keys[i].Run(new HotKeyPress(_keys[i].Key, Native.GetForegroundWindow()));
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _heldWatch.Stop();
        Unregister();
        (_held, _copying) = (0, 0);
        Guard();
        foreach (var h in _hooks) Native.UnhookWinEvent(h);
        _window.Dispose();
    }
}
