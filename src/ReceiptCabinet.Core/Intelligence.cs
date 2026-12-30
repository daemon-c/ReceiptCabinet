using System.Globalization;
using System.Text.RegularExpressions;

namespace ReceiptCabinet.Core;

public static class Intelligence
{
    public static readonly string[] Categories = ["Receipts", "Invoices", "Medical", "Utilities", "Tax Documents", "Banking", "Insurance", "Correspondence", "Other"];
    public const string DefineCategory = "Define your own…";
    public static string[] CategoriesFor(IEnumerable<string>? customCategories = null)
    {
        var custom = (customCategories ?? []).Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return [DefineCategory, ..Categories, ..custom.Where(c => !Categories.Contains(c, StringComparer.OrdinalIgnoreCase))];
    }
    static readonly Regex PagePattern = new(@"\bpage\s*(\d{1,3})\s*(?:of|/)\s*(\d{1,3})\b", RegexOptions.IgnoreCase);
    static readonly Regex DatePattern = new(@"\b(?:\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{2,4}|(?:Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|Jun(?:e)?|Jul(?:y)?|Aug(?:ust)?|Sep(?:tember)?|Oct(?:ober)?|Nov(?:ember)?|Dec(?:ember)?)\s+\d{1,2},?\s+\d{4})\b", RegexOptions.IgnoreCase);
    static readonly Regex AmountPattern = new(@"(?im)^\s*(?:grand\s+total|amount\s+due|total\s+due|balance\s+due|total)(?:\s*[:$£€]|\s+)+\s*(?:USD\s*)?\$?\s*([\d,]+\.\d{2})\s*$");
    static readonly string[] KnownVendors = ["Walmart","Home Depot","Lowe's","Target","Costco","Sam's Club","Kroger","Walgreens","CVS","Amazon","Best Buy","Aldi","Dollar General","Dollar Tree","Publix","McDonald's","Shell","Exxon","USPS","Entergy","AT&T","Verizon"];
    static string Lower(string text) => text.ToLowerInvariant();
    public static bool HasEnd(string text) => Regex.IsMatch(text, @"(?im)^\s*(?:grand\s+total|total\s+due|amount\s+due|total)\b") || Regex.IsMatch(text, @"(?i)thank\s+you\s+for\s+(?:shopping|your purchase)");
    public static (int Current, int Total)? PageNumber(string text)
    {
        var m = PagePattern.Match(text);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var n) || !int.TryParse(m.Groups[2].Value, out var total) || n < 1 || total < n) return null;
        return (n, total);
    }
    public static string Vendor(string text)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(7).ToArray();
        foreach (var name in KnownVendors)
            if (lines.Any(line => Regex.IsMatch(line, @"(?i)(?<!\w)" + Regex.Escape(name) + @"(?!\w)"))) return name;
        foreach (var line in lines.Take(3))
        {
            if (line.Length is < 3 or > 55 || !line.Any(char.IsLetter) ||
                Regex.IsMatch(line, @"(?i)\b(receipt|invoice|statement|page|date|tax|total|thank you|customer|bill to|account|order|phone|address)\b") ||
                line.Any(char.IsDigit) || line.Count(char.IsLetter) < line.Length * .55) continue;
            return line;
        }
        return "";
    }
    public static string Classify(string text)
    {
        var t = Lower(text);
        bool Any(params string[] terms) => terms.Any(term => t.Contains(term));
        if (Any("form w-2","form 1099","internal revenue service","tax return")) return "Tax Documents";
        if (Any("patient","medical record","healthcare","prescription","explanation of benefits")) return "Medical";
        if (Any("electric bill","utility bill","water service","electric service","kilowatt","kwh usage","natural gas service","internet service")) return "Utilities";
        if (Any("insurance policy","policy number","insurance premium")) return "Insurance";
        if (Any("bank statement","checking account","savings account","statement balance","credit card statement")) return "Banking";
        if (Any("invoice number","invoice #","invoice no","invoice")) return "Invoices";
        if (Any("receipt","cashier","subtotal","change due","sales tax","thank you for shopping","payment method") || HasEnd(text)) return "Receipts";
        if (Any("dear ","sincerely","to whom it may concern")) return "Correspondence";
        return "Other";
    }
    public static void Populate(DocumentDraft draft, bool uncertainBoundary = false, string boundaryReason = "")
    {
        var text = draft.Text;
        draft.Vendor = Vendor(text);
        draft.Category = Classify(text);
        draft.Date = "";
        foreach (Match m in DatePattern.Matches(text))
            if (DateTime.TryParse(m.Value, CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out var date) && date.Year >= 1900 && date.Year <= 2100)
            { draft.Date = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); break; }
        draft.Amount = "";
        var amounts = AmountPattern.Matches(text);
        if (amounts.Count > 0 && decimal.TryParse(amounts[^1].Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            draft.Amount = value.ToString("0.00", CultureInfo.InvariantCulture);
        var reasons = new List<string>();
        if (uncertainBoundary) reasons.Add(boundaryReason.Length > 0 ? boundaryReason : "Uncertain document boundaries");
        var expected = PageNumber(draft.Pages.FirstOrDefault()?.Text ?? "");
        if (expected is { Current: 1 } && expected.Value.Total != draft.Pages.Count) reasons.Add($"Document says {expected.Value.Total} pages; found {draft.Pages.Count}");
        if (expected is { Current: > 1 }) reasons.Add("Document appears to begin after page 1");
        if (draft.Vendor.Length == 0) reasons.Add("Sender not recognized");
        if (draft.Date.Length == 0) reasons.Add("Date not recognized");
        if (draft.Category == "Other") reasons.Add("Category not recognized");
        if ((draft.Category == "Receipts" || draft.Category == "Invoices") && draft.Amount.Length == 0) reasons.Add("Total not recognized");
        if (text.Count(char.IsLetterOrDigit) < 20) reasons.Add("Very little text recognized");
        draft.NeedsReview = reasons.Count > 0;
        draft.Reason = reasons.Count == 0 ? "No obvious issues; verify if needed." : string.Join("; ", reasons);
    }
    public static List<DocumentDraft> Group(IReadOnlyList<ScannedPage> pages)
    {
        var groups = new List<DocumentDraft>();
        DocumentDraft? current = null;
        var uncertain = false;
        void Finish()
        {
            if (current is null) return;
            Populate(current, uncertain, "Possible document break within this group");
            groups.Add(current); current = null; uncertain = false;
        }
        foreach (var page in pages)
        {
            if (page.IsBlank) { Finish(); continue; }
            if (current is not null)
            {
                var previous = current.Pages[^1];
                var pn = PageNumber(page.Text);
                var prev = PageNumber(previous.Text);
                var consistent = pn is not null && prev is not null && pn.Value.Current == prev.Value.Current + 1 && pn.Value.Total == prev.Value.Total;
                var priorVendor = Vendor(current.Pages[0].Text);
                var nextVendor = Vendor(page.Text);
                var newVendor = priorVendor.Length > 0 && nextVendor.Length > 0 && !priorVendor.Equals(nextVendor, StringComparison.OrdinalIgnoreCase);
                if (pn is { Current: 1 } || (prev is not null && prev.Value.Current == prev.Value.Total) ||
                    (!consistent && pn is null && HasEnd(previous.Text) && (newVendor || Classify(page.Text) == "Receipts")))
                    Finish();
                else if (!consistent) uncertain = true;
            }
            current ??= new DocumentDraft();
            current.Pages.Add(page);
        }
        Finish();
        return groups;
    }
}
