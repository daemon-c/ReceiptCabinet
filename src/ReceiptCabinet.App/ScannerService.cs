using ReceiptCabinet.Core;
using System.Text.Json;

namespace ReceiptCabinet.App;
public record ScannerDevice(string Id, string Name) { public override string ToString() => Name; }

public static class ScannerService
{
    static string Script => Path.Combine(AppContext.BaseDirectory, "Scripts", "Wia.ps1");
    static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
    static IEnumerable<string> Args(params string[] extra) => new[] { "-NoProfile", "-NonInteractive", "-STA", "-ExecutionPolicy", "Bypass", "-File", Script }.Concat(extra);
    public static async Task<List<ScannerDevice>> ListAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return [];
        string json = await OcrPipeline.RunAsync(PowerShell, Args("-Action", "list"), token);
        return JsonSerializer.Deserialize<List<ScannerDevice>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    }
    public static async Task<string[]> ScanAsync(ScannerDevice device, string mode, int dpi, string directory, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Direct scanner access requires Windows. Import scanned images on macOS.");
        Directory.CreateDirectory(directory);
        await OcrPipeline.RunAsync(PowerShell, Args("-Action", "scan", "-DeviceId", device.Id, "-Mode", mode, "-Dpi", dpi.ToString(), "-OutputDirectory", directory), token);
        return Directory.GetFiles(directory).Where(OcrPipeline.IsSupported).OrderBy(x => x, StringComparer.Ordinal).ToArray();
    }
}
