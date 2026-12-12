using System.Reflection;
using PdfSharp.Fonts;

namespace Ecosys.Finance.Infrastructure.Exports;

/// <summary>
/// PDFsharp's cross-platform build finds no system fonts, so the PDFs use Liberation Sans (SIL Open Font License 1.1,
/// see Fonts/OFL.txt), embedded in this assembly. Metrics match Arial, so layouts look the same where Arial is installed.
/// </summary>
public sealed class EmbeddedFontResolver : IFontResolver
{
    public const string Family = "Liberation Sans";
    private static readonly Lock Gate = new();
    private static bool _installed;

    /// <summary>Installs the resolver once per process. PDFsharp does not allow it to change after first use.</summary>
    public static void Install()
    {
        lock (Gate)
        {
            if (_installed) return;
            GlobalFontSettings.FontResolver ??= new EmbeddedFontResolver();
            _installed = true;
        }
    }

    public FontResolverInfo ResolveTypeface(string familyName, bool bold, bool italic) =>
        // Every family maps to Liberation Sans; italic is simulated.
        new(bold ? "LiberationSans-Bold" : "LiberationSans-Regular", false, italic);

    public byte[]? GetFont(string faceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Ecosys.Fonts.{faceName}.ttf");
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
