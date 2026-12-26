using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReceiptCabinet.Core;

internal static class ReleaseAndSupportTests
{
    static ReleaseInfo? Parse(string json,Version? current=null)
    {
        using var doc=JsonDocument.Parse(json);
        return ReleaseUpdates.ParseRelease(GithubRepository.Parse("example/receiptcabinet"),current??new Version(0,2,0),doc.RootElement);
    }
    static string ReleaseJson(string tag="v0.3.0",string? digest=null,long size=123,string? url=null,bool pre=false,bool draft=false)
    {
        digest??="sha256:"+new string('a',64);
        url??=$"https://github.com/example/receiptcabinet/releases/download/{tag}/ReceiptCabinet-Windows-x64.zip";
        return JsonSerializer.Serialize(new{tag_name=tag,prerelease=pre,draft,assets=new[]{new{name="ReceiptCabinet-Windows-x64.zip",browser_download_url=url,digest,size}}});
    }
    static bool Throws(Action action) {try{action();return false;}catch{return true;}}
    static async Task<bool> ThrowsAsync(Func<Task> action) {try{await action();return false;}catch{return true;}}
    public static async Task Run(Action<bool,string> assert)
    {
        var oldSettings=JsonSerializer.Deserialize<CabinetSettings>("{\"ArchiveRoot\":\"old archive\",\"TesseractPath\":\"old OCR\",\"Language\":\"eng\"}")!;
        assert(oldSettings.ArchiveRoot=="old archive"&&oldSettings.TesseractPath=="old OCR"&&!oldSettings.AutoCheckUpdates,"v0.1 settings survive upgrade; startup checks remain opt-in");
        assert(BuildInfo.VersionText=="0.2.0"||BuildInfo.Version>=new Version(0,2,0),"Release assembly version is set");
        assert(GithubRepository.Parse("https://github.com/example/receiptcabinet.git").Slug=="example/receiptcabinet","Canonical GitHub repo parsing");
        assert(Throws(()=>GithubRepository.Parse("https://attacker.test/example/repo"))&&Throws(()=>GithubRepository.Parse("https://github.com/example/repo?token=secret")),"Reject non-GitHub and token-bearing repository URLs");
        assert(Parse(ReleaseJson("v0.2.0")) is null&&Parse(ReleaseJson("v0.1.9")) is null,"Never offer same or older versions");
        assert(Parse(ReleaseJson("v0.10.0"))?.Version==new Version(0,10,0),"Numeric version comparison, not lexical");
        assert(Parse(ReleaseJson(pre:true)) is null&&Parse(ReleaseJson(draft:true)) is null,"Ignore prerelease and draft releases");
        assert(Parse(ReleaseJson())?.CanInstall==true,"Stable release with matching asset and SHA-256 is installable");
        assert(Parse(ReleaseJson(digest:""))?.CanInstall==false,"Missing digest requires manual release review");
        assert(Parse(ReleaseJson(url:"https://github.com/other/repo/releases/download/v0.3.0/ReceiptCabinet-Windows-x64.zip"))?.CanInstall==false,"Reject cross-repository download URL");
        assert(Parse(ReleaseJson(url:"https://evil.test/ReceiptCabinet-Windows-x64.zip"))?.CanInstall==false,"Reject non-GitHub asset");
        assert(Parse(ReleaseJson(size:ReleaseUpdates.MaxAssetBytes+1))?.CanInstall==false,"Reject oversized advertised download");
        assert(Throws(()=>Parse(ReleaseJson("v0.3.0-beta"))),"Reject nonstable tag format");

        using(var http=new HttpClient(new FakeHandler((req)=>{
            if(req.RequestUri!.AbsoluteUri!="https://api.github.com/repos/example/receiptcabinet/releases/latest")throw new Exception("Wrong API URL");
            if(!req.Headers.UserAgent.Any())throw new Exception("No User-Agent");
            return new(HttpStatusCode.OK){Content=new StringContent(ReleaseJson())};
        })))
        using(var checker=new ReleaseUpdates(http))
        {
            assert((await checker.CheckAsync(GithubRepository.Parse("example/receiptcabinet"),new Version(0,2,0),CancellationToken.None))?.CanInstall==true,"Mocked GitHub HTTP request discovers update");
        }
        using(var http=new HttpClient(new FakeHandler(_=>new(HttpStatusCode.NotFound))))
        using(var checker=new ReleaseUpdates(http))
            assert(await ThrowsAsync(()=>checker.CheckAsync(GithubRepository.Parse("example/receiptcabinet"),new Version(0,2,0),CancellationToken.None)),"No release is handled as a recoverable update-check failure");

        var root=Path.Combine(Path.GetTempPath(),"ReceiptCabinet-UpdateTests-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bytes=Encoding.UTF8.GetBytes("synthetic update bytes");
            var digest=Convert.ToHexString(SHA256.HashData(bytes));
            var rel=Parse(ReleaseJson(digest:"sha256:"+digest,size:bytes.Length))!;
            using(var http=new HttpClient(new FakeHandler(_=>new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)})))
            using(var checker=new ReleaseUpdates(http))
            {
                string target=Path.Combine(root,"download.zip");
                await checker.DownloadAsync(rel,target,null,CancellationToken.None);
                assert(File.ReadAllBytes(target).SequenceEqual(bytes),"Download checks exact size and SHA-256");
                await File.WriteAllTextAsync(target,"tampered");
                assert(await ThrowsAsync(()=>ReleaseUpdates.VerifyFileAsync(target,rel,CancellationToken.None)),"Tampered download fails verification");
                string bad=Path.Combine(root,"bad.zip");
                assert(await ThrowsAsync(()=>checker.DownloadAsync(rel with {Sha256=new string('f',64)},bad,null,CancellationToken.None))&&!File.Exists(bad),"Incorrect digest deletes unverified file");
            }
            using(var http=new HttpClient(new FakeHandler(_=>{
                var result=new HttpResponseMessage(HttpStatusCode.Redirect);
                result.Headers.Location=new Uri("https://evil.test/redirect.zip");return result;
            })))
            using(var checker=new ReleaseUpdates(http))
                assert(await ThrowsAsync(()=>checker.DownloadAsync(rel,Path.Combine(root,"redirect.zip"),null,CancellationToken.None)),"Blocked redirect to untrusted host");

            string MakeZip(string name,params (string Name,string Data)[] entries)
            {
                var path=Path.Combine(root,name);
                using(var zip=ZipFile.Open(path,ZipArchiveMode.Create))
                    foreach(var e in entries){using var writer=new StreamWriter(zip.CreateEntry(e.Name).Open());writer.Write(e.Data);}
                return path;
            }
            var version=new Version(0,3,0);
            string versions=Path.Combine(root,"versions");
            var previous=Path.Combine(versions,"0.2.0");
            Directory.CreateDirectory(previous); File.WriteAllText(Path.Combine(previous,"old.txt"),"old binary");
            var archive=Path.Combine(root,"archive");Directory.CreateDirectory(archive);File.WriteAllText(Path.Combine(archive,"private.txt"),"private data");
            var valid=MakeZip("valid.zip",("app/receiptcabinet-version.txt","0.3.0"),("app/ReceiptCabinet.exe","fixture"),("app/ReceiptCabinet.dll","fixture"),("app/coreclr.dll","fixture"),("README.md","notes"));
            string installed=ReleaseUpdates.StagePackage(valid,version,versions,CancellationToken.None);
            assert(File.Exists(installed)&&File.Exists(Path.Combine(previous,"old.txt"))&&File.ReadAllText(Path.Combine(archive,"private.txt"))=="private data","Versioned install leaves previous version and archive untouched");
            var retry=ReleaseUpdates.StagePackage(valid,version,versions,CancellationToken.None);
            assert(retry!=installed&&File.Exists(installed),"Retry stages another copy without overwriting");
            var unsafeZip=MakeZip("unsafe.zip",("app/../../escape.txt","bad"));
            assert(Throws(()=>ReleaseUpdates.StagePackage(unsafeZip,new Version(0,4,0),versions,CancellationToken.None))&&!File.Exists(Path.Combine(root,"escape.txt")),"ZIP traversal rejected without writing outside staging");
            var unsafeWindows=MakeZip("unsafeWindows.zip",("app/CON.txt","bad"));
            assert(Throws(()=>ReleaseUpdates.StagePackage(unsafeWindows,new Version(0,4,0),versions,CancellationToken.None)),"Windows reserved filenames rejected");
            var duplicate=MakeZip("dup.zip",("app/Title.dll","one"),("app/title.dll","two"));
            assert(Throws(()=>ReleaseUpdates.StagePackage(duplicate,new Version(0,4,0),versions,CancellationToken.None)),"Case-colliding files rejected");
            assert(Throws(()=>ReleaseUpdates.StagePackage(valid,new Version(0,4,0),versions,CancellationToken.None))&&!Directory.Exists(Path.Combine(versions,"0.4.0")),"Wrong version marker fails without installing");
            assert(!Directory.GetDirectories(versions,".stage-*").Any(),"Failed installs remove staging directories");

            var log=Path.Combine(root,"support.json");
            var diagnostics=new SupportDiagnostics(log);
            diagnostics.Record(SupportOperation.Scan,new InvalidOperationException("Scanner rejected WIA property 6147 value 200. C:\\Users\\Person\\Tax Receipt.pdf SECRET OCR TEXT"));
            diagnostics.Record(SupportOperation.Scan,new Exception("The user requested a scan and there are no documents left in the document feeder."));
            assert(diagnostics.Events[0].Issue==SupportIssue.ResolutionRejected&&diagnostics.Events[1].Issue==SupportIssue.PaperEmpty,"Scanner regressions generate controlled diagnostic codes");
            var persisted=new SupportDiagnostics(log);
            assert(persisted.Events.Count==2&&!File.ReadAllText(log).Contains("SECRET")&&!File.ReadAllText(log).Contains("Person"),"Persistent diagnostics exclude raw errors, paths and OCR");
            assert(!persisted.BuildReport("Problem",false).Contains("ResolutionRejected"),"Diagnostics opt-in defaults to no event history");
            string report=persisted.BuildReport("Scanning failed",true,"Flatbed",300);
            assert(report.Contains("ResolutionRejected")&&report.Contains("Flatbed")&&!report.Contains("SECRET")&&!report.Contains("Person"),"Opted-in report uses safe technical fields only");
            assert(SupportDiagnostics.ValidateEmail("developer@example.com")=="developer@example.com"&&Throws(()=>SupportDiagnostics.ValidateEmail("one@example.com, two@example.com")),"Support recipient restricted to one email address");
            var mail=SupportDiagnostics.Mailto("developer@example.com","Test & body?\nSecond line");
            assert(mail.AbsoluteUri.Contains("developer@example.com")&&mail.AbsoluteUri.Contains("%26")&&!mail.AbsoluteUri.Contains("attachment"),"Mailto creates an encoded draft with no attachment");
            persisted.Clear();assert(persisted.Events.Count==0&&!File.Exists(log),"Clear diagnostics removes stored technical log");
        }
        finally{Directory.Delete(root,true);}
    }
    sealed class FakeHandler(Func<HttpRequestMessage,HttpResponseMessage> callback):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>Task.FromResult(callback(request));
    }
}
