using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoE2PriceCheck;

/// <summary>설정(%APPDATA%\PoE2PriceCheck\settings.json). 시세와 로그인 쿠키 값은 넣지 않는다.</summary>
public sealed class AppSettings
{
    public HotKey PreviewHotKey { get; set; } = HotKey.Preview;
    public HotKey DetailHotKey { get; set; } = HotKey.Detail;
    public HotKey RememberHotKey { get; set; } = HotKey.Remember;
    /// <summary>게임 창이 앞에 있을 때만 단축키를 쓴다(다른 프로그램의 같은 키를 뺏지 않게)</summary>
    public bool HotKeysOnlyInGame { get; set; } = true;
    /// <summary>"Ctrl+C" / "Ctrl+Alt+C"</summary>
    public string CopyMode { get; set; } = CopySetting.Default;
    public string League { get; set; } = "";
    /// <summary>비우면 템 언어로 자동(한국어 → poe.kakaogames.com)</summary>
    public string TradeHost { get; set; } = "";
    public string Status { get; set; } = "securable";
    public double TrashBelowExalted { get; set; } = 2;
    public double ValuableFromDivine { get; set; } = 1;
    public double PreviewSeconds { get; set; } = 6;
    /// <summary>싼 템 기준(엑잘): 학습 판단으로 이 값 이하면 조회 없이 "버려", 시세가 이 값 이하면 미리보기 캐시를 길게</summary>
    public double CheapExalted { get; set; } = 1;
    public double CheapCacheMinutes { get; set; } = 60;
    /// <summary>내 장비 비교: 사용자가 넣은 캐릭터 창 원소 저항(불/냉/번). 비면 장비 합계만 씀</summary>
    public double[]? ResistShown { get; set; }
    /// <summary>위 값 - 넣을 때 기억한 장비 합계 = 장비 밖 저항(패시브·액트 감소 등)</summary>
    public Dictionary<string, double> ResistOffset { get; set; } = [];
    /// <summary>내 장비: 반지를 3개 끼는지(리추얼리스트 「펼쳐진 손가락」). 끄면 반지는 두 칸</summary>
    public bool ThreeRings { get; set; }

    /// <summary>디바인 노래: 고른 mp3 의 자리(비면 기본 노래)</summary>
    public string DivineSong { get; set; } = "";
    /// <summary>디바인 노래: 직접 고른 게임 사용자 폴더(비면 문서 폴더에서 찾음)</summary>
    public string DivineFolder { get; set; } = "";
    /// <summary>디바인 노래: 게임 폴더마다 앱이 넣은 노래. 뺄 때 쓴다</summary>
    public Dictionary<string, DivineSong.Copied> DivineCopied { get; set; } = [];

    /// <summary>새 버전이 나왔는지 GitHub 에 물어볼지(켤 때와 하루 한 번). 켤 때 있으면 저절로 업데이트한다</summary>
    public bool CheckForUpdates { get; set; } = true;

    [JsonIgnore]
    public PricerConfig PricerConfig => new()
    {
        League = League.Length == 0 ? "Standard" : League, HostOverride = TradeHost.Length == 0 ? null : TradeHost, Status = Status,
        Verdict = new VerdictRule(TrashBelowExalted, ValuableFromDivine), CheapExalted = CheapExalted, CheapCacheMinutes = CheapCacheMinutes,
        ResistOffset = ResistOffset, ThreeRings = ThreeRings,
    };

    // 저장

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>설정 폴더. 시험에서는 바꿔 쓴다</summary>
    public static string Folder { get; internal set; } = UserFolder.Path;
    private static string FilePath => Path.Combine(Folder, "settings.json");
    [JsonIgnore]
    public bool IsFirstRun { get; private init; }

    public static AppSettings Load()
    {
        try
        {
            if (SafeFile.Read(FilePath) is { } data && JsonSerializer.Deserialize<AppSettings>(data, Options) is { } s)
            {
                // 복사 키와 겹치는 단축키는 늘 실패하므로 기본값으로 되돌린다
                if (s.PreviewHotKey.UsesCopyKey) s.PreviewHotKey = HotKey.Preview;
                if (s.DetailHotKey.UsesCopyKey) s.DetailHotKey = HotKey.Detail;
                if (s.RememberHotKey.UsesCopyKey) s.RememberHotKey = HotKey.Remember;
                return s;
            }
        }
        catch (JsonException) { } // 깨진 파일이면 기본값으로 시작
        return new AppSettings { IsFirstRun = true };
    }

    /// <summary>이 앱이 설정 폴더에 남긴 것을 모두 지운다. 폴더는 비었을 때만 지운다(다른 파일이 있으면 건드리지 않음)</summary>
    public static void DeleteAll()
    {
        try
        {
            foreach (var name in new[] { "settings.json", "my-gear.json", "my-gear-flasks.json", "poesessid.dat", "fair-weights.json", "fair-live.json", "fair-live.lock", "trade-wait.json", "update-tried.txt" })
                File.Delete(Path.Combine(Folder, name));
            // 읽지 못해 이름을 바꿔 남겨 둔 장비 파일(MyGear)
            foreach (var kept in Directory.Exists(Folder) ? Directory.GetFiles(Folder, "my-gear*.broken-*.json") : []) File.Delete(kept);
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public bool Save() => SafeFile.Write(FilePath, JsonSerializer.SerializeToUtf8Bytes(this, Options));
}

/// <summary>POESESSID 를 윈도우 DPAPI(지금 사용자만 풀 수 있는 암호화)로 잠가 파일에 둔다. 값은 로그·화면에 다시 보여 주지 않는다.</summary>
internal static class CookieStore
{
    private static string FilePath => Path.Combine(AppSettings.Folder, "poesessid.dat");
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("PoE2PriceCheck/POESESSID");

    public static bool Exists => File.Exists(FilePath);

    public static string? Read()
    {
        try { return SafeFile.Read(FilePath) is { } d ? Encoding.UTF8.GetString(ProtectedData.Unprotect(d, Purpose, DataProtectionScope.CurrentUser)) : null; }
        catch (CryptographicException) { return null; }
    }

    public static bool Save(string value)
    {
        try { return SafeFile.Write(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Purpose, DataProtectionScope.CurrentUser)); }
        catch (CryptographicException) { return false; }
    }

    public static void Delete()
    {
        try { File.Delete(FilePath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
