namespace PriceCore;

/// <summary>템 복사 키 설정. 기본은 고급 복사: 옵션 티어를 알아야 비싼 템을 "버려"로 잘못 보지 않는다(과소평가 방지).
/// 맥 앱의 옛 설정 옮기기(migrated)는 윈도우판에 옛 설정이 없어 두지 않았다.</summary>
public static class CopySetting
{
    public const string Simple = "Ctrl+C";
    public const string Advanced = "Ctrl+Alt+C";
    public const string Default = Advanced;

    /// <summary>복사가 안 됐을 때 문구. 고급 복사면 게임에 Ctrl+Alt+C 가 안 들어갔을 수 있어 복사 키 설정을 알려 준다</summary>
    public static string NothingCopiedMessage(string mode, bool equipped = false)
    {
        var text = $"템을 못 읽었어요 — {(equipped ? "장착한 " : "")}템 위에 마우스를 올리고 다시";
        return mode == Advanced ? text + "\n계속 안 되면: 트레이 아이콘 > 설정 > 템 복사 키를 Ctrl+C 로" : text;
    }
}
