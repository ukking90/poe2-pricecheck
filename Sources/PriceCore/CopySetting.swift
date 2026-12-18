import Foundation

/// 템 복사 키 설정(앱 설정 값은 "Ctrl+C" / "Ctrl+Alt+C" 글자로 저장된다).
/// 2026-12-15부터 기본은 고급 복사: 옵션 티어를 알아야 비싼 템을 "버려"로 잘못 보지 않는다(과소평가 방지).
public enum CopySetting {
    public static let simple = "Ctrl+C"
    public static let advanced = "Ctrl+Alt+C"
    public static let defaultValue = advanced

    /// 한 번만 하는 옮기기. 옮겨 쓸 값을 돌려준다(nil 이면 그대로 둠).
    /// - 옛 설정 창은 "적용"을 누를 때마다 다른 칸과 함께 복사 키도 저장했다. 그래서 저장된 "Ctrl+C"(옛 기본값)는
    ///   일부러 고른 값인지 가를 수 없다 → 고급 복사로 옮긴다.
    /// - 고급 복사가 저장돼 있거나, 이미 옮긴 뒤(done)라면 그대로 둔다: 옮긴 뒤 사용자가 일반 복사를 고르면 그 값이 유지된다.
    public static func migrated(stored: String?, done: Bool) -> String? {
        guard !done, stored == simple else { return nil }
        return advanced
    }

    /// 복사가 안 됐을 때 문구. 고급 복사면 게임(와인)에 Ctrl+Alt+C 가 안 들어갔을 수 있어 복사 키 설정을 알려 준다
    public static func nothingCopiedMessage(mode: String, equipped: Bool = false) -> String {
        let base = "템을 못 읽었어요 — \(equipped ? "장착한 " : "")템 위에 마우스를 올리고 다시"
        guard mode == advanced else { return base }
        return base + "\n계속 안 되면: 메뉴바 아이콘 > 설정 > 템 복사 키를 Ctrl+C 로"
    }
}
