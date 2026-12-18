using System.Net;
using System.Text;
using System.Text.Json;

namespace PriceCore;

/// <summary>네트워크 공통. 응답을 디스크에 캐시하지 않고 쿠키도 저장하지 않는다.</summary>
public sealed class Http
{
    public const string UserAgent = "poe2-pricecheck-windows/0.1";
    private const int HeaderSeconds = 12, BodySeconds = 30;
    private readonly HttpClient _client;

    public Http() : this(new SocketsHttpHandler
    {
        UseCookies = false,
        AllowAutoRedirect = false, // 아래에서 직접 따라가며 다른 주소로는 쿠키를 보내지 않는다
        AutomaticDecompression = DecompressionMethods.All,
        MaxConnectionsPerServer = 2,
        ConnectTimeout = TimeSpan.FromSeconds(HeaderSeconds),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    { }

    /// <summary>시험용: 저장해 둔 응답을 주는 처리기로 바꿔 끼운다</summary>
    public Http(HttpMessageHandler handler)
    {
        _client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan, // 시간 제한은 Send 에서 건다
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
    }

    public sealed record Response(int Status, string Reason, IReadOnlyDictionary<string, string> Headers, JsonElement Json);

    /// <summary>요청 하나. 본문이 JSON 개체가 아니면 빈 개체로 본다(맥 앱과 같음).</summary>
    public async Task<Response> Send(string url, string? jsonBody = null, string? cookie = null)
    {
        try
        {
            var uri = new Uri(url);
            for (int hop = 0; ; hop++)
            {
                using var req = new HttpRequestMessage(jsonBody == null ? HttpMethod.Get : HttpMethod.Post, uri);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                // 로그인 쿠키는 사용자가 설정에 넣은 경우에만, 헤더로만 보낸다(로그에 남기지 않음)
                if (!string.IsNullOrEmpty(cookie)) req.Headers.TryAddWithoutValidation("Cookie", $"POESESSID={cookie}");
                if (jsonBody != null) req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

                using var time = new CancellationTokenSource(TimeSpan.FromSeconds(HeaderSeconds));
                using var resp = await _client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
                if (jsonBody == null && hop < 5 && ((int)resp.StatusCode is 301 or 302 or 303 or 307 or 308) && resp.Headers.Location is { } to)
                {
                    var next = new Uri(uri, to);
                    if (next.Scheme != Uri.UriSchemeHttps) throw PriceError.Network("안전하지 않은 주소로 넘어가려 해서 멈춤");
                    if (next.Host != uri.Host) cookie = null;
                    uri = next;
                    continue;
                }
                time.CancelAfter(TimeSpan.FromSeconds(BodySeconds));
                var data = await resp.Content.ReadAsByteArrayAsync(time.Token).ConfigureAwait(false);
                var headers = resp.Headers.Concat(resp.Content.Headers)
                    .ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value));
                return new Response((int)resp.StatusCode, resp.ReasonPhrase ?? resp.StatusCode.ToString(), headers, Parse(data));
            }
        }
        catch (OperationCanceledException) { throw PriceError.Network("응답이 늦어 그만 기다림 — 잠시 뒤 다시"); }
        catch (HttpRequestException e)
        {
            throw PriceError.Network(e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError => "서버에 연결하지 못함 — 인터넷 연결을 확인하세요",
                HttpRequestError.SecureConnectionError => "보안 연결(TLS)을 맺지 못함",
                _ => e.Message,
            });
        }
        catch (IOException e) { throw PriceError.Network(e.Message); }
        catch (UriFormatException) { throw PriceError.Network("거래소 주소가 올바르지 않음 — 설정에서 확인하세요"); }
    }

    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement;

    private static JsonElement Parse(byte[] data)
    {
        try
        {
            using var doc = JsonDocument.Parse(data);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : Empty;
        }
        catch (JsonException) { return Empty; }
    }
}
