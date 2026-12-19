using System.Text.RegularExpressions;

namespace PriceCore;

/// <summary>Ctrl+C(간단) / Ctrl+Alt+C(고급) 로 복사한 템 텍스트를 읽는다.
/// "--------" 로 나뉜 구역마다 이름판 → 속성(피해·방어) → 요구 사항 → 아이템 레벨 → 옵션 순으로 본다.</summary>
public sealed partial class ItemParser(GameData data)
{
    private const string Separator = "--------";
    // 간단 복사에서 줄 끝에 붙는 옵션 종류 표식(언어와 무관하게 영어로 붙음)
    private static readonly (string, ModType)[] Markers =
    [
        (" (implicit)", ModType.Implicit), (" (enchant)", ModType.Enchant), (" (added rune)", ModType.Rune), (" (rune)", ModType.Rune),
        (" (crafted)", ModType.Crafted), (" (fractured)", ModType.Fractured), (" (desecrated)", ModType.Desecrated),
    ];
    internal static readonly char[] NewLines = ['\n', '\v', '\f', '\r', '\u0085', '\u2028', '\u2029'];

    /// <summary>미가공 젬(스킬·정신력·보조) 사전 분류. 희귀도 줄이 젬이 아니어도(화폐 등) 레벨을 읽는다</summary>
    private const string UncutGemCategory = "UncutSkillGem";

    private static bool Has(string s, string prefix) => s.StartsWith(prefix, StringComparison.Ordinal);

    public ParsedItem Parse(string clipboard)
    {
        if (ClientStrings.Detect(clipboard) is not { } lang) throw PriceError.NotAnItem();
        var s = ClientStrings.Of(lang);
        List<List<string>> sections = [[]];
        foreach (var raw in clipboard.Replace("\u200b", "").Split(NewLines))
        {
            var line = Text.Trim(raw);
            if (line == Separator) sections.Add([]);
            else if (line.Length > 0) sections[^1].Add(line);
        }
        sections.RemoveAll(x => x.Count == 0);
        if (sections.Count == 0) throw PriceError.NotAnItem();

        // "아이템 착용 불가" 줄이 이름판을 둘로 나누는 경우
        if (sections.Count > 1 && sections[0].Count == 3 && sections[0][2] == s.CannotUseItem)
        {
            sections[1].InsertRange(0, sections[0].Take(2).ToList());
            sections.RemoveAt(0);
        }

        // 이름판
        var header = sections[0];
        sections.RemoveAt(0);
        string itemClass = "", rarityText = "";
        if (header.Count > 0 && Has(header[0], s.ItemClass)) { itemClass = header[0][s.ItemClass.Length..]; header.RemoveAt(0); }
        if (header.Count > 0 && Has(header[0], s.Rarity)) { rarityText = header[0][s.Rarity.Length..]; header.RemoveAt(0); }
        if (header.Count == 0) throw PriceError.NotAnItem();
        var name = header[0];
        var baseType = header.Count > 1 ? header[1] : null;

        var rarity =
            rarityText == s.RarityNormal || rarityText == s.RarityQuest ? Rarity.Normal
            : rarityText == s.RarityMagic ? Rarity.Magic
            : rarityText == s.RarityRare ? Rarity.Rare
            : rarityText == s.RarityUnique ? Rarity.Unique
            : rarityText == s.RarityCurrency ? Rarity.Currency
            : rarityText == s.RarityGem ? Rarity.Gem
            : rarityText == s.RarityDivCard ? Rarity.DivinationCard
            : Rarity.Unknown;

        bool unidentified = sections.Any(x => x.Count == 1 && Has(x[0], s.UnidentifiedPrefix));

        // 사전에서 찾기
        ItemInfo? info, baseInfo;
        ItemInfo? First(string n) => data.ItemsNamed(n).FirstOrDefault();
        ItemInfo? FirstItem(string n) => data.ItemsNamed(n).FirstOrDefault(x => x.Ns == ItemInfo.Space.Item);
        switch (rarity)
        {
            case Rarity.Normal:
                if (Has(name, s.SuperiorPrefix) && First(name) == null) name = name[s.SuperiorPrefix.Length..];
                info = baseInfo = First(name);
                baseType = name;
                break;
            case Rarity.Magic:
                info = baseInfo = data.BaseTypeInMagicName(name);
                baseType = baseInfo?.Name;
                break;
            case Rarity.Rare:
                baseInfo = baseType == null ? null : First(baseType);
                if (baseInfo == null && unidentified) { baseInfo = First(name); baseType = name; }
                info = baseInfo;
                break;
            case Rarity.Unique:
                if (unidentified || baseType == null)
                {
                    info = baseInfo = FirstItem(name);
                    baseType = name;
                }
                else
                {
                    baseInfo = FirstItem(baseType);
                    var candidates = data.ItemsNamed(name).Where(x => x.Ns == ItemInfo.Space.Unique).ToList();
                    info = candidates.FirstOrDefault(x => x.UniqueBase == baseInfo?.Ref) ?? candidates.FirstOrDefault();
                }
                break;
            default:
                info = First(name) ?? (baseType == null ? null : First(baseType));
                // 미가공 젬은 레벨별 항목("Uncut Skill Gem (Level 20)")이 따로 있다: poe.ninja 이름·거래소 교환 태그가 레벨별이라
                // 레벨 없는 항목으로 찾으면 레벨이 빠진 값(낮은 레벨 시세)이 나온다
                if (info?.Category == UncutGemCategory && LevelLine(sections, s) is { } lv
                    && data.ItemsRef($"{info.Ref} (Level {lv})").FirstOrDefault() is { } leveled) info = leveled;
                baseInfo = info;
                break;
        }

        var item = new ParsedItem
        {
            Lang = lang, ItemClass = itemClass, Rarity = rarity, Name = name, BaseType = baseType, Info = info, BaseInfo = baseInfo,
            IsUnidentified = unidentified,
        };
        if (rarity == Rarity.Unique && unidentified && baseInfo != null) item.UniqueCandidates = data.UniquesOnBase(baseInfo.Ref);

        var matcher = new StatMatcher(data);
        bool hasMods = rarity is Rarity.Normal or Rarity.Magic or Rarity.Rare or Rarity.Unique;
        foreach (var section in sections)
        {
            bool small = ParseSmallSection(section, s, item);
            bool props = ParseProperties(section, s, item);
            bool flask = ParseFlask(section, s, item);
            if (!small && !props && !flask && hasMods) ParseMods(section, s, matcher, item);
        }
        return item;
    }

    /// <summary>"레벨: 20" / "Level: 20" 줄(젬 레벨)</summary>
    private static int? LevelLine(List<List<string>> sections, ClientStrings s) =>
        sections.SelectMany(x => x).FirstOrDefault(l => Has(l, s.GemLevel)) is { } line ? FirstInt(line[s.GemLevel.Length..]) : null;

    // 작은 구역(레벨·타락 등)

    private static bool ParseSmallSection(List<string> section, ClientStrings s, ParsedItem item)
    {
        bool used = false;
        foreach (var line in section)
        {
            if (Has(line, s.ItemLevel)) { item.ItemLevel = Int(line[s.ItemLevel.Length..]); used = true; }
            // "요구 사항: 레벨 45, 힘 100" / "Requires: Level 51, 103 (augmented) Dex"
            else if (Has(line, s.Requires)) { item.RequiredLevel = FirstInt(line[s.Requires.Length..]); used = true; }
            else if (Has(line, s.StackSize))
            {
                item.StackSize = Int(line[s.StackSize.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "");
                used = true;
            }
            else if (Has(line, s.WaystoneTier)) { item.WaystoneTier = Int(line[s.WaystoneTier.Length..]); used = true; }
            else if ((item.Rarity == Rarity.Gem || item.Info?.Category == UncutGemCategory) && Has(line, s.GemLevel))
            {
                item.GemLevel = FirstInt(line[s.GemLevel.Length..]);
                used = true;
            }
            else if (Has(line, s.Quality)) { item.Quality = FirstInt(line[s.Quality.Length..]); used = true; }
            else if (s.InfoPrefixes.Any(p => Has(line, p))) used = true;
        }
        if (section.Count == 1)
        {
            var l = section[0];
            if (l == s.Corrupted || l == s.DoubleCorrupted || l == s.Unmodifiable) { item.IsCorrupted = true; return true; }
            if (l == s.Mirrored) { item.IsMirrored = true; return true; }
            if (l == s.Sanctified || Has(l, s.UnidentifiedPrefix)) return true;
        }
        return used;
    }

    // 무기·방어구 속성

    private static bool ParseProperties(List<string> section, ClientStrings s, ParsedItem item)
    {
        bool used = false;
        foreach (var line in section)
        {
            bool hit = true;
            if (Has(line, s.PhysicalDamage)) item.Weapon.Physical = Range(line[s.PhysicalDamage.Length..]);
            else if (Has(line, s.ElementalDamage))
            {
                foreach (var part in line[s.ElementalDamage.Length..].Split(", ")) if (Range(part) is { } r) item.Weapon.Elemental.Add(r);
            }
            else if (new[] { s.FireDamage, s.ColdDamage, s.LightningDamage }.FirstOrDefault(p => Has(line, p)) is { } prefix)
            {
                if (Range(line[prefix.Length..]) is { } r) item.Weapon.Elemental.Add(r);
            }
            else if (Has(line, s.AttackSpeed)) item.Weapon.AttacksPerSecond = Text.Double(DigitsOnly(line[s.AttackSpeed.Length..]));
            else if (Has(line, s.CritChance)) item.Weapon.CritChance = Text.Double(DigitsOnly(line[s.CritChance.Length..]));
            else if (Has(line, s.Armour)) item.Armour.Armour = Int(line[s.Armour.Length..]);
            else if (Has(line, s.Evasion)) item.Armour.Evasion = Int(line[s.Evasion.Length..]);
            else if (Has(line, s.EnergyShield)) item.Armour.EnergyShield = Int(line[s.EnergyShield.Length..]);
            else if (Has(line, s.Spirit)) item.Armour.Spirit = Int(line[s.Spirit.Length..]);
            else hit = false;
            used |= hit;
        }
        return used;
    }

    // 플라스크·호신부 속성

    /// <summary>회복·지속·충전 줄이 있는 구역. 같은 구역의 모르는 줄은 호신부가 하는 일이다:
    /// "+25% to Cold Resistance" 같은 줄을 옵션으로 읽으면 늘 받는 저항처럼 세므로 따로 둔다.</summary>
    private static bool ParseFlask(List<string> section, ClientStrings s, ParsedItem item)
    {
        if (GearSlots.Of(item)?.IsFlaskOrCharm() != true) return false;
        var f = new FlaskProps();
        bool found = false;
        foreach (var raw in section)
        {
            var line = raw.Replace(" (augmented)", "");
            bool hit = true;
            if (s.FlaskRecovery.Match(line) is { Success: true } r)
            {
                var amount = Decimal(r.Groups["n"].Value);
                if (r.Groups["kind"].Value is "생명력" or "Life") f.Life = amount; else f.Mana = amount;
                (f.Seconds, f.Repeats) = (Decimal(r.Groups["s"].Value), r.Groups["every"].Value is "마다" or "every");
            }
            else if (s.FlaskDuration.Match(line) is { Success: true } d) f.Seconds = Decimal(d.Groups["s"].Value);
            else if (s.FlaskCharges.Match(line) is { Success: true } c) (f.ChargesUsed, f.ChargesMax) = (Decimal(c.Groups["u"].Value), Decimal(c.Groups["m"].Value));
            else
            {
                hit = false;
                if (!Has(line, s.FlaskCurrent) && !Has(line, s.Quality)) f.Effects.Add(line);
            }
            found |= hit;
        }
        if (found) item.Flask = f;
        return found;
    }

    // 옵션

    private void ParseMods(List<string> section, ClientStrings s, StatMatcher matcher, ParsedItem item)
    {
        // 고급 복사: "{ 접두어 속성 부여 "이름" (등급: 1) — 태그 }" 다음 줄들이 그 옵션
        var group = (Type: ModType.Explicit, Tier: (int?)null);
        List<(string Text, ModType Type, int? Tier)> lines = [];
        bool hasHeader = false;
        int modsBefore = item.Mods.Count;
        List<string> missed = [];
        foreach (var raw in section)
        {
            if (raw.StartsWith('{') && raw.EndsWith('}'))
            {
                item.IsAdvancedCopy = hasHeader = true;
                group = ModHeader(raw, s);
                continue;
            }
            if (raw.StartsWith('(') && raw.EndsWith(')')) continue; // 설명 글(리마인더)
            if (Has(raw, s.GrantsSkill)) continue;
            var line = raw;
            var type = group.Type;
            foreach (var (marker, t) in Markers)
            {
                if (!line.EndsWith(marker, StringComparison.Ordinal)) continue;
                (line, type) = (line[..^marker.Length], t);
                break;
            }
            if (line.EndsWith(s.UnscalableValue, StringComparison.Ordinal)) line = line[..^s.UnscalableValue.Length];
            lines.Add((line, type, group.Tier));
        }

        for (int i = 0; i < lines.Count; i++)
        {
            var (line, type, tier) = lines[i];
            if (matcher.Find(line, type) is { } m) item.Mods.Add(MakeMod(line, type, tier, m));
            // 두 줄짜리 옵션
            else if (i + 1 < lines.Count && matcher.Find(line + "\n" + lines[i + 1].Text, type) is { } two)
            {
                item.Mods.Add(MakeMod(line + " / " + lines[i + 1].Text, type, tier, two));
                i++;
            }
            else
            {
                item.UnknownLines.Add(line);
                if (type != ModType.Implicit) missed.Add(line);
            }
        }
        // 머리줄({ 접두어 … })이 있거나 다른 줄이 옵션으로 읽힌 구역이면 못 읽은 줄도 옵션이다(설명·맛 글귀 구역과 가름)
        if (hasHeader || item.Mods.Count > modsBefore) item.Flask?.UnreadOptions.AddRange(missed.Select(WithoutRolls));
    }

    [GeneratedRegex(@"\([+-]?[\d.]+(-[+-]?[\d.]+)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex RollRange();

    /// <summary>고급 복사의 굴림 범위를 뗀다: "37(31-38)% 증가" → "37% 증가"</summary>
    private static string WithoutRolls(string text) => RollRange().Replace(text, "");

    private ParsedMod MakeMod(string text, ModType type, int? tier, StatMatcher.Match m)
    {
        var stat = data.Stat(m.StatIndex);
        return new ParsedMod(WithoutRolls(text), type, stat.Ref, stat.TradeId(type) ?? stat.TradeId(ModType.Explicit),
                             m.Value, m.RollMin, m.RollMax, tier, stat.Better, stat.IsOption);
    }

    private static (ModType Type, int? Tier) ModHeader(string raw, ClientStrings s)
    {
        var head = Text.Trim(raw[1..^1]).Split('\u2014')[0];
        bool Contains(string x) => head.Contains(x, StringComparison.Ordinal);
        var type = Has(head, s.ImplicitModifier) ? ModType.Implicit
            : Has(head, s.CorruptedModifier) || Has(head, s.EnchantModifier) ? ModType.Enchant
            : Contains(s.FracturedModifier) ? ModType.Fractured
            : Contains(s.DesecratedModifier) ? ModType.Desecrated
            : Has(head, s.CraftedModifier) ? ModType.Crafted
            : ModType.Explicit;
        var mark = $"({s.TierWord}: ";
        int at = head.IndexOf(mark, StringComparison.Ordinal);
        return (type, at < 0 ? null : FirstInt(head[(at + mark.Length)..]));
    }

    // 숫자 도우미

    [GeneratedRegex(@"^[0-9]{1,3}(,[0-9]{3})+(\.[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Thousands();

    /// <summary>"1,104" → 1104, "3.60" → 3.6, "3,30"(쉼표를 소수점으로 쓰는 지역 설정) → 3.3</summary>
    internal static double? Decimal(string s) => Text.Double(s.Replace(",", Thousands().IsMatch(s) ? "" : "."));

    private static string DigitsOnly(string s) => string.Concat(s.TakeWhile(c => c != '(').Where(c => char.IsNumber(c) || c == '.'));

    private static int? Int(string s) => Text.Int(DigitsOnly(s));

    /// <summary>처음 나오는 정수("1,043" 은 1043)</summary>
    private static int? FirstInt(string s)
    {
        var digits = "";
        foreach (var ch in s)
        {
            if (char.IsNumber(ch)) digits += ch;
            else if (digits.Length == 0 || ch == ',') continue;
            else break;
        }
        return Text.Int(digits);
    }

    /// <summary>"36-61", "1,043-2,000 (augmented)", "27-36 (fire)" → (lo, hi)</summary>
    private static (double, double)? Range(string s)
    {
        var parts = s.Split('(')[0].Replace(",", "").Split('-', StringSplitOptions.RemoveEmptyEntries).Select(Text.Trim).ToList();
        return parts.Count == 2 && Text.Double(parts[0]) is { } a && Text.Double(parts[1]) is { } b ? (a, b) : null;
    }
}
