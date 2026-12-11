using System.Security.Cryptography;
using System.Text;

namespace Pinnacle21.Define.Util;

public static class Hex
{
    public static string ToString(byte[] bytes) => bytes is null ? throw new NullReferenceException() : Convert.ToHexString(bytes);
    // Java String.getBytes() uses the JVM default charset. This Java 8 runtime is GBK.
    public static string Sha1(string value) => ToString(SHA1.HashData(JavaDefaultBytes(value)));
    public static string Sha512(string value) => ToString(SHA512.HashData(JavaDefaultBytes(value)));
    private static byte[] JavaDefaultBytes(string value)
    {
        if (value is null) throw new NullReferenceException();
        if (value.Any(char.IsSurrogate))
        {
            var normalized = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var character = value[index];
                if (!char.IsSurrogate(character)) { normalized.Append(character); continue; }
                normalized.Append('?');
                // Java GBK replaces a valid surrogate pair once, not each UTF-16 code unit.
                if (char.IsHighSurrogate(character) && index + 1 < value.Length && char.IsLowSurrogate(value[index + 1])) index++;
            }
            value = normalized.ToString();
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding("GBK", new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback).GetBytes(value);
    }
}
