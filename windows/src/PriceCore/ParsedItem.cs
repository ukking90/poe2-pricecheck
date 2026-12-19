namespace PriceCore;

public enum Rarity { Normal, Magic, Rare, Unique, Currency, Gem, DivinationCard, Unknown }

/// <summary>옵션 종류. 거래소 스탯 id 앞부분(explicit.stat_…)과 이름이 같다(<see cref="ModTypes.Id"/>).</summary>
public enum ModType { Explicit, Implicit, Rune, Enchant, Crafted, Fractured, Desecrated, Skill }

public static class ModTypes
{
    public static string Id(this ModType t) => t.ToString().ToLowerInvariant();
    public static ModType? Parse(string id) =>
        Enum.GetValues<ModType>().Where(t => t.Id() == id).Select(t => (ModType?)t).FirstOrDefault();
}

/// <param name="Text">템에 적힌 줄(범위·표식 뺀 것)</param>
/// <param name="StatRef">스탯 사전 영어 ref. 못 찾았으면 null</param>
/// <param name="TradeId">거래소 스탯 id. 못 찾았으면 null</param>
/// <param name="Value">거래소 비교에 쓰는 값(두 숫자면 평균, 감소형이면 음수)</param>
/// <param name="RollMin">고급 복사(Ctrl+Alt+C)일 때만: 굴림 범위</param>
public sealed record ParsedMod(string Text, ModType Type, string? StatRef, string? TradeId, double? Value,
                               double? RollMin, double? RollMax, int? Tier, int Better, bool IsOption);

public sealed class WeaponProps
{
    public (double Lo, double Hi)? Physical;
    public List<(double Lo, double Hi)> Elemental = [];
    public double? AttacksPerSecond, CritChance;

    public double? Pdps => Physical is { } p && AttacksPerSecond is { } aps ? (p.Lo + p.Hi) / 2 * aps : null;
    public double? Edps => Elemental.Count > 0 && AttacksPerSecond is { } aps
        ? Elemental.Aggregate(0.0, (s, e) => s + (e.Lo + e.Hi) / 2) * aps : null;
    public double? Dps => (Pdps ?? 0) + (Edps ?? 0) is var total && total > 0 ? total : null;
}

public sealed class ArmourProps
{
    public int? Armour, Evasion, EnergyShield, Spirit;
}

/// <summary>플라스크·호신부 속성 줄의 값(퀄리티·옵션이 반영된 값). 못 읽은 칸은 null</summary>
public sealed class FlaskProps
{
    public double? Life, Mana;
    /// <summary>회복 시간(플라스크) 또는 지속시간(호신부), 초</summary>
    public double? Seconds;
    /// <summary>"2초마다 회복"처럼 되풀이하는지(고유 마나 플라스크 라비앙가의 혼백)</summary>
    public bool Repeats;
    public double? ChargesUsed, ChargesMax;
    /// <summary>속성 칸의 그 밖의 줄: 호신부가 하는 일(예: "Grants Immunity to Freeze")</summary>
    public List<string> Effects = [];
    /// <summary>옵션 자리에 있지만 스탯 사전에 없는 줄. 비교에서 말없이 빠지지 않게 원문 그대로 보인다</summary>
    public List<string> UnreadOptions = [];
    public double? Amount => Life ?? Mana;

    /// <summary>있어야 하는데 값을 못 얻은 속성 줄. 문구가 짐작과 다르면 생긴다(그 줄의 원문은 Effects 에 남는다)</summary>
    internal List<string> MissingLines(ParsedItem item)
    {
        bool charm = GearSlots.Of(item)?.IsCharm() == true;
        List<string> lines = [];
        if (Seconds == null || (!charm && Amount == null)) lines.Add(charm ? "지속 줄" : "회복 줄");
        if (ChargesUsed == null || ChargesMax == null) lines.Add("충전 줄");
        return lines;
    }
}

public sealed class ParsedItem
{
    public required Lang Lang { get; init; }
    public string ItemClass { get; init; } = "";
    public Rarity Rarity { get; init; }
    /// <summary>템 이름(고유·희귀 이름, 화폐 이름). 노멀·마법은 바탕 템 이름으로 정리됨</summary>
    public required string Name { get; init; }
    /// <summary>바탕 템 이름(클라이언트 언어). 없으면 null</summary>
    public string? BaseType { get; init; }
    /// <summary>사전에서 찾은 정보(고유템이면 고유템 정보)</summary>
    public ItemInfo? Info { get; init; }
    /// <summary>바탕 템 사전 정보</summary>
    public ItemInfo? BaseInfo { get; init; }
    public int? ItemLevel, RequiredLevel, StackSize, Quality, GemLevel, WaystoneTier;
    public bool IsCorrupted, IsUnidentified, IsMirrored;
    public WeaponProps Weapon = new();
    public ArmourProps Armour = new();
    /// <summary>플라스크·호신부일 때만</summary>
    public FlaskProps? Flask;
    public List<ParsedMod> Mods = [];
    /// <summary>스탯 사전에 없는 줄(맛 글귀 등 포함)</summary>
    public List<string> UnknownLines = [];
    public bool IsAdvancedCopy;
    /// <summary>미감정 고유템일 때: 이 베이스에 붙을 수 있는 고유템들(어느 것인지 모름)</summary>
    public List<ItemInfo> UniqueCandidates = [];

    /// <summary>화면에 보일 이름</summary>
    public string DisplayName =>
        BaseType is { } b && b != Name && (Rarity is Rarity.Rare or Rarity.Unique) ? $"{Name} ({b})" : Name;
}
