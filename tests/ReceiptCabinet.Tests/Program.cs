using ReceiptCabinet.Core;
using Microsoft.Data.Sqlite;
using PdfSharp.Pdf.IO;

if(args.Length==3&&args[0]=="--verify-package")
{
    var root=Path.Combine(Path.GetTempPath(),"ReceiptCabinet-Package-"+Guid.NewGuid().ToString("N"));
    try
    {
        var version=BuildInfo.ParseVersion(args[2]);
        string exe=ReleaseUpdates.StagePackage(args[1],version,root,CancellationToken.None);
        var dll=Path.Combine(Path.GetDirectoryName(exe)!,"ReceiptCabinet.dll");
        var assembly=System.Reflection.AssemblyName.GetAssemblyName(dll).Version!;
        if(new Version(assembly.Major,assembly.Minor,assembly.Build)!=version)throw new Exception("Packaged assembly version does not match release");
        if(!File.Exists(Path.Combine(Path.GetDirectoryName(exe)!,"Scripts","Wia.ps1"))||
           !File.Exists(Path.Combine(Path.GetDirectoryName(exe)!,"Scripts","CreateShortcut.ps1")))throw new Exception("Scanner/shortcut script missing");
        Console.WriteLine("PASS: Actual release ZIP stages safely and assembly version and scripts match.");
    }
    finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    return;
}
int passed=0;
void Assert(bool condition, string label)
{
    if (!condition) throw new Exception("FAIL: " + label);
    Console.WriteLine("PASS: " + label); passed++;
}
ScannedPage P(int n,string text,bool blank=false) => new(n,"","",text,blank);
var receipt = "Walmart\nReceipt\n12/25/2026\nSubtotal 24.00\nTOTAL $26.13";
var invoice1 = "Northwind Supplies\nInvoice #123\n12/24/2026\nPage 1 of 2\nItem details";
var invoice2 = "Northwind Supplies\nPage 2 of 2\nAmount due $55.00";
var drafts = Intelligence.Group([P(1,receipt),P(2,"",true),P(3,invoice1),P(4,invoice2)]);
Assert(drafts.Count==2,"Blank separator and explicit page numbers form two documents");
Assert(drafts[0].Vendor=="Walmart" && drafts[0].Category=="Receipts" && drafts[0].Amount=="26.13" && drafts[0].Date=="2026-12-25","Receipt metadata extraction");
Assert(drafts[1].Pages.Count==2 && drafts[1].Category=="Invoices" && drafts[1].Amount=="55.00" && !drafts[1].NeedsReview,"Numbered invoice continuation");
var uncertain=Intelligence.Group([P(1,"ACME\n12/01/2026\nHello"),P(2,"Something unfamiliar")]);
Assert(uncertain.Count==1 && uncertain[0].NeedsReview,"Ambiguous boundary retained for review");
var consecutive=Intelligence.Group([P(1,receipt),P(2,"Target\nReceipt\n12/25/2026\nTOTAL 9.99")]);
Assert(consecutive.Count==2,"Consecutive receipts with ending/new sender split");
Assert(Archive.SafeName("CON")=="_CON" && !Archive.SafeName("../bad/thing").Contains('/'),"Windows-safe folder naming");
Assert(Intelligence.CategoriesFor(["Travel"]).First()==Intelligence.DefineCategory && Intelligence.CategoriesFor(["Travel"]).Contains("Travel"),"Custom category appears after define option");
Archive.Validate("Travel","","",["Travel"]);
var items=Intelligence.ExtractLineItems("Market\n8 Tomatoes 1.25 10.00\nMilk 3.49\nSubtotal 13.49\nTotal 13.49");
Assert(items.Count==2 && items[0].Quantity==8 && items[0].Total==10.00m && items[0].Category=="Groceries","Receipt line-item quantity and price extraction");
bool invalid=false; try { Archive.Validate("Receipts","2026-02-30","2.00"); } catch (ArgumentException) {invalid=true;}
Assert(invalid,"Invalid calendar date rejected");
if (args.Length > 0)
{
    var root=Path.Combine(Path.GetTempPath(),"ReceiptCabinet-Tests-"+Guid.NewGuid().ToString("N"));
    try
    {
        var archive=new Archive(root);
        var settings=new CabinetSettings {ArchiveRoot=root};
        var images=Directory.GetFiles(args[0]).Where(OcrPipeline.IsSupported).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
        var batch=await OcrPipeline.ProcessAsync(images,settings,new Progress<string>(Console.WriteLine),CancellationToken.None);
        Assert(batch.BlankPages==1,"Real OCR pipeline identifies blank image");
        Assert(batch.Documents.Count==3,"Real OCR separates receipt, two-page invoice and uncertain image");
        Assert(batch.Documents[1].Pages.Count==2,"Real OCR preserves numbered multi-page invoice");
        Assert(Directory.GetFiles(batch.SourceDirectory).Length==images.Length,"All original scans preserved");
        var docs=batch.Documents.Select(x=>archive.FileDraft(x,batch.SourceDirectory)).ToArray();
        Assert(docs.Length==3 && archive.List().Count==3 && docs.Select(d=>d.PreviewSource).Distinct(StringComparer.OrdinalIgnoreCase).Count()==3 && docs.All(d=>File.Exists(archive.Resolve(d.PreviewSource))),"SQLite index, PDFs and per-document preview sources persisted");
        var folder=archive.CreateUserFolder("Folders\\Household");
        var moved=archive.MoveDocument(docs[0],folder);
        Assert(moved.RelativePath.StartsWith("Folders"+Path.DirectorySeparatorChar+"Household"+Path.DirectorySeparatorChar) && File.Exists(archive.Resolve(moved.RelativePath)) && !File.Exists(archive.Resolve(docs[0].RelativePath)),"User folder creation and document move update the index");
        using(var pdf=PdfReader.Open(archive.Resolve(docs[1].RelativePath),PdfDocumentOpenMode.Import)) Assert(pdf.PageCount==2,"Merged invoice is a two-page PDF");
        Assert(archive.List("Northwind").Count==1,"Recognized-text search retrieves the invoice");
        Assert(archive.List("",true).Count==1,"Needs review contains only uncertain item");
        var reviewed=archive.Approve(docs[2],"Verified Sender","Other","2026-12-25","");
        Assert(!reviewed.NeedsReview && File.Exists(archive.Resolve(reviewed.RelativePath)) && !File.Exists(archive.Resolve(docs[2].RelativePath)),"Review approval moves PDF and updates index");
        Assert(archive.List("",true).Count==0 && archive.List("Verified Sender").Count==1,"Review state survives database refresh");
        if (args.Length > 1) { Directory.CreateDirectory(args[1]); File.Copy(archive.Resolve(docs[1].RelativePath),Path.Combine(args[1],"merged-invoice.pdf"),true); }
        batch.Cleanup();
    }
    finally { SqliteConnection.ClearAllPools(); Directory.Delete(root,true); }
}
await ReleaseAndSupportTests.Run(Assert);
Console.WriteLine($"{passed} checks passed.");
