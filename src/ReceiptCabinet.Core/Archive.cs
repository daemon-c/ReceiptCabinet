using System.Globalization;
using Microsoft.Data.Sqlite;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace ReceiptCabinet.Core;

public sealed class Archive
{
    public string Root { get; }
    readonly string database;
    readonly HashSet<string> categories;
    public Archive(string root, IEnumerable<string>? customCategories = null)
    {
        Root = Path.GetFullPath(root);
        categories = new HashSet<string>(Intelligence.Categories, StringComparer.OrdinalIgnoreCase);
        foreach (var category in customCategories ?? [])
            if (!string.IsNullOrWhiteSpace(category)) categories.Add(category.Trim());
        Directory.CreateDirectory(Root);
        var index = Path.Combine(Root, "_Index");
        Directory.CreateDirectory(index);
        database = Path.Combine(index, "cabinet.sqlite");
        using var conn = Connect();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
          CREATE TABLE IF NOT EXISTS documents (
            id TEXT PRIMARY KEY, vendor TEXT NOT NULL, category TEXT NOT NULL,
            docdate TEXT NOT NULL, amount TEXT NOT NULL, path TEXT NOT NULL UNIQUE,
            pages INTEGER NOT NULL, body TEXT NOT NULL, review INTEGER NOT NULL,
            created TEXT NOT NULL, source TEXT NOT NULL, reason TEXT NOT NULL,
            preview TEXT NOT NULL DEFAULT ''
          ); CREATE INDEX IF NOT EXISTS documents_review ON documents(review);
          CREATE TABLE IF NOT EXISTS line_items (
            id INTEGER PRIMARY KEY AUTOINCREMENT, document_id TEXT NOT NULL,
            description TEXT NOT NULL, quantity REAL NOT NULL, unit_price REAL NOT NULL,
            total REAL NOT NULL, category TEXT NOT NULL, confidence REAL NOT NULL,
            credit INTEGER NOT NULL DEFAULT 0
          ); CREATE INDEX IF NOT EXISTS line_items_document ON line_items(document_id);
          """;
        cmd.ExecuteNonQuery();
        try
        {
            cmd.CommandText = "ALTER TABLE documents ADD COLUMN preview TEXT NOT NULL DEFAULT ''";
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException ex) when (ex.Message.Contains("duplicate column", StringComparison.OrdinalIgnoreCase)) { }
        BackfillPreviewSources();
    }
    SqliteConnection Connect()
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database }.ToString());
        conn.Open(); return conn;
    }
    public static string SafeName(string value, string fallback = "Unknown")
    {
        var invalid = new HashSet<char>(Path.GetInvalidFileNameChars().Concat("<>:\"/\\|?*".ToCharArray()));
        var cleaned = new string(value.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (cleaned.Length > 70) cleaned = cleaned[..70].TrimEnd(' ', '.');
        if (cleaned.Length == 0) cleaned = fallback;
        var stem = cleaned.Split('.')[0];
        if (System.Text.RegularExpressions.Regex.IsMatch(stem, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) cleaned = "_" + cleaned;
        return cleaned;
    }
    public static void Validate(string category, string date, string amount, IEnumerable<string>? customCategories = null)
    {
        var validCategories = new HashSet<string>(Intelligence.Categories, StringComparer.OrdinalIgnoreCase);
        foreach (var custom in customCategories ?? []) if (!string.IsNullOrWhiteSpace(custom)) validCategories.Add(custom.Trim());
        if (!validCategories.Contains(category)) throw new ArgumentException("Select a valid category.");
        if (date.Length > 0 && !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Date must be YYYY-MM-DD or blank.");
        if (amount.Length > 0 && (!decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var a) || a < 0))
            throw new ArgumentException("Amount must be a non-negative number (e.g. 24.95), or blank.");
    }
    public string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relative));
        var prefix = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("File path is outside the archive.");
        return full;
    }
    string NewPath(string id, string vendor, string category, string date, string amount, bool review)
    {
        var year = date.Length > 0 ? date[..4] : "Undated";
        string v = SafeName(vendor);
        string folder = review ? Path.Combine("Needs Review", year) : Path.Combine(year, SafeName(category), v);
        string file = $"{(date.Length > 0 ? date : "Undated")}_{v}{(amount.Length > 0 ? "_" + SafeName(amount) : "")}_{id[..8]}.pdf";
        return Path.Combine(folder, file);
    }
    public FiledDocument FileDraft(DocumentDraft draft, string sourceDirectory)
    {
        Validate(draft.Category, draft.Date, draft.Amount, categories);
        if (draft.Pages.Count == 0) throw new ArgumentException("Cannot file an empty document.");
        string id = Guid.NewGuid().ToString("N");
        string relative = NewPath(id, draft.Vendor, draft.Category, draft.Date, draft.Amount, draft.NeedsReview);
        string full = Resolve(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temp = full + ".partial";
        try
        {
            using (var output = new PdfDocument())
            {
                foreach (var page in draft.Pages)
                {
                    using var input = PdfReader.Open(page.PdfPath, PdfDocumentOpenMode.Import);
                    foreach (var p in input.Pages) output.AddPage(p);
                }
                output.Save(temp);
            }
            File.Move(temp, full);
            var doc = new FiledDocument(id, draft.Vendor.Trim(), draft.Category, draft.Date, draft.Amount, relative, draft.Pages.Count, draft.Text,
                draft.NeedsReview, DateTime.UtcNow.ToString("O"), Path.GetRelativePath(Root, sourceDirectory), draft.Reason,
                Path.GetRelativePath(Root, draft.Pages[0].SourcePath));
            try { Insert(doc); InsertLineItems(doc, Intelligence.ExtractLineItems(draft.Text)); }
            catch { File.Delete(full); throw; }
            return doc;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Insert(FiledDocument d)
    {
        using var conn = Connect(); using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO documents(id,vendor,category,docdate,amount,path,pages,body,review,created,source,reason,preview) VALUES ($id,$vendor,$category,$date,$amount,$path,$pages,$body,$review,$created,$source,$reason,$preview)";
        Bind(cmd, d); cmd.ExecuteNonQuery();
    }
    void InsertLineItems(FiledDocument document, IEnumerable<LineItem> items)
    {
        using var conn = Connect(); using var tx = conn.BeginTransaction();
        foreach (var item in items)
        {
            using var cmd = conn.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO line_items(document_id,description,quantity,unit_price,total,category,confidence,credit) VALUES ($document,$description,$quantity,$unit,$total,$category,$confidence,$credit)";
            cmd.Parameters.AddWithValue("$document", document.Id); cmd.Parameters.AddWithValue("$description", item.Description);
            cmd.Parameters.AddWithValue("$quantity", item.Quantity); cmd.Parameters.AddWithValue("$unit", item.UnitPrice); cmd.Parameters.AddWithValue("$total", item.Total);
            cmd.Parameters.AddWithValue("$category", item.Category); cmd.Parameters.AddWithValue("$confidence", item.Confidence); cmd.Parameters.AddWithValue("$credit", item.IsCredit ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
    static void Bind(SqliteCommand cmd, FiledDocument d)
    {
        foreach (var (key,value) in new (string,object)[] { ("$id",d.Id),("$vendor",d.Vendor),("$category",d.Category),("$date",d.Date),("$amount",d.Amount),("$path",d.RelativePath),("$pages",d.PageCount),("$body",d.Text),("$review",d.NeedsReview?1:0),("$created",d.Created),("$source",d.SourceDirectory),("$reason",d.Reason),("$preview",d.PreviewSource) }) cmd.Parameters.AddWithValue(key,value);
    }
    public List<FiledDocument> List(string query = "", bool reviewOnly = false)
    {
        using var conn = Connect(); using var cmd = conn.CreateCommand();
        cmd.CommandText = """
          SELECT * FROM documents WHERE ($review = 0 OR review = 1) AND
          ($q = '' OR instr(lower(vendor || ' ' || category || ' ' || docdate || ' ' || amount || ' ' || body), lower($q)) > 0)
          ORDER BY created DESC
          """;
        cmd.Parameters.AddWithValue("$review", reviewOnly ? 1 : 0);
        cmd.Parameters.AddWithValue("$q", query.Trim());
        using var r = cmd.ExecuteReader(); var list = new List<FiledDocument>();
        while (r.Read()) list.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetString(7),r.GetInt32(8)!=0,r.GetString(9),r.GetString(10),r.GetString(11),r.GetString(12)));
        return list;
    }
    void BackfillPreviewSources()
    {
        using var conn = Connect();
        using var read = conn.CreateCommand();
        read.CommandText = "SELECT id,source,pages,created,preview FROM documents WHERE preview='' ORDER BY source,created";
        var pending = new List<(string Id, string Source, int Pages, string Created)>();
        using (var rows = read.ExecuteReader())
            while (rows.Read()) pending.Add((rows.GetString(0), rows.GetString(1), rows.GetInt32(2), rows.GetString(3)));
        foreach (var group in pending.GroupBy(row => row.Source, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(group.Key)) continue;
            string directory;
            try { directory = Resolve(group.Key); } catch { continue; }
            if (!Directory.Exists(directory)) continue;
            var pages = Directory.GetFiles(directory).Where(OcrPipeline.IsSupported).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            var offset = 0;
            foreach (var row in group.OrderBy(item => item.Created, StringComparer.Ordinal))
            {
                if (offset >= pages.Length) break;
                using var update = conn.CreateCommand();
                update.CommandText = "UPDATE documents SET preview=$preview WHERE id=$id AND preview=''";
                update.Parameters.AddWithValue("$preview", Path.GetRelativePath(Root, pages[offset]));
                update.Parameters.AddWithValue("$id", row.Id);
                update.ExecuteNonQuery();
                offset += Math.Max(1, row.Pages);
            }
        }
    }
    public List<LineItem> LineItems(string documentId)
    {
        using var conn = Connect(); using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,document_id,description,quantity,unit_price,total,category,confidence,credit FROM line_items WHERE document_id=$document ORDER BY id";
        cmd.Parameters.AddWithValue("$document", documentId);
        using var r = cmd.ExecuteReader(); var list = new List<LineItem>();
        while (r.Read()) list.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),Convert.ToDecimal(r.GetDouble(3)),Convert.ToDecimal(r.GetDouble(4)),Convert.ToDecimal(r.GetDouble(5)),r.GetString(6),r.GetDouble(7),r.GetInt32(8)!=0));
        return list;
    }
    public AnalysisReport Analyze(DateOnly? from = null, DateOnly? to = null)
    {
        var documents = List().Where(d =>
            (!from.HasValue || DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", out var start) && start >= from.Value) &&
            (!to.HasValue || DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", out var end) && end <= to.Value)).ToList();
        var categories = new Dictionary<string,(decimal Amount,int Documents)>(StringComparer.OrdinalIgnoreCase);
        var items = new Dictionary<string,(decimal Quantity,decimal Amount,int Documents)>(StringComparer.OrdinalIgnoreCase);
        decimal debits = 0, credits = 0; int itemCount = 0;
        foreach (var doc in documents)
        {
            if (decimal.TryParse(doc.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
            {
                if (Intelligence.IsCredit(doc.Text)) credits += amount; else debits += amount;
                var category = Intelligence.SpendingCategory(doc.Vendor, doc.Text, doc.Category);
                categories[category] = categories.TryGetValue(category, out var current) ? (current.Amount + amount, current.Documents + 1) : (amount, 1);
            }
            foreach (var item in LineItems(doc.Id))
            {
                itemCount++;
                var key = item.Description.Trim();
                items[key] = items.TryGetValue(key, out var current) ? (current.Quantity + item.Quantity, current.Amount + item.Total, current.Documents + 1) : (item.Quantity, item.Total, 1);
            }
        }
        var total = categories.Values.Sum(x => x.Amount);
        return new(debits, credits, documents.Count, itemCount,
            categories.OrderByDescending(x => x.Value.Amount).Select(x => new AnalysisCategory(x.Key,x.Value.Amount,x.Value.Documents,total == 0 ? 0 : (double)(x.Value.Amount / total * 100))).ToList(),
            items.OrderByDescending(x => x.Value.Amount).Take(30).Select(x => new AnalysisItem(x.Key,x.Value.Quantity,x.Value.Amount,x.Value.Documents)).ToList());
    }
    public List<string> ListUserFolders()
    {
        var root = Resolve("Folders");
        if (!Directory.Exists(root)) return ["Folders"];
        return ["Folders", ..Directory.GetDirectories(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Root, path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)];
    }
    public string CreateUserFolder(string relativeFolder)
    {
        var normalized = NormalizeUserFolder(relativeFolder);
        Directory.CreateDirectory(Resolve(normalized));
        return normalized;
    }
    static string NormalizeUserFolder(string relativeFolder)
    {
        var value = relativeFolder.Trim().Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (value.Length == 0) throw new ArgumentException("Enter a folder name.");
        var parts = value.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("Folders", StringComparison.OrdinalIgnoreCase)) parts = ["Folders", ..parts];
        if (parts.Any(part => part is "." or ".." || string.IsNullOrWhiteSpace(part))) throw new ArgumentException("Folder names cannot contain . or ...");
        return Path.Combine(parts.Select(part => SafeName(part)).ToArray());
    }
    public FiledDocument MoveDocument(FiledDocument old, string relativeFolder)
    {
        var folder = NormalizeUserFolder(relativeFolder);
        var from = Resolve(old.RelativePath);
        var to = Resolve(Path.Combine(folder, Path.GetFileName(old.RelativePath)));
        if (!File.Exists(from)) throw new FileNotFoundException("The document PDF was not found.", from);
        if (string.Equals(from, to, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return old;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, false);
        var next = old with { RelativePath = Path.GetRelativePath(Root, to) };
        try
        {
            using var conn = Connect(); using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE documents SET path=$path WHERE id=$id AND path=$oldpath";
            cmd.Parameters.AddWithValue("$path", next.RelativePath); cmd.Parameters.AddWithValue("$id", old.Id); cmd.Parameters.AddWithValue("$oldpath", old.RelativePath);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Document changed or was removed; refresh the library.");
        }
        catch { try { File.Delete(to); } catch { } throw; }
        try { File.Delete(from); } catch { }
        return next;
    }
    public FiledDocument Approve(FiledDocument old, string vendor, string category, string date, string amount)
    {
        Validate(category,date,amount, categories);
        string relative = NewPath(old.Id,vendor,category,date,amount,false);
        string from = Resolve(old.RelativePath), to = Resolve(relative);
        bool moved = !string.Equals(from,to,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal);
        if (moved)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from,to,false);
        }
        var next = old with {Vendor=vendor.Trim(), Category=category, Date=date, Amount=amount, RelativePath=relative, NeedsReview=false, Reason="Confirmed by user"};
        try
        {
            using var conn = Connect(); using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE documents SET vendor=$vendor,category=$category,docdate=$date,amount=$amount,path=$path,review=$review,reason=$reason WHERE id=$id AND path=$oldpath";
            Bind(cmd,next); cmd.Parameters.AddWithValue("$oldpath",old.RelativePath);
            if (cmd.ExecuteNonQuery()!=1) throw new InvalidOperationException("Document changed or was removed; refresh the library.");
        }
        catch { if (moved) File.Delete(to); throw; }
        // The index already points to a complete copy. If the original cannot be removed, retain it rather than risk data loss.
        if (moved) { try { File.Delete(from); } catch { } }
        return next;
    }
}
