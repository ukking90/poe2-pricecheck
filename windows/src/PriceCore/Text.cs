using System.Globalization;
using System.Numerics;

namespace PriceCore;

/// <summary>맥 앱(Swift Foundation)과 같은 결과가 나오게 맞춘 글자·숫자 도우미.</summary>
public static class Text
{
    /// <summary>C printf("%.{digits}f") 와 같은 글자. .NET 의 "F1" 은 딱 절반(2.25)을 올림하지만 printf 는 짝수 쪽(2.2)이라 직접 한다.</summary>
    public static string Fixed(double v, int digits)
    {
        if (!double.IsFinite(v)) return v.ToString(CultureInfo.InvariantCulture);
        long bits = BitConverter.DoubleToInt64Bits(v);
        bool negative = bits < 0;
        int exp = (int)((bits >> 52) & 0x7FF);
        BigInteger num = bits & 0xF_FFFF_FFFF_FFFF;
        if (exp == 0) exp = 1; else num |= 1L << 52;
        exp -= 1075; // v = num × 2^exp
        num *= BigInteger.Pow(10, digits);
        if (exp >= 0) num <<= exp;
        else
        {
            var den = BigInteger.One << -exp;
            num = BigInteger.DivRem(num, den, out var rem);
            int cmp = (rem * 2).CompareTo(den);
            if (cmp > 0 || (cmp == 0 && !num.IsEven)) num += 1;
        }
        var s = num.ToString(CultureInfo.InvariantCulture).PadLeft(digits + 1, '0');
        if (digits > 0) s = s[..^digits] + "." + s[^digits..];
        return negative ? "-" + s : s;
    }

    /// <summary>Swift rounded(): 절반은 0 에서 먼 쪽으로</summary>
    public static double Round(double v) => Math.Round(v, MidpointRounding.AwayFromZero);

    public static bool IsWhole(double v) => v == Round(v);

    /// <summary>12 → "12", 1.25 → "1.2"</summary>
    public static string Short(double v) => IsWhole(v) ? ((long)v).ToString(CultureInfo.InvariantCulture) : Fixed(v, 1);

    /// <summary>Foundation CharacterSet.whitespaces(탭·공백류, 줄바꿈 제외)로 앞뒤를 자른다</summary>
    public static string Trim(string s)
    {
        static bool Ws(char c) => c is '\t' or '\u200b' || char.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
        int a = 0, b = s.Length;
        while (a < b && Ws(s[a])) a++;
        while (b > a && Ws(s[b - 1])) b--;
        return s[a..b];
    }

    public static double? Double(string s) =>
        double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign | NumberStyles.AllowExponent,
                        CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;

    public static int? Int(string s) =>
        int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static string Join(this IEnumerable<string> parts, string separator) => string.Join(separator, parts);
}
