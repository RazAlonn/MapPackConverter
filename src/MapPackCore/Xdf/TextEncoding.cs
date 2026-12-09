using System.Text;

namespace MapPackCore.Xdf;

internal static class TextEncoding
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding Windows1252;
    private static readonly Encoding StrictWindows1252;

    static TextEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Windows1252 = Encoding.GetEncoding(1252);
        StrictWindows1252 = Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
    }

    /// <summary>Decodes bytes as UTF-8 (optionally stripping a leading UTF-8 BOM), falling back to Windows-1252.</summary>
    public static string DecodeUtf8OrCp1252(ReadOnlySpan<byte> bytes, bool stripBom = true)
    {
        if (stripBom && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Windows1252.GetString(bytes);
        }
    }

    /// <summary>Encodes text strictly as Windows-1252 without replacement; returns false if any character cannot be represented.</summary>
    public static bool TryEncodeCp1252(string text, out byte[] bytes)
    {
        try
        {
            bytes = StrictWindows1252.GetBytes(text);
            return true;
        }
        catch (EncoderFallbackException)
        {
            bytes = [];
            return false;
        }
    }
}
