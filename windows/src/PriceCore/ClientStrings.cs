using System.Text.RegularExpressions;

namespace PriceCore;

/// <summary>게임 클라이언트 언어. 템 텍스트 첫 줄로 알아낸다.</summary>
public enum Lang { Ko, En }

public static class LangInfo
{
    /// <summary>언어별 거래소 주소. 카카오(한국) 클라이언트는 카카오 거래소를 쓴다.</summary>
    public static string DefaultTradeHost(this Lang lang) => lang == Lang.Ko ? "poe.kakaogames.com" : "www.pathofexile.com";
    public static string Code(this Lang lang) => lang == Lang.Ko ? "ko" : "en";
}

/// <summary>템 텍스트에 나오는 고정 문구(맥 앱 ClientStrings.swift 와 같음, 원래 출처는 EE2 client_strings.js).</summary>
public sealed class ClientStrings
{
    public required string ItemClass, Rarity;
    public required string RarityNormal, RarityMagic, RarityRare, RarityUnique, RarityGem, RarityCurrency, RarityDivCard, RarityQuest;
    public required string ItemLevel, GemLevel, StackSize, Quality, Requires;
    public required string Corrupted, DoubleCorrupted, Mirrored, Sanctified, Unmodifiable, UnidentifiedPrefix;
    public required string PhysicalDamage, ElementalDamage, FireDamage, ColdDamage, LightningDamage, CritChance, AttackSpeed;
    public required string Armour, Evasion, EnergyShield, Spirit, WaystoneTier;
    public required string ImplicitModifier, EnchantModifier, CorruptedModifier, CraftedModifier, FracturedModifier, DesecratedModifier;
    public required string UnscalableValue, SuperiorPrefix, TierWord, CannotUseItem, GrantsSkill;
    /// <summary>옵션이 아닌 정보 줄(홈·재장전·호신부 슬롯·메모) — 건너뛴다</summary>
    public required string[] InfoPrefixes;
    /// <summary>플라스크·호신부 아이템 종류(생명력·마나는 사전 분류가 둘 다 Flask 라 종류 줄로 가른다)</summary>
    public required string LifeFlaskClass, ManaFlaskClass, CharmClass;
    /// <summary>플라스크·호신부 속성 줄의 틀. n 회복량, s 초, u 사용당 충전, m 충전 최대치. "(augmented)"는 떼고 맞춘다.
    /// 영어는 실제 복사 형식, 한국어는 poe2db.tw 한국어 쪽에 실린 게임 문구(실제 복사본으로 본 적 없음). "2초마다"는 영어 "every 2 Seconds"에 맞춘 추정이다.</summary>
    public required Regex FlaskRecovery, FlaskDuration, FlaskCharges;
    /// <summary>지금 남은 충전 줄. 쓸 때마다 바뀌므로 같은 템인지 볼 때 뺀다</summary>
    public required string FlaskCurrent;

    public static readonly ClientStrings Ko = new()
    {
        ItemClass = "아이템 종류: ", Rarity = "아이템 희귀도: ",
        RarityNormal = "일반", RarityMagic = "마법", RarityRare = "희귀", RarityUnique = "고유",
        RarityGem = "젬", RarityCurrency = "화폐", RarityDivCard = "점술 카드", RarityQuest = "퀘스트",
        ItemLevel = "아이템 레벨: ", GemLevel = "레벨: ", StackSize = "중첩 개수: ", Quality = "퀄리티: ", Requires = "요구 사항: ",
        Corrupted = "타락", DoubleCorrupted = "두 번 타락", Mirrored = "복제", Sanctified = "축성", Unmodifiable = "속성 부여 불가",
        UnidentifiedPrefix = "미확인",
        PhysicalDamage = "물리 피해: ", ElementalDamage = "원소 피해: ", FireDamage = "화염 피해: ",
        ColdDamage = "냉기 피해: ", LightningDamage = "번개 피해: ",
        CritChance = "치명타 명중 확률: ", AttackSpeed = "초당 공격 횟수: ",
        Armour = "방어도: ", Evasion = "회피: ", EnergyShield = "에너지 보호막: ", Spirit = "정신력: ", WaystoneTier = "경로석 등급: ",
        ImplicitModifier = "고정 속성 부여", EnchantModifier = "향상", CorruptedModifier = "타락 향상", CraftedModifier = "제작된",
        FracturedModifier = "분열된", DesecratedModifier = "훼손된",
        UnscalableValue = " — 변경이 불가능한 값", SuperiorPrefix = "상급 ", TierWord = "등급",
        CannotUseItem = "아이템 착용 불가. 아이템 효과 미적용", GrantsSkill = "스킬 부여: ",
        InfoPrefixes = ["홈: ", "재장전 시간: ", "호신부 슬롯: ", "메모: ", "지도 등급: "],
        LifeFlaskClass = "생명력 플라스크", ManaFlaskClass = "마나 플라스크", CharmClass = "호신부",
        FlaskRecovery = Form(@"^(?<s>[0-9.,]+)초(?<every>마다| 동안) (?<n>[0-9.,]+) (?<kind>생명력|마나) 회복$"),
        FlaskDuration = Form(@"^(?<s>[0-9.,]+)초 지속$"),
        FlaskCharges = Form(@"^사용 시 충전 (?<m>[0-9.,]+) 중 (?<u>[0-9.,]+) 소모$"),
        FlaskCurrent = "현재 충전량: ",
    };

    public static readonly ClientStrings En = new()
    {
        ItemClass = "Item Class: ", Rarity = "Rarity: ",
        RarityNormal = "Normal", RarityMagic = "Magic", RarityRare = "Rare", RarityUnique = "Unique",
        RarityGem = "Gem", RarityCurrency = "Currency", RarityDivCard = "Divination Card", RarityQuest = "Quest",
        ItemLevel = "Item Level: ", GemLevel = "Level: ", StackSize = "Stack Size: ", Quality = "Quality: ", Requires = "Requires: ",
        Corrupted = "Corrupted", DoubleCorrupted = "Twice Corrupted", Mirrored = "Mirrored", Sanctified = "Sanctified",
        Unmodifiable = "Unmodifiable", UnidentifiedPrefix = "Unidentified",
        PhysicalDamage = "Physical Damage: ", ElementalDamage = "Elemental Damage: ", FireDamage = "Fire Damage: ",
        ColdDamage = "Cold Damage: ", LightningDamage = "Lightning Damage: ",
        CritChance = "Critical Hit Chance: ", AttackSpeed = "Attacks per Second: ",
        Armour = "Armour: ", Evasion = "Evasion Rating: ", EnergyShield = "Energy Shield: ", Spirit = "Spirit: ",
        WaystoneTier = "Waystone Tier: ",
        ImplicitModifier = "Implicit Modifier", EnchantModifier = "Enhancement", CorruptedModifier = "Corruption Enhancement",
        CraftedModifier = "Crafted", FracturedModifier = "Fractured", DesecratedModifier = "Desecrated",
        UnscalableValue = " — Unscalable Value", SuperiorPrefix = "Superior ", TierWord = "Tier",
        CannotUseItem = "You cannot use this item. Its stats will be ignored", GrantsSkill = "Grants Skill: ",
        InfoPrefixes = ["Sockets: ", "Reload Time: ", "Charm Slots: ", "Note: ", "Map Tier: "],
        LifeFlaskClass = "Life Flasks", ManaFlaskClass = "Mana Flasks", CharmClass = "Charms",
        FlaskRecovery = Form(@"^Recovers (?<n>[0-9.,]+) (?<kind>Life|Mana) (?<every>over|every) (?<s>[0-9.,]+) Seconds?$"),
        FlaskDuration = Form(@"^Lasts (?<s>[0-9.,]+) Seconds?$"),
        FlaskCharges = Form(@"^Consumes (?<u>[0-9.,]+) of (?<m>[0-9.,]+) Charges on use$"),
        FlaskCurrent = "Currently has ",
    };

    private static Regex Form(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    public static ClientStrings Of(Lang lang) => lang == Lang.Ko ? Ko : En;

    /// <summary>템 텍스트 첫 줄로 언어를 알아낸다. 템 텍스트가 아니면 null.</summary>
    public static Lang? Detect(string text)
    {
        bool Starts(string p) => text.StartsWith(p, StringComparison.Ordinal);
        if (Starts(Ko.ItemClass) || Starts(Ko.Rarity)) return Lang.Ko;
        if (Starts(En.ItemClass) || Starts(En.Rarity)) return Lang.En;
        return null;
    }
}
