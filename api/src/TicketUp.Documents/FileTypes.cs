using System.Text;

namespace TicketUp.Documents;

/// <summary>
/// The file types we accept. We look at the first bytes too, so a program renamed to .pdf is refused.
/// The type we save comes from this list, never from what the browser says.
/// </summary>
internal static class FileTypes
{
    private static readonly byte[] Pdf = "%PDF-"u8.ToArray(), Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], Jpeg = [0xFF, 0xD8, 0xFF], Zip = [0x50, 0x4B, 0x03, 0x04];

    private static readonly Dictionary<string, (string ContentType, Func<byte[], bool> Looks, bool IsImage)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("application/pdf", b => StartsWith(b, Pdf), false),
        [".png"] = ("image/png", b => StartsWith(b, Png), true),
        [".jpg"] = ("image/jpeg", b => StartsWith(b, Jpeg), true),
        [".jpeg"] = ("image/jpeg", b => StartsWith(b, Jpeg), true),
        [".webp"] = ("image/webp", b => b.Length > 12 && StartsWith(b, "RIFF"u8.ToArray()) && b.AsSpan(8, 4).SequenceEqual("WEBP"u8), true),
        [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", b => StartsWith(b, Zip), false),
        [".xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", b => StartsWith(b, Zip), false),
        [".pptx"] = ("application/vnd.openxmlformats-officedocument.presentationml.presentation", b => StartsWith(b, Zip), false),
        [".txt"] = ("text/plain; charset=utf-8", IsText, false),
        [".csv"] = ("text/csv; charset=utf-8", IsText, false)
    };

    /// <summary>Returns the content type, or null if we don't accept this file.</summary>
    public static string? Check(string fileName, byte[] content, bool imagesOnly)
        => Known.TryGetValue(Path.GetExtension(fileName), out var type) && (!imagesOnly || type.IsImage) && type.Looks(content) ? type.ContentType : null;

    public static string Allowed(bool imagesOnly) => string.Join(", ", Known.Where(k => !imagesOnly || k.Value.IsImage).Select(k => k.Key.TrimStart('.')));

    private static bool StartsWith(byte[] content, byte[] start) => content.AsSpan().StartsWith(start);

    private static bool IsText(byte[] content)
    {
        if (content.Contains((byte)0)) return false;
        try { new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(content); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}
