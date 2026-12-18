using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PriceCore;

/// <summary>JSON 읽기 도우미(없거나 형식이 다르면 null)와 파일 저장 설정.</summary>
internal static class Json
{
    public static JsonElement? Get(this JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) ? v : null;
    public static JsonElement? Obj(this JsonElement e, string key) => e.Get(key) is { ValueKind: JsonValueKind.Object } v ? v : null;
    public static string? Str(this JsonElement e, string key) => e.Get(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
    public static double? Num(this JsonElement e, string key) => e.Get(key) is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null;
    public static int? Int(this JsonElement e, string key) =>
        e.Num(key) is { } v && v == Math.Truncate(v) && Math.Abs(v) <= int.MaxValue ? (int)v : null;
    public static bool Flag(this JsonElement e, string key) => e.Get(key) is { ValueKind: JsonValueKind.True };
    public static IEnumerable<JsonElement> Arr(this JsonElement e, string key) =>
        e.Get(key) is { ValueKind: JsonValueKind.Array } v ? v.EnumerateArray() : [];

    /// <summary>파일용(맥 앱 파일과 같은 모양: camelCase, 초 단위 ISO 8601, 빈 값 생략)</summary>
    public static readonly JsonSerializerOptions FileOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true,
        Converters = { new IsoDate() },
    };

    public static DateTime? Date(string? s) =>
        DateTimeOffset.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.UtcDateTime : null;

    private sealed class IsoDate : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => Date(r.GetString()) ?? throw new JsonException();
        public override void Write(Utf8JsonWriter w, DateTime v, JsonSerializerOptions o) =>
            w.WriteStringValue(v.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}

/// <summary>설정·내 장비·비중을 두는 폴더. 앱이 깔리는 %LOCALAPPDATA%\PoE2PriceCheck 는 업데이트·제거 때 통째로 바뀌므로 거기 두지 않는다.</summary>
public static class UserFolder
{
    public static readonly string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PoE2PriceCheck");
}

/// <summary>설정·비중·내 장비 파일 읽기와 쓰기. 쓰다가 꺼져도 반쯤 쓴 파일이 남지 않게 새 파일을 만들어 바꿔 끼운다.</summary>
public static class SafeFile
{
    /// <summary>없거나 못 읽으면 null. 다른 쪽이 바꿔 끼우는 것을 막지 않게 공유로 연다</summary>
    public static byte[]? Read(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var data = new byte[f.Length];
            f.ReadExactly(data);
            return data;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static bool Write(string path, byte[] data)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, data);
            for (int i = 0; ; i++)
            {
                try { File.Move(temp, path, overwrite: true); return true; }
                // 윈도우에서는 백신·다른 읽기와 겹치면 잠깐 거절될 수 있다
                catch (Exception e) when (i < 5 && (e is IOException or UnauthorizedAccessException)) { Thread.Sleep(20); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception d) when (d is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
