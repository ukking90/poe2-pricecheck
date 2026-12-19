using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PoE2PriceCheck;

/// <summary>클립보드를 형식째 보관했다가 되돌린다. 여기 함수들은 한 번만 해 보고 안 되면 바로 돌아온다(기다리기는 ClipboardKeeper 가 한다).</summary>
/// <remarks>simplified: 메모리 덩어리(글자·서식·HTML·파일 목록·비트맵 등)와 벡터 그림(EMF)만 보관한다.
/// 프로그램이 나중에 만들어 주는 파일 내용(메일 첨부를 복사한 것 등)은 되돌리지 못하고 Unkept 로 알린다.</remarks>
internal sealed class ClipboardSnapshot
{
    private readonly List<(uint Format, byte[] Data)> _items = [];
    /// <summary>무언가 있었는데 하나도 보관하지 못했거나, 파일 목록만 있고 그 내용(메일 첨부 등)은 보관하지 못했다</summary>
    public bool Unkept { get; private set; }
    /// <summary>이 내용이 클립보드에 있을 때의 번호(바뀌었는지 볼 때)</summary>
    public uint Sequence { get; private set; }

    private static bool IsMemory(uint f) =>
        f is not (Native.CF_BITMAP or Native.CF_METAFILEPICT or Native.CF_PALETTE or Native.CF_OWNERDISPLAY)
        && f is not (>= Native.CF_DSPBITMAP and <= Native.CF_DSPENHMETAFILE) && f is not (>= Native.CF_PRIVATEFIRST and <= Native.CF_GDIOBJLAST);

    /// <summary>OLE 가 제 창을 가리키려고 넣는 값이라 되돌리면 오히려 잘못된 곳을 가리킨다</summary>
    private static bool IsOlePrivate(uint f) => Name(f) is "DataObject" or "Ole Private Data";

    private static string Name(uint format)
    {
        var name = new char[64];
        return new string(name, 0, Native.GetClipboardFormatName(format, name, name.Length));
    }

    private static bool Open(IntPtr owner, Action body)
    {
        if (!Native.OpenClipboard(owner)) return false;
        try { body(); } finally { Native.CloseClipboard(); }
        return true;
    }

    private static byte[]? Bytes(uint format)
    {
        var mem = Native.GetClipboardData(format);
        if (mem == IntPtr.Zero) return null;
        if (format == Native.CF_ENHMETAFILE)
        {
            var bits = new byte[Native.GetEnhMetaFileBits(mem, 0, null)];
            return bits.Length > 0 && Native.GetEnhMetaFileBits(mem, (uint)bits.Length, bits) > 0 ? bits : null;
        }
        var p = Native.GlobalLock(mem);
        if (p == IntPtr.Zero) return null;
        try
        {
            var data = new byte[(int)Native.GlobalSize(mem)];
            Marshal.Copy(p, data, 0, data.Length);
            return data;
        }
        finally { Native.GlobalUnlock(mem); }
    }

    private static bool Put(uint format, byte[] data)
    {
        if (format == Native.CF_ENHMETAFILE)
        {
            var picture = Native.SetEnhMetaFileBits((uint)data.Length, data);
            if (picture != IntPtr.Zero && Native.SetClipboardData(format, picture) != IntPtr.Zero) return true;
            Native.DeleteEnhMetaFile(picture);
            return false;
        }
        var mem = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (nuint)data.Length);
        if (mem == IntPtr.Zero) return false;
        Marshal.Copy(data, 0, Native.GlobalLock(mem), data.Length);
        Native.GlobalUnlock(mem);
        // 넘겨준 메모리는 윈도우 것이 된다. 거절당했을 때만 직접 푼다
        if (Native.SetClipboardData(format, mem) != IntPtr.Zero) return true;
        Native.GlobalFree(mem);
        return false;
    }

    /// <summary>다른 프로그램이 쥐고 있어 열지 못했으면 null</summary>
    public static ClipboardSnapshot? Take(IntPtr owner)
    {
        var s = new ClipboardSnapshot();
        bool any = false, contentsLost = false;
        int files = 0;
        if (!Open(owner, () =>
        {
            for (uint f = Native.EnumClipboardFormats(0); f != 0; f = Native.EnumClipboardFormats(f))
            {
                any = true;
                var data = IsMemory(f) && !IsOlePrivate(f) ? Bytes(f) : null;
                if (data is { Length: > 0 }) s._items.Add((f, data));
                // 못 읽은 형식이 있다고 모두 알리지는 않는다: 엑셀 등은 늘 그런 것이 섞여 있고 붙여 넣는 데 지장이 없다. 파일 내용은 다르다
                var name = Name(f);
                if (name is "FileGroupDescriptorW" or "FileGroupDescriptor" && data is { Length: >= 4 }) files = BitConverter.ToInt32(data);
                if (name == "FileContents") contentsLost = data is not { Length: > 0 };
            }
            s.Sequence = Native.GetClipboardSequenceNumber(); // 늦게 내주는 내용은 읽는 동안 번호가 오르므로 다 읽은 뒤에 잰다
        })) return null;
        s.Unkept = (any && s._items.Count == 0) || contentsLost || (files > 1 && s._items.Any(i => Name(i.Format) == "FileContents")); // 내용은 한 파일 것만 읽힌다
        return s;
    }

    /// <summary>Opened 가 false 면 다른 프로그램이 쥐고 있어 열지 못한 것이다</summary>
    public static (bool Opened, string? Text) ReadText(IntPtr owner)
    {
        string? text = null;
        bool opened = Open(owner, () =>
        {
            if (Bytes(Native.CF_UNICODETEXT) is not { } data) return;
            text = MemoryMarshal.Cast<byte, char>(data).ToString();
            int end = text.IndexOf('\0');
            if (end >= 0) text = text[..end];
        });
        return (opened, string.IsNullOrEmpty(text) ? null : text);
    }

    /// <summary>보관한 것을 모두 되돌렸으면 true</summary>
    public bool Restore(IntPtr owner)
    {
        bool ok = false;
        Open(owner, () => ok = Native.EmptyClipboard() && _items.Count(i => Put(i.Format, i.Data)) == _items.Count);
        if (ok) Sequence = Native.GetClipboardSequenceNumber();
        return ok;
    }
}

/// <summary>게임이 템을 복사하는 동안 사용자의 클립보드를 맡아 두었다가 돌려준다.
/// 클립보드 일은 모두 따로 둔 스레드에서 한다: 다른 프로그램이 클립보드를 쥐고 있거나 내용을 늦게 내줘도 앱 화면이 멈추지 않게.</summary>
internal sealed class ClipboardKeeper : IDisposable
{
    /// <summary>보관을 기다리는 시간, 게임이 늦게 복사하는 것을 지켜보는 시간, 되돌리기를 다시 해 보는 시간(초)</summary>
    private const double TakeSeconds = 1.5, LateSeconds = 3, RestoreSeconds = 8;

    private readonly Dispatcher _thread;
    private IntPtr _owner;
    /// <summary>맡아 두고 아직 돌려주지 못한 것</summary>
    private ClipboardSnapshot? _owed;
    private Task<ClipboardSnapshot?>? _taking;
    /// <summary>보낸 복사 키 가운데 아직 게임이 답하지 않은 수</summary>
    private int _expected;
    /// <summary>복사 키를 보내기 직전의 클립보드 번호</summary>
    private uint _before;
    /// <summary>게임의 늦은 복사를 지켜보는 끝</summary>
    private DateTime _late;
    /// <summary>새 복사가 시작되면 올려서, 뒤에서 하던 되돌리기·지켜보기를 그만두게 한다</summary>
    private int _turn;

    /// <summary>사용자의 클립보드를 맡아 두고 아직 돌려주지 않았는지</summary>
    public bool Holding => _owed != null;

    /// <summary>되돌리지 못하고 포기했을 때(까닭 문구)</summary>
    public event Action<string>? Lost;

    public ClipboardKeeper()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            using var window = new HwndSource(new HwndSourceParameters("PoE2PriceCheck.Clipboard") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 });
            _owner = window.Handle;
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "클립보드" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _thread = ready.Task.Result;
    }

    /// <summary>아직 돌려주지 못한 것이 있으면 돌려주고 끝낸다(게임의 늦은 복사도 지켜본다). 앱이 꺼지는 때라 모두 합쳐 3초까지만</summary>
    public void Dispose()
    {
        _turn++;
        try { if (_owed is { } owed) _thread.Invoke(() => GiveBackNow(owed), DispatcherPriority.Normal, CancellationToken.None, TimeSpan.FromSeconds(LateSeconds)); }
        catch (TimeoutException) { } // 다른 프로그램이 내용을 늦게 내줘 이 스레드가 묶여 있다. 끄는 일을 막지 않는다
        _owed = null;
        _thread.BeginInvokeShutdown(DispatcherPriority.Send); // 묶여 있을 수 있어 끝나기를 기다리지 않는다
    }

    private void GiveBackNow(ClipboardSnapshot owed)
    {
        for (var limit = DateTime.UtcNow.AddSeconds(LateSeconds); DateTime.UtcNow < limit; Thread.Sleep(50))
        {
            if (Now != owed.Sequence)
            {
                var (opened, text) = ClipboardSnapshot.ReadText(_owner);
                if (opened && !IsItem(text)) return; // 사용자가 새로 복사했다
                if (!opened || !owed.Restore(_owner)) continue;
                _expected--;
            }
            if (_expected <= 0 || DateTime.UtcNow >= _late) return;
        }
    }

    private Task<T> On<T>(Func<IntPtr, T> work) => _thread.InvokeAsync(() => work(_owner)).Task;
    private static uint Now => Native.GetClipboardSequenceNumber();
    private static bool IsItem(string? text) => text != null && ClientStrings.Detect(text) != null;

    /// <summary>클립보드의 글자(다른 프로그램이 쥐고 있으면 잠깐 다시 해 본다)</summary>
    public async Task<(bool Opened, string? Text)> ReadText()
    {
        for (int i = 0; ; i++)
        {
            var r = await On(ClipboardSnapshot.ReadText);
            if (r.Opened || i == 5) return r;
            await Task.Delay(30);
        }
    }

    /// <summary>사용자의 클립보드를 맡는다. 제때 맡지 못했으면 false(이때는 복사 키를 보내면 안 된다)</summary>
    public async Task<bool> Take()
    {
        int turn = ++_turn;
        // 앞의 복사에서 아직 못 돌려준 것이 있으면 그것이 사용자의 원래 내용이다
        if (_owed != null)
        {
            if (Now == _owed.Sequence) return true;
            var (opened, text) = await ReadText();
            if (!opened) { _ = GiveBack(turn, counted: true); return false; } // 하던 되돌리기를 이어 간다
            if (IsItem(text)) return true;
            _owed = null; // 그사이 사용자가 새로 복사했다
        }
        var limit = Task.Delay(TimeSpan.FromSeconds(TakeSeconds));
        while (true)
        {
            // 늦게 내주는 프로그램 때문에 앞의 보관이 아직 끝나지 않았으면 겹쳐 부르지 않고 그것을 기다린다
            var taking = _taking ??= TakeRetrying();
            if (await Task.WhenAny(taking, limit) == limit) { _ = DropLater(taking); return false; }
            _taking = null;
            if (await taking is not { } s) return false;
            if (Now == s.Sequence) { _owed = s; return true; }
            // 보관한 뒤 내용이 바뀌었다(앞에서 기다리다 만 것이면 흔하다): 새로 맡는다
        }
    }

    /// <summary>기다리다 만 보관은 끝난 뒤 5초 안에 다시 누르면 쓰고, 아니면 버린다(사용자가 복사한 내용을 오래 들고 있지 않게)</summary>
    private async Task DropLater(Task<ClipboardSnapshot?> taking)
    {
        await taking;
        await Task.Delay(5000);
        if (_taking == taking) _taking = null;
    }

    private async Task<ClipboardSnapshot?> TakeRetrying()
    {
        for (int i = 0; i < 10; i++)
        {
            if (await On(ClipboardSnapshot.Take) is { } s) return s;
            await Task.Delay(30);
        }
        return null;
    }

    /// <summary>복사 키를 보내기 바로 앞에서 부른다</summary>
    public void Expect() => (_before, _expected, _late) = (Now, _expected + 1, DateTime.UtcNow.AddSeconds(LateSeconds));

    /// <summary>복사 키를 보낸 뒤 최대 0.6초 동안 게임이 복사한 글자를 기다린다. 어느 쪽이든 맡아 둔 것은 뒤에서 돌려준다</summary>
    public async Task<string?> WaitForCopy()
    {
        string? text = null;
        for (int i = 0; i < 20 && text == null; i++) // 30ms × 20
        {
            await Task.Delay(30);
            if (Now != _before) text = (await On(ClipboardSnapshot.ReadText)).Text;
        }
        if (text != null) _expected--;
        GiveBack(text != null);
        return text;
    }

    /// <summary>맡아 둔 것을 뒤에서 돌려준다</summary>
    /// <param name="copied">지금 클립보드에 있는 템 글자를 이미 받아 썼는지</param>
    public void GiveBack(bool copied) => _ = GiveBack(++_turn, copied);

    /// <summary>게임이 아직 답하지 않은 복사 키가 있으면 늦게 올 수 있어 3초 동안 지켜본다.
    /// 사용자가 그사이 다른 것을 복사했으면(템 글자가 아님) 그것을 건드리지 않는다.</summary>
    /// <remarks>simplified: 이 3초 안에 사용자가 게임에서 직접 템을 복사하면 늦은 복사와 구분하지 못해 원래 것으로 되돌린다(README 에 적음).
    /// 구분하려면 사용자가 누르는 키를 더 오래 기록해야 하는데, 지금은 복사 키를 보내는 0.1초 안팎만 기록한다.
    /// 게임이 이보다 늦게 복사하면 되돌리지 못한다. 더 오래 지켜보면 그만큼 사용자가 직접 복사한 템을 더 자주 지우게 되어 늘리지 않는다.</remarks>
    private async Task GiveBack(int turn, bool counted)
    {
        _late = DateTime.UtcNow.AddSeconds(LateSeconds);
        DateTime? giveUp = null;
        while (_owed is { } owed)
        {
            bool mine = Now == owed.Sequence; // 클립보드에 사용자 것이 그대로 있다
            if (mine && (_expected == 0 || DateTime.UtcNow >= _late)) break;
            if (!mine)
            {
                giveUp ??= DateTime.UtcNow.AddSeconds(RestoreSeconds);
                var (opened, text) = await On(ClipboardSnapshot.ReadText);
                if (turn != _turn) return;
                if (opened && !IsItem(text)) break;
                if (opened && !counted) (counted, _expected) = (true, Math.Max(0, _expected - 1));
                bool restored = opened && await On(owed.Restore);
                if (turn != _turn) return;
                if (restored)
                {
                    if (owed.Unkept) Lost?.Invoke("복사해 둔 것은 되돌릴 수 없는 종류였어요(메일 첨부 등)\n필요하면 다시 복사해 주세요");
                    if (_expected == 0) break;
                    (counted, giveUp) = (false, null);
                }
                else if (DateTime.UtcNow >= giveUp)
                {
                    Lost?.Invoke("복사해 둔 내용을 되돌리지 못했어요 — 다른 프로그램이 클립보드를 쥐고 있어요\n필요하면 다시 복사해 주세요");
                    break;
                }
            }
            await Task.Delay(50);
            if (turn != _turn) return;
        }
        (_owed, _expected) = (null, 0);
    }
}
