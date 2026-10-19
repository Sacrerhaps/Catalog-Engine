using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Extensions.Options;
using PDFtoImage;

namespace CatalogEngine.Studio.Infrastructure;

/// <summary>
/// Renders PDF pages to PNG for the source preview and the profile inspection, with PDFtoImage (PDFium). Pages are
/// cached on disk by content hash, page and resolution, so a page is rendered once.
/// </summary>
public sealed class PdfPageRenderer(StudioPaths paths, IOptions<StudioOptions> options)
{
    /// <summary>The most pixels one rendered page may have (about 4,000 × 4,000).</summary>
    public const double MaxPixels = 16_000_000;

    private readonly Lock _gate = new();

    /// <summary>True on the platforms PDFium is bundled for.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    /// <summary>The PNG of page <paramref name="page"/> (1-based).</summary>
    /// <exception cref="CatalogEngineException">The page does not exist or cannot be rendered.</exception>
    public byte[] RenderPng(StoredFile file, Func<byte[]> content, int page)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(content);
        var dpi = Math.Clamp(options.Value.PreviewDpi, 36, 300);
        var cachePath = Path.Combine(paths.CacheDirectory, string.Create(CultureInfo.InvariantCulture, $"{file.Sha256}-p{page}-{dpi}.png"));
        if (File.Exists(cachePath))
        {
            return File.ReadAllBytes(cachePath);
        }

        byte[] png;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            png = Render(content(), page, dpi);
        }
        else
        {
            throw new CatalogEngineException("Rendering PDF pages is not supported on this platform.");
        }

        lock (_gate)
        {
            Directory.CreateDirectory(paths.CacheDirectory);
            var temporary = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temporary, png);
            File.Move(temporary, cachePath, overwrite: true);
        }

        return png;
    }

    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static byte[] Render(byte[] pdf, int page, int dpi)
    {
        try
        {
            var pages = Conversion.GetPageCount(pdf);
            if (page < 1 || page > pages)
            {
                throw new CatalogEngineException(string.Create(CultureInfo.InvariantCulture, $"The document has no page {page}; it has {pages}."));
            }

            // An oversized page (a poster, a 200-inch sheet) is drawn at a lower resolution instead of taking gigabytes.
            // The highlight boxes are drawn in page points, so they still fit the picture.
            var size = Conversion.GetPageSize(pdf, page - 1, password: null);
            var pixels = (double)size.Width * size.Height * dpi * dpi / (72d * 72d);
            if (pixels > MaxPixels)
            {
                dpi = Math.Max(1, (int)(dpi * Math.Sqrt(MaxPixels / pixels)));
            }

            using var output = new MemoryStream();
            Conversion.SavePng(output, pdf, page - 1, password: null, new RenderOptions { Dpi = dpi, WithAnnotations = true });
            return output.ToArray();
        }
        catch (Exception ex) when (ex is not CatalogEngineException and not OutOfMemoryException)
        {
            throw new CatalogEngineException($"The page cannot be rendered: {ex.Message}", ex);
        }
    }
}
