using System.Diagnostics;
using System.Runtime.InteropServices;
using ReceiptCabinet.Core;

namespace ReceiptCabinet.App;

public static class WindowsInstall
{
    public static bool Supported => OperatingSystem.IsWindows()&&RuntimeInformation.ProcessArchitecture==Architecture.X64;
    public static async Task<string> InstallAsync(ReleaseUpdates client,ReleaseInfo release,IProgress<string>? progress,CancellationToken token)
    {
        if(!Supported)throw new PlatformNotSupportedException("In-app installation is available on Windows x64.");
        string temp=Path.Combine(Path.GetTempPath(),"ReceiptCabinet-update-"+Guid.NewGuid().ToString("N")+".zip");
        try
        {
            await client.DownloadAsync(release,temp,progress,token);
            progress?.Report("Verifying and staging the new version…");
            var versions=Path.Combine(BuildInfo.LocalData,"Versions");
            return await Task.Run(()=>ReleaseUpdates.StagePackage(temp,release.Version,versions,token),token);
        }
        finally{try{File.Delete(temp);}catch{}}
    }
    public static async Task CreateShortcutAsync(string executable,CancellationToken token)
    {
        var powershell=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
        await OcrPipeline.RunAsync(powershell,["-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",
            Path.Combine(AppContext.BaseDirectory,"Scripts","CreateShortcut.ps1"),"-Executable",executable],token);
    }
    public static void Launch(string executable)
    {
        using var process=Process.Start(new ProcessStartInfo(executable){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(executable)!}) 
            ?? throw new InvalidOperationException("Could not start the new version.");
    }
}
