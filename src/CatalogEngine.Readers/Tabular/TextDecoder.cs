using System.Text;

namespace CatalogEngine.Readers.Tabular;

/// <summary>Decodes delimited text whose encoding nobody wrote down.</summary>
internal static class TextDecoder
{
    /// <summary>
    /// The fallback for text that is not UTF-8: Excel on a Turkish Windows saves "CSV" in this ANSI code page. It
    /// differs from windows-1252 only in six letters (Ğ ğ İ ı Ş ş), so Western European text survives it too.
    /// </summary>
    public static readonly Encoding Fallback = CodePagesEncodingProvider.Instance.GetEncoding(1254)!;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// A byte order mark wins (it is unambiguous), then the configured encoding, then strict UTF-8, then
    /// <see cref="Fallback"/>. Strict UTF-8 almost never accepts legacy single-byte text with non-ASCII letters,
    /// which is what makes the guess safe.
    /// </summary>
    public static DecodedText Decode(byte[] bytes, Encoding? configured, string fileName)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new DecodedText(Strict(bytes, 3, fileName), Encoding.UTF8, FellBack: false);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new DecodedText(Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), Encoding.Unicode, FellBack: false);
        }

        if (bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new DecodedText(Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), Encoding.BigEndianUnicode, FellBack: false);
        }

        if (configured is not null)
        {
            return new DecodedText(configured.GetString(bytes), configured, FellBack: false);
        }

        try
        {
            return new DecodedText(StrictUtf8.GetString(bytes), Encoding.UTF8, FellBack: false);
        }
        catch (DecoderFallbackException)
        {
            return new DecodedText(Fallback.GetString(bytes), Fallback, FellBack: true);
        }
    }

    private static string Strict(byte[] bytes, int offset, string fileName)
    {
        try
        {
            return StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException ex)
        {
            throw new CatalogEngineException($"'{fileName}' starts with a UTF-8 byte order mark but contains invalid UTF-8; the file is damaged.", ex);
        }
    }
}

internal sealed record DecodedText(string Text, Encoding Encoding, bool FellBack);
