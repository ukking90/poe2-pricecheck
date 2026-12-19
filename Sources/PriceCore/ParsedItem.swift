import Foundation

public enum Rarity: String, Sendable {
    case normal, magic, rare, unique, currency, gem, divinationCard, unknown
}

/// 옵션 종류. 거래소 스탯 id 앞부분(explicit.stat_…)과 이름이 같다.
public enum ModType: String, Sendable, CaseIterable {
    case explicit, implicit, rune, enchant, crafted, fractured, desecrated, skill
}

public struct ParsedMod: Sendable, Equatable {
    /// 템에 적힌 줄(범위·표식 뺀 것)
    public let text: String
    public let type: ModType
    /// 스탯 사전 영어 ref. 못 찾았으면 nil
    public let statRef: String?
    /// 거래소 스탯 id. 못 찾았으면 nil
    public let tradeId: String?
    /// 거래소 비교에 쓰는 값(두 숫자면 평균, 감소형이면 음수)
    public let value: Double?
    /// 고급 복사(Ctrl+Alt+C)일 때만: 굴림 범위
    public let rollMin: Double?
    public let rollMax: Double?
    public let tier: Int?
    public let better: Int
    public let isOption: Bool
}

public struct WeaponProps: Sendable, Equatable {
    public var physical: (Double, Double)?
    public var elemental: [(Double, Double)] = []
    public var attacksPerSecond: Double?
    public var critChance: Double?

    public var pdps: Double? {
        guard let p = physical, let aps = attacksPerSecond else { return nil }
        return (p.0 + p.1) / 2 * aps
    }
    public var edps: Double? {
        guard !elemental.isEmpty, let aps = attacksPerSecond else { return nil }
        return elemental.reduce(0) { $0 + ($1.0 + $1.1) / 2 } * aps
    }
    public var dps: Double? {
        let total = (pdps ?? 0) + (edps ?? 0)
        return total > 0 ? total : nil
    }

    public static func == (a: WeaponProps, b: WeaponProps) -> Bool {
        a.pdps == b.pdps && a.edps == b.edps && a.critChance == b.critChance
    }
}

public struct ArmourProps: Sendable, Equatable {
    public var armour: Int?
    public var evasion: Int?
    public var energyShield: Int?
    public var spirit: Int?
    public var isEmpty: Bool { armour == nil && evasion == nil && energyShield == nil && spirit == nil }
}

/// 플라스크·호신부 속성 줄의 값(퀄리티·옵션이 반영된 값). 못 읽은 칸은 nil
public struct FlaskProps: Sendable, Equatable {
    public var life: Double?
    public var mana: Double?
    /// 회복 시간(플라스크) 또는 지속시간(호신부), 초
    public var seconds: Double?
    /// "2초마다 회복"처럼 되풀이하는지(고유 마나 플라스크 라비앙가의 혼백)
    public var repeats = false
    public var chargesUsed: Double?
    public var chargesMax: Double?
    /// 속성 칸의 그 밖의 줄: 호신부가 하는 일(예: "Grants Immunity to Freeze")
    public var effects: [String] = []
    /// 옵션 자리에 있지만 스탯 사전에 없는 줄. 비교에서 말없이 빠지지 않게 원문 그대로 보인다
    public var unreadOptions: [String] = []
    public var amount: Double? { life ?? mana }

    /// 있어야 하는데 값을 못 얻은 속성 줄. 문구가 짐작과 다르면 생긴다(그 줄의 원문은 effects 에 남는다)
    func missingLines(_ item: ParsedItem) -> [String] {
        let charm = GearSlot.of(item)?.isCharm == true
        var out: [String] = []
        if seconds == nil || (!charm && amount == nil) { out.append(charm ? "지속 줄" : "회복 줄") }
        if chargesUsed == nil || chargesMax == nil { out.append("충전 줄") }
        return out
    }
}

public struct ParsedItem: Sendable {
    public let lang: Lang
    public let itemClass: String
    public let rarity: Rarity
    /// 템 이름(고유·희귀 이름, 화폐 이름). 노멀·마법은 바탕 템 이름으로 정리됨
    public let name: String
    /// 바탕 템 이름(클라이언트 언어). 없으면 nil
    public let baseType: String?
    /// 사전에서 찾은 정보(고유템이면 고유템 정보)
    public let info: ItemInfo?
    /// 바탕 템 사전 정보
    public let baseInfo: ItemInfo?
    public var itemLevel: Int?
    public var requiredLevel: Int?
    public var stackSize: Int?
    public var quality: Int?
    public var gemLevel: Int?
    public var waystoneTier: Int?
    public var isCorrupted = false
    public var isUnidentified = false
    public var isMirrored = false
    public var weapon = WeaponProps()
    public var armour = ArmourProps()
    /// 플라스크·호신부일 때만
    public var flask: FlaskProps?
    public var mods: [ParsedMod] = []
    /// 스탯 사전에 없는 줄(맛 글귀 등 포함)
    public var unknownLines: [String] = []
    public var isAdvancedCopy = false
    /// 미감정 고유템일 때: 이 베이스에 붙을 수 있는 고유템들(어느 것인지 모름)
    public var uniqueCandidates: [ItemInfo] = []

    /// 화면에 보일 이름
    public var displayName: String {
        if let b = baseType, b != name, rarity == .rare || rarity == .unique { return "\(name) (\(b))" }
        return name
    }

    public var isEquipment: Bool {
        switch rarity {
        case .normal, .magic, .rare, .unique: return baseInfo?.category != nil || info?.uniqueBase != nil
        default: return false
        }
    }
}
