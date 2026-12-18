namespace PriceCore;

/// <summary>시세 조회에서 나는 오류. Message 가 화면에 그대로 보이는 문구다.</summary>
public sealed class PriceError : Exception
{
    public enum Kinds { DataCorrupted, NotAnItem, UnknownItem, RateLimited, Http, Api, Network }

    public Kinds Kind { get; }
    /// <summary>RateLimited 일 때 남은 초</summary>
    public int Seconds { get; }

    private PriceError(Kinds kind, string message, int seconds = 0) : base(message)
    {
        Kind = kind;
        Seconds = seconds;
    }

    public static PriceError DataCorrupted() => new(Kinds.DataCorrupted, "내장 데이터가 손상됨");
    public static PriceError NotAnItem() => new(Kinds.NotAnItem, "템 텍스트가 아님(게임 창에서 템 위에 마우스를 올리고 다시)");
    public static PriceError UnknownItem(string name) => new(Kinds.UnknownItem, $"모르는 템: {name}");
    public static PriceError RateLimited(int seconds) =>
        new(Kinds.RateLimited, $"거래소 대기 {seconds}초 — 요청 한도를 넘지 않게 기다리는 중", seconds);
    public static PriceError Http(int code, string detail) => new(Kinds.Http, $"거래소 오류 {code}: {detail}");
    public static PriceError Api(string detail) => new(Kinds.Api, $"거래소: {detail}");
    public static PriceError Network(string detail) => new(Kinds.Network, $"네트워크 오류: {detail}");
}
