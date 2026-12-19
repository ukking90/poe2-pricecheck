namespace PoE2PriceCheck;

/// <summary>게임에 복사 키를 한 번 보내고 클립보드에서 템 텍스트를 읽은 뒤, 클립보드를 원래대로 돌려놓는다.
/// 단축키 한 번 = 게임 동작 하나(복사). 게임 파일·메모리·패킷은 건드리지 않고, 실패해도 키를 다시 보내지 않는다.</summary>
internal sealed class ItemCopier(HotKeyCenter keys) : IDisposable
{
    public enum Failure
    {
        NothingCopied, GameIsElevated, ClipboardBusy,
        /// <summary>단축키를 누른 뒤 다른 창으로 넘어갔다. 복사 키를 보내지 않았다</summary>
        WindowChanged,
    }

    public sealed class CopyException(Failure reason) : Exception(reason.ToString())
    {
        public Failure Reason { get; } = reason;
    }

    public ClipboardKeeper Clipboard { get; } = new();
    public void Dispose() => Clipboard.Dispose();
    /// <summary>지금 보내고 있는 복사 키</summary>
    private CopyKeys? _sending;

    /// <summary>앱이 꺼질 때: 복사 키를 누르고 있었으면 떼고, 사용자가 쥔 상태로 돌려놓는다. 이 뒤로는 새로 보내지 않는다(keys.Stop 뒤에 부른다)</summary>
    public void FinishKeys() => _sending?.Finish();

    public async Task<string> Copy(HotKeyPress press, bool advanced)
    {
        if (!await Clipboard.Take()) throw new CopyException(Failure.ClipboardBusy);
        using (keys.Swallow(press.Key))
        {
            // 클립보드를 맡는 동안 다른 창으로 넘어갔으면 보내지 않는다. 확인과 보내기 사이에는 기다림이 없어야 한다
            if (!keys.StillThere(press))
            {
                Clipboard.GiveBack(copied: false);
                throw new CopyException(Failure.WindowChanged);
            }
            Clipboard.Expect();
            using (_sending = new CopyKeys(keys.Window))
            {
                try { await _sending.Send(advanced); }
                finally { _sending = null; }
            }
        }
        return await Clipboard.WaitForCopy() ?? throw new CopyException(GameWindow.BlocksOurKeys() ? Failure.GameIsElevated : Failure.NothingCopied);
    }
}
