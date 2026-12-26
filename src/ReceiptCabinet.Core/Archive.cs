using System.Globalization;
using Microsoft.Data.Sqlite;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace ReceiptCabinet.Core;

public sealed class Archive
{
    public string Root { get; }
    readonly string database;
    public Archive(string root)
    {
        Root = Path.GetFullPath(root);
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
            created TEXT NOT NULL, source TEXT NOT NULL, reason TEXT NOT NULL
          ); CREATE INDEX IF NOT EXISTS documents_review ON documents(review);
          """;
        cmd.ExecuteNonQuery();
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
    public static void Validate(string category, string date, string amount)
    {
        if (!Intelligence.Categories.Contains(category)) throw new ArgumentException("Select a valid category.");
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
        string folder = review ? Path.Combine("Needs Review", year) : Path.Combine(year, category, v);
        string file = $"{(date.Length > 0 ? date : "Undated")}_{v}{(amount.Length > 0 ? "_" + SafeName(amount) : "")}_{id[..8]}.pdf";
        return Path.Combine(folder, file);
    }
    public FiledDocument FileDraft(DocumentDraft draft, string sourceDirectory)
    {
        Validate(draft.Category, draft.Date, draft.Amount);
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
                draft.NeedsReview, DateTime.UtcNow.ToString("O"), Path.GetRelativePath(Root, sourceDirectory), draft.Reason);
            try { Insert(doc); }
            catch { File.Delete(full); throw; }
            return doc;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Insert(FiledDocument d)
    {
        using var conn = Connect(); using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO documents VALUES ($id,$vendor,$category,$date,$amount,$path,$pages,$body,$review,$created,$source,$reason)";
        Bind(cmd, d); cmd.ExecuteNonQuery();
    }
    static void Bind(SqliteCommand cmd, FiledDocument d)
    {
        foreach (var (key,value) in new (string,object)[] { ("$id",d.Id),("$vendor",d.Vendor),("$category",d.Category),("$date",d.Date),("$amount",d.Amount),("$path",d.RelativePath),("$pages",d.PageCount),("$body",d.Text),("$review",d.NeedsReview?1:0),("$created",d.Created),("$source",d.SourceDirectory),("$reason",d.Reason) }) cmd.Parameters.AddWithValue(key,value);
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
        while (r.Read()) list.Add(new(r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetString(4),r.GetString(5),r.GetInt32(6),r.GetString(7),r.GetInt32(8)!=0,r.GetString(9),r.GetString(10),r.GetString(11)));
        return list;
    }
    public FiledDocument Approve(FiledDocument old, string vendor, string category, string date, string amount)
    {
        Validate(category,date,amount);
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
