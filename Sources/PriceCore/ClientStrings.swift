import Foundation

/// 게임 클라이언트 언어. 템 텍스트 첫 줄로 알아낸다.
public enum Lang: String, CaseIterable, Sendable {
    case ko, en

    /// 언어별 거래소 주소. 카카오(한국) 클라이언트는 카카오 거래소를 쓴다.
    /// 출처: EE2 renderer/src/web/Config.ts poeWebApi()
    public var defaultTradeHost: String {
        switch self {
        case .ko: return "poe.kakaogames.com"
        case .en: return "www.pathofexile.com"
        }
    }
}

/// 템 텍스트에 나오는 고정 문구. EE2 renderer/public/data/{ko,en}/client_strings.js 에서 필요한 것만 옮김.
public struct ClientStrings: Sendable {
    public let itemClass: String
    public let rarity: String
    public let rarityNormal, rarityMagic, rarityRare, rarityUnique, rarityGem, rarityCurrency, rarityDivCard, rarityQuest: String
    public let itemLevel: String
    public let gemLevel: String
    public let stackSize: String
    public let quality: String
    public let requires: String
    public let corrupted, doubleCorrupted, mirrored, sanctified, unmodifiable: String
    public let unidentifiedPrefix: String
    public let physicalDamage, elementalDamage, fireDamage, coldDamage, lightningDamage: String
    public let critChance, attackSpeed: String
    public let armour, evasion, energyShield, spirit: String
    public let waystoneTier: String
    public let prefixModifier, suffixModifier, implicitModifier, uniqueModifier: String
    public let enchantModifier, corruptedModifier, craftedModifier, fracturedModifier, desecratedModifier: String
    public let unscalableValue: String
    public let superiorPrefix: String
    public let tierWord: String
    public let cannotUseItem: String
    public let grantsSkill: String
    /// 옵션이 아닌 정보 줄(홈·재장전·호신부 슬롯·메모) — 건너뛴다
    public let infoPrefixes: [String]
    /// 플라스크·호신부 아이템 종류(생명력·마나는 사전 분류가 둘 다 Flask 라 종류 줄로 가른다)
    public let lifeFlaskClass, manaFlaskClass, charmClass: String
    /// 플라스크·호신부 속성 줄의 틀(정규식). n 회복량, s 초, u 사용당 충전, m 충전 최대치. "(augmented)"는 떼고 맞춘다.
    /// 출처: 영어는 실제 복사 형식, 한국어는 poe2db.tw 한국어 쪽에 실린 게임 문구(실제 복사본으로 본 적 없음).
    ///       "2초마다"는 영어 "every 2 Seconds"에 맞춘 추정이다.
    public let flaskRecovery, flaskDuration, flaskCharges: String
    /// 지금 남은 충전 줄. 쓸 때마다 바뀌므로 같은 템인지 볼 때 뺀다
    public let flaskCurrent: String

    public static let ko = ClientStrings(
        itemClass: "아이템 종류: ",
        rarity: "아이템 희귀도: ",
        rarityNormal: "일반", rarityMagic: "마법", rarityRare: "희귀", rarityUnique: "고유",
        rarityGem: "젬", rarityCurrency: "화폐", rarityDivCard: "점술 카드", rarityQuest: "퀘스트",
        itemLevel: "아이템 레벨: ",
        gemLevel: "레벨: ",
        stackSize: "중첩 개수: ",
        quality: "퀄리티: ",
        requires: "요구 사항: ",
        corrupted: "타락", doubleCorrupted: "두 번 타락", mirrored: "복제", sanctified: "축성", unmodifiable: "속성 부여 불가",
        unidentifiedPrefix: "미확인",
        physicalDamage: "물리 피해: ", elementalDamage: "원소 피해: ", fireDamage: "화염 피해: ",
        coldDamage: "냉기 피해: ", lightningDamage: "번개 피해: ",
        critChance: "치명타 명중 확률: ", attackSpeed: "초당 공격 횟수: ",
        armour: "방어도: ", evasion: "회피: ", energyShield: "에너지 보호막: ", spirit: "정신력: ",
        waystoneTier: "경로석 등급: ",
        prefixModifier: "접두어 속성 부여", suffixModifier: "접미어 속성 부여",
        implicitModifier: "고정 속성 부여", uniqueModifier: "고유 속성 부여",
        enchantModifier: "향상", corruptedModifier: "타락 향상", craftedModifier: "제작된",
        fracturedModifier: "분열된", desecratedModifier: "훼손된",
        unscalableValue: " — 변경이 불가능한 값",
        superiorPrefix: "상급 ",
        tierWord: "등급",
        cannotUseItem: "아이템 착용 불가. 아이템 효과 미적용",
        grantsSkill: "스킬 부여: ",
        infoPrefixes: ["홈: ", "재장전 시간: ", "호신부 슬롯: ", "메모: ", "지도 등급: "],
        lifeFlaskClass: "생명력 플라스크", manaFlaskClass: "마나 플라스크", charmClass: "호신부",
        flaskRecovery: #"^(?<s>[\d.,]+)초(?<every>마다| 동안) (?<n>[\d.,]+) (?<kind>생명력|마나) 회복$"#,
        flaskDuration: #"^(?<s>[\d.,]+)초 지속$"#,
        flaskCharges: #"^사용 시 충전 (?<m>[\d.,]+) 중 (?<u>[\d.,]+) 소모$"#,
        flaskCurrent: "현재 충전량: "
    )

    public static let en = ClientStrings(
        itemClass: "Item Class: ",
        rarity: "Rarity: ",
        rarityNormal: "Normal", rarityMagic: "Magic", rarityRare: "Rare", rarityUnique: "Unique",
        rarityGem: "Gem", rarityCurrency: "Currency", rarityDivCard: "Divination Card", rarityQuest: "Quest",
        itemLevel: "Item Level: ",
        gemLevel: "Level: ",
        stackSize: "Stack Size: ",
        quality: "Quality: ",
        requires: "Requires: ",
        corrupted: "Corrupted", doubleCorrupted: "Twice Corrupted", mirrored: "Mirrored", sanctified: "Sanctified", unmodifiable: "Unmodifiable",
        unidentifiedPrefix: "Unidentified",
        physicalDamage: "Physical Damage: ", elementalDamage: "Elemental Damage: ", fireDamage: "Fire Damage: ",
        coldDamage: "Cold Damage: ", lightningDamage: "Lightning Damage: ",
        critChance: "Critical Hit Chance: ", attackSpeed: "Attacks per Second: ",
        armour: "Armour: ", evasion: "Evasion Rating: ", energyShield: "Energy Shield: ", spirit: "Spirit: ",
        waystoneTier: "Waystone Tier: ",
        prefixModifier: "Prefix Modifier", suffixModifier: "Suffix Modifier",
        implicitModifier: "Implicit Modifier", uniqueModifier: "Unique Modifier",
        enchantModifier: "Enhancement", corruptedModifier: "Corruption Enhancement", craftedModifier: "Crafted",
        fracturedModifier: "Fractured", desecratedModifier: "Desecrated",
        unscalableValue: " — Unscalable Value",
        superiorPrefix: "Superior ",
        tierWord: "Tier",
        cannotUseItem: "You cannot use this item. Its stats will be ignored",
        grantsSkill: "Grants Skill: ",
        infoPrefixes: ["Sockets: ", "Reload Time: ", "Charm Slots: ", "Note: ", "Map Tier: "],
        lifeFlaskClass: "Life Flasks", manaFlaskClass: "Mana Flasks", charmClass: "Charms",
        flaskRecovery: #"^Recovers (?<n>[\d.,]+) (?<kind>Life|Mana) (?<every>over|every) (?<s>[\d.,]+) Seconds?$"#,
        flaskDuration: #"^Lasts (?<s>[\d.,]+) Seconds?$"#,
        flaskCharges: #"^Consumes (?<u>[\d.,]+) of (?<m>[\d.,]+) Charges on use$"#,
        flaskCurrent: "Currently has "
    )

    public static func of(_ lang: Lang) -> ClientStrings { lang == .ko ? .ko : .en }

    /// 템 텍스트 첫 줄로 언어를 알아낸다. 템 텍스트가 아니면 nil.
    /// (EE2 main/src/shortcuts/HostClipboard.ts LANGUAGE_DETECTOR 와 같은 방식)
    public static func detect(_ text: String) -> Lang? {
        if text.hasPrefix(ko.itemClass) || text.hasPrefix(ko.rarity) { return .ko }
        if text.hasPrefix(en.itemClass) || text.hasPrefix(en.rarity) { return .en }
        return nil
    }
}
