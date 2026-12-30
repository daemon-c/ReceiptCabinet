using System.Text.Json;

namespace ReceiptCabinet.Core;

public sealed class CabinetSettings
{
    public string ArchiveRoot { get; set; } = DefaultArchiveRoot();
    static string DefaultArchiveRoot()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents");
        return Path.Combine(documents, "Receipt Cabinet");
    }
    public string TesseractPath { get; set; } = "";
    public string Language { get; set; } = "eng";
    public string GithubRepository { get; set; } = BuildInfo.DeploymentDefault("githubRepository");
    public string SupportEmail { get; set; } = BuildInfo.DeploymentDefault("supportEmail");
    public bool AutoCheckUpdates { get; set; } = false;
    public List<string> CustomCategories { get; set; } = new();
    public static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReceiptCabinet", "settings.json");
    public static CabinetSettings Load()
    {
        if (!File.Exists(SettingsFile)) return new();
        return JsonSerializer.Deserialize<CabinetSettings>(File.ReadAllText(SettingsFile)) ?? new();
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        var temp = SettingsFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, SettingsFile, true);
    }
}

public record ScannedPage(int Number, string SourcePath, string PdfPath, string Text, bool IsBlank);
public class DocumentDraft
{
    public List<ScannedPage> Pages { get; } = new();
    public string Vendor { get; set; } = "";
    public string Category { get; set; } = "Other";
    public string Date { get; set; } = "";
    public string Amount { get; set; } = "";
    public bool NeedsReview { get; set; }
    public string Reason { get; set; } = "";
    public string Text => string.Join("\n\n", Pages.Select(p => p.Text));
    public string PageRange => string.Join(", ", Pages.Select(p => p.Number));
    public override string ToString() => $"{(NeedsReview ? "Review · " : "")}{(string.IsNullOrWhiteSpace(Vendor) ? "Unknown sender" : Vendor)} — {Category} (p. {PageRange})";
}
public sealed class ScanBatch
{
    public required string SourceDirectory { get; init; }
    public required string WorkingDirectory { get; init; }
    public required List<DocumentDraft> Documents { get; init; }
    public int BlankPages { get; init; }
    public void Cleanup()
    {
        if (Directory.Exists(WorkingDirectory)) Directory.Delete(WorkingDirectory, true);
    }
}
public record FiledDocument(string Id, string Vendor, string Category, string Date, string Amount, string RelativePath, int PageCount, string Text, bool NeedsReview, string Created, string SourceDirectory, string Reason, string PreviewSource = "")
{
    public string DisplayName => string.IsNullOrWhiteSpace(Vendor) ? "Unknown sender" : Vendor;
    public string ReviewLabel => NeedsReview ? "Needs review" : "";
    public string Summary => $"{Category}  ·  {(Date.Length == 0 ? "Undated" : Date)}  ·  {PageCount} page{(PageCount == 1 ? "" : "s")}" + (Amount.Length == 0 ? "" : $"  ·  ${Amount}");
    public override string ToString() => $"{DisplayName} — {Summary}";
}
public record LineItem(long Id, string DocumentId, string Description, decimal Quantity, decimal UnitPrice, decimal Total, string Category, double Confidence, bool IsCredit)
{
    public string Display => $"{(Quantity == 1 ? "" : $"{Quantity:0.##} × ")}{Description}  ${Total:0.00}";
}
public record AnalysisCategory(string Name, decimal Amount, int DocumentCount, double Percent)
{
    public string AmountDisplay => $"${Amount:0.00}";
}
public record AnalysisItem(string Description, decimal Quantity, decimal Amount, int DocumentCount)
{
    public string QuantityDisplay => Quantity == decimal.Truncate(Quantity) ? Quantity.ToString("0") : Quantity.ToString("0.##");
    public string AmountDisplay => $"${Amount:0.00}";
}
public record AnalysisReport(decimal Debits, decimal Credits, int DocumentCount, int ItemCount, List<AnalysisCategory> Categories, List<AnalysisItem> Items);
