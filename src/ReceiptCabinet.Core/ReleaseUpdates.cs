using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ReceiptCabinet.Core;

public static class BuildInfo
{
    public static Version Version => typeof(BuildInfo).Assembly.GetName().Version is { } v ? new Version(v.Major,v.Minor,v.Build) : new Version(0,0,0);
    public static string VersionText => Version.ToString(3);
    public static string LocalData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReceiptCabinet");
    public static Version ParseVersion(string tag)
    {
        if (!Regex.IsMatch(tag, @"^v?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$") ||
            !System.Version.TryParse(tag.TrimStart('v'),out var v)) throw new FormatException("Expected a stable version tag such as v0.2.0.");
        return v;
    }
    public static string DeploymentDefault(string key)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"deployment.json")));
            return json.RootElement.TryGetProperty(key,out var item) ? item.GetString() ?? "" : "";
        }
        catch { return ""; }
    }
}

public record GithubRepository(string Owner,string Name)
{
    public string Slug => $"{Owner}/{Name}";
    public Uri LatestApi => new($"https://api.github.com/repos/{Slug}/releases/latest");
    public Uri Releases => new($"https://github.com/{Slug}/releases");
    public static GithubRepository Parse(string value)
    {
        var s = value.Trim().TrimEnd('/');
        if (Uri.TryCreate(s,UriKind.Absolute,out var uri))
        {
            if (uri.Scheme != "https" || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo.Length!=0 || uri.Query.Length!=0 || uri.Fragment.Length!=0)
                throw new ArgumentException("Use a public GitHub repository URL or owner/repository.");
            s=uri.AbsolutePath.Trim('/');
        }
        if (s.EndsWith(".git",StringComparison.OrdinalIgnoreCase)) s=s[..^4];
        var parts=s.Split('/');
        if(parts.Length!=2 || !Regex.IsMatch(parts[0],@"^[A-Za-z0-9][A-Za-z0-9-]{0,38}$") ||
           !Regex.IsMatch(parts[1],@"^[A-Za-z0-9_.-]{1,100}$") || parts[1] is "." or "..")
            throw new ArgumentException("Enter the GitHub repository as owner/repository.");
        return new(parts[0],parts[1]);
    }
}
public record ReleaseInfo(Version Version, Uri ReleasePage, Uri? Asset, string? Sha256, long Size)
{
    public bool CanInstall => Asset is not null && Sha256 is not null && Size>0 && Size<=ReleaseUpdates.MaxAssetBytes;
}

public sealed class ReleaseUpdates : IDisposable
{
    public const long MaxAssetBytes = 250L*1024*1024;
    const long MaxExpandedBytes = 650L*1024*1024;
    readonly HttpClient http;
    readonly bool owns;
    public ReleaseUpdates(HttpClient? client=null)
    {
        owns=client is null;
        http=client ?? new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromMinutes(3)};
    }
    public void Dispose(){if(owns)http.Dispose();}
    static HttpRequestMessage Request(Uri uri)
    {
        var req=new HttpRequestMessage(HttpMethod.Get,uri);
        req.Headers.UserAgent.ParseAdd("ReceiptCabinet/"+BuildInfo.VersionText);
        return req;
    }
    public async Task<ReleaseInfo?> CheckAsync(GithubRepository repo, Version installed, CancellationToken token)
    {
        using var req=Request(repo.LatestApi);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
        if(response.StatusCode==HttpStatusCode.NotFound) throw new InvalidOperationException("No public non-prerelease GitHub Release was found. Check the repository and publish a release.");
        if(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new InvalidOperationException("GitHub update checks are rate limited. Try again later.");
        response.EnsureSuccessStatusCode();
        // JSON metadata is bounded, never interpreted as executable code.
        using var stream=await response.Content.ReadAsStreamAsync(token);
        using var memory=new MemoryStream();
        await CopyBoundedAsync(stream,memory,2*1024*1024,token);
        memory.Position=0;
        using var json=await JsonDocument.ParseAsync(memory,cancellationToken:token);
        return ParseRelease(repo,installed,json.RootElement);
    }
    public static ReleaseInfo? ParseRelease(GithubRepository repo,Version installed,JsonElement root)
    {
        if ((root.TryGetProperty("draft",out var d)&&d.GetBoolean()) || (root.TryGetProperty("prerelease",out var p)&&p.GetBoolean())) return null;
        var tag=root.GetProperty("tag_name").GetString() ?? "";
        var version=BuildInfo.ParseVersion(tag);
        if(version<=installed)return null;
        var releasePage=new Uri($"https://github.com/{repo.Slug}/releases/tag/{Uri.EscapeDataString(tag)}");
        Uri? url=null; string? digest=null; long size=0;
        if(root.TryGetProperty("assets",out var assets))
        foreach(var a in assets.EnumerateArray())
        {
            var name=a.GetProperty("name").GetString() ?? "";
            if(name!="ReceiptCabinet-Windows-x64.zip" && name!=$"ReceiptCabinet-Windows-x64-v{version.ToString(3)}.zip")continue;
            if(!a.TryGetProperty("browser_download_url",out var u)||!Uri.TryCreate(u.GetString(),UriKind.Absolute,out var candidate))continue;
            var expected=$"/{repo.Slug}/releases/download/{tag}/{name}";
            if(candidate.Scheme!="https"||candidate.Host!="github.com"||!candidate.IsDefaultPort||candidate.UserInfo.Length!=0||
               candidate.Query.Length!=0||candidate.Fragment.Length!=0||!Uri.UnescapeDataString(candidate.AbsolutePath).Equals(expected,StringComparison.OrdinalIgnoreCase))continue;
            if(!a.TryGetProperty("size",out var z)||!z.TryGetInt64(out var bytes)||bytes<=0||bytes>MaxAssetBytes)continue;
            if(!a.TryGetProperty("digest",out var h)||h.ValueKind!=JsonValueKind.String)continue;
            var sha=h.GetString() ?? "";
            if(!Regex.IsMatch(sha,@"^sha256:[0-9a-fA-F]{64}$"))continue;
            url=candidate; digest=sha[7..]; size=bytes; break;
        }
        return new(version,releasePage,url,digest,size);
    }
    static bool TrustedDownload(Uri uri) => uri.Scheme=="https"&&uri.IsDefaultPort&&uri.UserInfo.Length==0&&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    public async Task DownloadAsync(ReleaseInfo release,string destination,IProgress<string>? progress,CancellationToken token)
    {
        if(!release.CanInstall || !TrustedDownload(release.Asset!))throw new InvalidOperationException("This release has no verified Windows package.");
        var uri=release.Asset!;
        HttpResponseMessage? response=null;
        bool created=false;
        try
        {
            for(int redirects=0;redirects<6;redirects++)
            {
                using var req=Request(uri);
                response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
                if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    var location=response.Headers.Location;
                    response.Dispose();response=null;
                    if(location is null)throw new InvalidDataException("Update redirect missing location.");
                    uri=location.IsAbsoluteUri?location:new Uri(uri,location);
                    if(!TrustedDownload(uri))throw new InvalidDataException("Update redirect was not a trusted GitHub download host.");
                    continue;
                }
                break;
            }
            if(response is null)throw new InvalidDataException("Too many update redirects.");
            response.EnsureSuccessStatusCode();
            if(response.Content.Headers.ContentLength is long len && len!=release.Size)throw new InvalidDataException("Download size did not match the release.");
            using(var input=await response.Content.ReadAsStreamAsync(token))
            using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created=true;
                await CopyBoundedAsync(input,output,release.Size,token,progress);
            }
            await VerifyFileAsync(destination,release,token);
        }
        catch{if(created)try{File.Delete(destination);}catch{}throw;}
        finally{response?.Dispose();}
    }
    static async Task CopyBoundedAsync(Stream input,Stream output,long limit,CancellationToken token,IProgress<string>? progress=null)
    {
        byte[] buffer=new byte[65536];long total=0,last=-1;
        while(true)
        {
            int n=await input.ReadAsync(buffer.AsMemory(),token); if(n==0)break;
            total+=n;if(total>limit)throw new InvalidDataException("Download exceeded its expected size.");
            await output.WriteAsync(buffer.AsMemory(0,n),token);
            if(progress is not null&&total/(1024*1024)!=last){last=total/(1024*1024);progress.Report($"Downloading update… {total*100/limit}%");}
        }
    }
    public static async Task VerifyFileAsync(string path, ReleaseInfo release,CancellationToken token)
    {
        if(!release.CanInstall || new FileInfo(path).Length!=release.Size)throw new InvalidDataException("Update size verification failed.");
        using var f=File.OpenRead(path);
        var actual=Convert.ToHexString(await SHA256.HashDataAsync(f,token));
        if(!actual.Equals(release.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Update SHA-256 verification failed. Nothing was installed.");
    }
    // Extract only after all archive entries pass structural validation. The actual install
    // directory is versioned and never overwrites the running version or document archive.
    public static string StagePackage(string zipPath,Version version,string versionsRoot,CancellationToken token)
    {
        Directory.CreateDirectory(versionsRoot);
        var final=Path.Combine(versionsRoot,version.ToString(3));
        if(Directory.Exists(final))final=Path.Combine(versionsRoot,version.ToString(3)+"-"+Guid.NewGuid().ToString("N")[..8]);
        var stage=Path.Combine(versionsRoot,".stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            using var zip=ZipFile.OpenRead(zipPath);
            if(zip.Entries.Count>10000)throw new InvalidDataException("Update contains too many files.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach(var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var name=entry.FullName.Replace('\\','/');
                if(name.Length>240||name.StartsWith('/')||name.Contains(':')||name.Any(char.IsControl))throw new InvalidDataException("Unsafe update entry.");
                var parts=name.TrimEnd('/').Split('/');
                if(parts.Any(p=>p.Length==0||p is "." or ".."||p.EndsWith('.')||p.EndsWith(' ')||p.IndexOfAny(['<','>','"','|','?','*'])>=0||
                    Regex.IsMatch(p.Split('.')[0],@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$",RegexOptions.IgnoreCase)))throw new InvalidDataException("Unsafe update path.");
                if(!seen.Add(name.TrimEnd('/')))throw new InvalidDataException("Duplicate update path.");
                int mode=(entry.ExternalAttributes>>16)&0xF000;
                if(mode==0xA000||((entry.ExternalAttributes&0x400)!=0))throw new InvalidDataException("Links are not allowed in updates.");
                if(entry.Length<0||entry.Length>MaxExpandedBytes-total)throw new InvalidDataException("Update exceeds extraction limit.");
                total+=entry.Length;
            }
            foreach(var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var name=entry.FullName.Replace('\\','/');
                if(!name.StartsWith("app/",StringComparison.Ordinal)||name=="app/")continue;
                var relative=name[4..].TrimEnd('/');
                var target=Path.GetFullPath(Path.Combine(stage,relative.Replace('/',Path.DirectorySeparatorChar)));
                if(!target.StartsWith(Path.GetFullPath(stage)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Update path escaped staging.");
                if(name.EndsWith('/')){Directory.CreateDirectory(target);continue;}
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input=entry.Open();
                using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                CopyBoundedAsync(input,output,entry.Length,token).GetAwaiter().GetResult();
                if(output.Length!=entry.Length)throw new InvalidDataException("Incomplete update entry.");
            }
            var marker=Path.Combine(stage,"receiptcabinet-version.txt");
            if(!File.Exists(marker)||new FileInfo(marker).Length>128||File.ReadAllText(marker).Trim()!=version.ToString(3)||
                !File.Exists(Path.Combine(stage,"ReceiptCabinet.exe"))||!File.Exists(Path.Combine(stage,"ReceiptCabinet.dll"))||!File.Exists(Path.Combine(stage,"coreclr.dll")))
                throw new InvalidDataException("Update is not a complete Receipt Cabinet package or has the wrong version marker.");
            token.ThrowIfCancellationRequested();
            Directory.Move(stage,final);
            return Path.Combine(final,"ReceiptCabinet.exe");
        }
        catch{try{Directory.Delete(stage,true);}catch{}throw;}
    }
}
