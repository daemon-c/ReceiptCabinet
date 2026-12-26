using System.Diagnostics;
using SkiaSharp;

namespace ReceiptCabinet.Core;

public static class OcrPipeline
{
    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".webp"];
    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    public static string ResolveExecutable(string configured)
    {
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
        var candidates = OperatingSystem.IsWindows()
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR", "tesseract.exe"), Path.Combine(AppContext.BaseDirectory, "ocr", "tesseract.exe") }
            : new[] { "/opt/homebrew/bin/tesseract", "/usr/local/bin/tesseract", "/usr/bin/tesseract" };
        return candidates.FirstOrDefault(File.Exists) ?? "tesseract";
    }
    public static async Task<string> RunAsync(string executable, IEnumerable<string> args, CancellationToken token)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Exception ex) { throw new InvalidOperationException($"Cannot start {executable}. Install Tesseract OCR or choose its executable in Settings. ({ex.Message})", ex); }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch { } await process.WaitForExitAsync(); throw; }
        string err = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(executable)} failed ({process.ExitCode}): {err.Trim()}");
        return await stdout;
    }
    public static Task<string> CheckAsync(CabinetSettings settings, CancellationToken token) =>
        RunAsync(ResolveExecutable(settings.TesseractPath), ["--version"], token);
    static bool NearlyBlank(SKBitmap image)
    {
        // Conservative: require virtually no dark sampled pixels, and near-white background.
        int stride = Math.Max(1, Math.Min(image.Width, image.Height) / 600);
        long dark = 0, total = 0;
        double brightness = 0;
        for (int y = 0; y < image.Height; y += stride)
            for (int x = 0; x < image.Width; x += stride)
            {
                var p = image.GetPixel(x, y);
                var l = (p.Red * .299 + p.Green * .587 + p.Blue * .114) * p.Alpha / 255 + 255 * (1 - p.Alpha / 255.0);
                if (l < 210) dark++;
                brightness += l; total++;
            }
        return total > 0 && (double)dark / total < .0002 && brightness / total > 248;
    }
    static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        int w=source.Width,h=source.Height;
        bool swapped=(int)origin >= 5;
        var output=new SKBitmap(swapped?h:w,swapped?w:h);
        using var canvas=new SKCanvas(output);
        canvas.Clear(SKColors.White);
        var matrix=origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix {ScaleX=-1,ScaleY=1,TransX=w,Persp2=1},
            SKEncodedOrigin.BottomRight => new SKMatrix {ScaleX=-1,ScaleY=-1,TransX=w,TransY=h,Persp2=1},
            SKEncodedOrigin.BottomLeft => new SKMatrix {ScaleX=1,ScaleY=-1,TransY=h,Persp2=1},
            SKEncodedOrigin.LeftTop => new SKMatrix {SkewX=1,SkewY=1,Persp2=1},
            SKEncodedOrigin.RightTop => new SKMatrix {SkewX=-1,SkewY=1,TransX=h,Persp2=1},
            SKEncodedOrigin.RightBottom => new SKMatrix {SkewX=-1,SkewY=-1,TransX=h,TransY=w,Persp2=1},
            SKEncodedOrigin.LeftBottom => new SKMatrix {SkewX=1,SkewY=-1,TransY=w,Persp2=1},
            _=>SKMatrix.Identity
        };
        canvas.SetMatrix(matrix);
        canvas.DrawBitmap(source,0,0); canvas.Flush();
        return output;
    }
    public static async Task<ScanBatch> ProcessAsync(IReadOnlyList<string> input, CabinetSettings settings, IProgress<string>? progress, CancellationToken token)
    {
        if (input.Count == 0) throw new ArgumentException("Choose at least one image.");
        await CheckAsync(settings, token);
        string batchId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        string source = Path.Combine(settings.ArchiveRoot, "Source Scans", batchId);
        string work = Path.Combine(Path.GetTempPath(), "ReceiptCabinet", batchId);
        Directory.CreateDirectory(source); Directory.CreateDirectory(work);
        List<ScannedPage> pages = [];
        try
        {
            // Preserve every original before OCR so cancellation or OCR failure never discards the originals.
            for (int i = 0; i < input.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (!IsSupported(input[i])) throw new InvalidDataException($"Unsupported image: {input[i]}");
                File.Copy(input[i], Path.Combine(source, $"{i + 1:D4}-{Path.GetFileName(input[i])}"));
            }
            var paths = Directory.GetFiles(source).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            int n = 0;
            for (int i = 0; i < paths.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                using var codec = SKCodec.Create(paths[i]) ?? throw new InvalidDataException("Cannot decode image: " + paths[i]);
                if ((long)codec.Info.Width * codec.Info.Height > 100_000_000)
                    throw new InvalidDataException("Image exceeds the 100 megapixel safety limit: " + paths[i]);
                if (codec.FrameCount > 1) throw new InvalidDataException("Animated images are not supported: " + paths[i]);
                using var image = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Cannot decode image: " + paths[i]);
                n++;
                progress?.Report($"Recognizing page {n} of {paths.Length}…");
                var basePath = Path.Combine(work, $"page-{n:D4}");
                // Preserve the source image and its resolution. Tesseract receives a normalized PNG
                // only when an EXIF orientation requires the pixels to be transformed.
                string ocrInput = paths[i];
                if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
                {
                    using var normalized = Orient(image, codec.EncodedOrigin);
                    using var data = normalized.Encode(SKEncodedImageFormat.Png, 100);
                    ocrInput = basePath + ".png";
                    using var stream = File.Create(ocrInput);
                    data.SaveTo(stream);
                }
                await RunAsync(ResolveExecutable(settings.TesseractPath), [ocrInput, basePath, "-l", settings.Language, "pdf", "txt"], token);
                string content = (await File.ReadAllTextAsync(basePath + ".txt", token)).Trim();
                bool blank = content.Length == 0 && NearlyBlank(image);
                pages.Add(new(n, paths[i], basePath + ".pdf", content, blank));
            }
            return new() { SourceDirectory = source, WorkingDirectory = work, Documents = Intelligence.Group(pages), BlankPages = pages.Count(p => p.IsBlank) };
        }
        catch
        {
            // Originals are intentionally kept in Source Scans. OCR work can be safely discarded.
            try { Directory.Delete(work, true); } catch { }
            throw;
        }
    }
}
