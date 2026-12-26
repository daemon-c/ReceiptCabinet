using System.Net.Mail;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ReceiptCabinet.Core;

public enum SupportOperation { Scan, DetectScanners, Import, File, OcrCheck, Settings, UpdateCheck, UpdateInstall, Archive }
public enum SupportIssue { PaperEmpty, ResolutionRejected, ScannerUnavailable, Cancelled, OcrUnavailable, InvalidData, Network, AccessDenied, Io, Other }
public record SupportEvent(DateTimeOffset AtUtc, SupportOperation Operation, SupportIssue Issue, int HResult);

public sealed class SupportDiagnostics
{
    readonly string file;
    readonly List<SupportEvent> events=[];
    public SupportDiagnostics(string? path=null)
    {
        file=path??Path.Combine(BuildInfo.LocalData,"support-events.json");
        try
        {
            if(File.Exists(file)&&new FileInfo(file).Length<64*1024)
                events.AddRange((JsonSerializer.Deserialize<List<SupportEvent>>(File.ReadAllText(file))??[]).Where(x=>Enum.IsDefined(x.Operation)&&Enum.IsDefined(x.Issue)).TakeLast(12));
        }
        catch { }
    }
    public IReadOnlyList<SupportEvent> Events=>events.AsReadOnly();
    public void Record(SupportOperation operation,Exception ex)
    {
        // Store only controlled fields, never an exception message, stack, scanner name,
        // username, computer name, file path, OCR contents or document metadata.
        var text=ex.Message;
        var kind=ex is OperationCanceledException?SupportIssue.Cancelled:
            (operation is SupportOperation.Scan or SupportOperation.DetectScanners)&&text.Contains("no documents left",StringComparison.OrdinalIgnoreCase)?SupportIssue.PaperEmpty:
            (operation is SupportOperation.Scan or SupportOperation.DetectScanners)&&text.Contains("WIA property 614",StringComparison.OrdinalIgnoreCase)?SupportIssue.ResolutionRejected:
            (operation is SupportOperation.Scan or SupportOperation.DetectScanners)&&text.Contains("Scanner not found",StringComparison.OrdinalIgnoreCase)?SupportIssue.ScannerUnavailable:
            (operation is SupportOperation.OcrCheck or SupportOperation.Scan or SupportOperation.Import)&&text.Contains("Tesseract",StringComparison.OrdinalIgnoreCase)?SupportIssue.OcrUnavailable:
            ex is HttpRequestException?SupportIssue.Network:
            ex is UnauthorizedAccessException?SupportIssue.AccessDenied:
            ex is InvalidDataException?SupportIssue.InvalidData:
            ex is IOException?SupportIssue.Io:SupportIssue.Other;
        events.Add(new(DateTimeOffset.UtcNow,operation,kind,ex.HResult));
        if(events.Count>12)events.RemoveRange(0,events.Count-12);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp=file+".tmp";
            File.WriteAllText(temp,JsonSerializer.Serialize(events));
            File.Move(temp,file,true);
        }
        catch { /* Support logging must never break scanning or filing. */ }
    }
    public void Clear()
    {
        if(File.Exists(file))File.Delete(file);
        events.Clear();
    }
    public string BuildReport(string description,bool includeDiagnostics,string? scannerMode=null,int? dpi=null)
    {
        var lines=new List<string>{"Receipt Cabinet bug report", $"Version: {BuildInfo.VersionText}","", "What happened:",description.Trim()};
        if(includeDiagnostics)
        {
            lines.AddRange(["","Optional technical details (no documents or file paths):",
                $"OS: {(OperatingSystem.IsWindows()?"Windows":OperatingSystem.IsMacOS()?"macOS":"Linux")} {Environment.OSVersion.Version}",
                $"Architecture: {RuntimeInformation.ProcessArchitecture}"]);
            if(scannerMode is "Flatbed" or "Feeder" or "Duplex")lines.Add($"Selected scanner mode: {scannerMode}");
            if(dpi is 200 or 300)lines.Add($"Selected DPI: {dpi}");
            foreach(var item in events.TakeLast(5))lines.Add($"{item.AtUtc:yyyy-MM-dd HH:mm} UTC | {item.Operation} | {item.Issue} | 0x{item.HResult:X8}");
        }
        return string.Join("\n",lines);
    }
    public static string ValidateEmail(string value)
    {
        var v=value.Trim();
        if(v.Length==0)return "";
        if(v.Length>254||v.Any(char.IsControl)||!MailAddress.TryCreate(v,out var address)||address.Address!=v||address.DisplayName.Length!=0||
           !v.Contains('@')||v.Contains('?')||v.Contains('&')||v.Contains('#')||v.Contains('%'))
            throw new ArgumentException("Enter a single support email address (or leave it blank).");
        return v;
    }
    public static Uri Mailto(string email,string report)
    {
        var valid=ValidateEmail(email);
        if(valid.Length==0)throw new InvalidOperationException("Set a support email in Settings.");
        string subject="Receipt Cabinet "+BuildInfo.VersionText+" bug report";
        // Only the human-reviewed report is passed; no attachments. A desktop mail client
        // opens a draft, and the user remains responsible for sending it.
        return new Uri($"mailto:{Uri.EscapeDataString(valid).Replace("%40","@")}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(report)}");
    }
}
