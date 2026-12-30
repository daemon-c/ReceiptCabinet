using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Fonts.Inter;
using Avalonia.Threading;
using ReceiptCabinet.App;
using ReceiptCabinet.Core;

AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing=false }).UseSkia().WithInterFont().SetupWithoutStarting();
var temporaryArchive=Path.Combine(Path.GetTempPath(),"ReceiptCabinet-UI-"+Guid.NewGuid().ToString("N"));
var win = new MainWindow(new CabinetSettings { ArchiveRoot=temporaryArchive, GithubRepository="", SupportEmail="", AutoCheckUpdates=false });
win.Show();
Dispatcher.UIThread.RunJobs();
var scan = win.FindControl<ScrollViewer>("ScanView")!;
var library=win.FindControl<Grid>("LibraryView")!;
var settings=win.FindControl<ScrollViewer>("SettingsView")!;
var search=win.FindControl<ScrollViewer>("SearchView")!;
var analysis=win.FindControl<ScrollViewer>("AnalysisView")!;
var previewButton=win.FindControl<Button>("OpenPreviewButton")!;
var unfiled=win.FindControl<RadioButton>("UnfiledToggle")!;
var filed=win.FindControl<RadioButton>("FiledToggle")!;
if (!scan.IsVisible || library.IsVisible || settings.IsVisible) throw new Exception("Initial navigation incorrect");
void Click(string name)
{
    var b=win.FindControl<Button>(name)!;
    b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
}
Click("NavLibrary");
if (!library.IsVisible || scan.IsVisible) throw new Exception("Library navigation failed");
if (unfiled.IsChecked != true || filed.IsChecked == true) throw new Exception("Documents default to unfiled scope");
if (previewButton.IsEnabled) throw new Exception("Document preview should be disabled before a document is selected");
Click("NavSearch");
if (!search.IsVisible || library.IsVisible) throw new Exception("Search navigation failed");
Click("NavAnalysis");
if (!analysis.IsVisible || search.IsVisible) throw new Exception("Analysis navigation failed");
Click("NavSettings");
if (!settings.IsVisible) throw new Exception("Settings navigation failed");
Click("NavHelp");
if(!win.FindControl<ScrollViewer>("HelpView")!.IsVisible || settings.IsVisible)throw new Exception("Help navigation failed");
if(win.FindControl<CheckBox>("IncludeDiagnostics")!.IsChecked!=false)throw new Exception("Diagnostics must be opt-in");
win.FindControl<TextBox>("BugDescription")!.Text="Synthetic support report";
Click("PreviewReportButton");
if(!(win.FindControl<TextBox>("BugPreview")!.Text??"").Contains("Synthetic support report"))throw new Exception("Report preview failed");
Click("CheckUpdatesButton");
if(!(win.FindControl<TextBlock>("UpdateResult")!.Text??"").Contains("Settings first"))throw new Exception("Missing repo validation failed");
if(args.Length>0)
{
    Directory.CreateDirectory(args[0]);
    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
    using var helpFrame=win.CaptureRenderedFrame();
    helpFrame?.Save(Path.Combine(args[0],"help.png"));
    Click("NavSettings");
    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
    using var settingsFrame=win.CaptureRenderedFrame();
    settingsFrame?.Save(Path.Combine(args[0],"settings.png"));
}
Click("NavScan");
if((win.FindControl<ComboBox>("ScanMode")!.SelectedItem as ComboBoxItem)?.Content?.ToString()!="Flatbed" || win.FindControl<ComboBox>("ScanDpi")!.SelectedIndex!=0)throw new Exception("Flatbed at 300 dpi must remain default");
if (!scan.IsVisible) throw new Exception("Scan navigation failed");
Console.WriteLine("PASS: Avalonia window loads and all five navigation panels, flatbed defaults, and support preview work.");
if (args.Length > 0)
{
    Directory.CreateDirectory(args[0]);
    AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
    using var frame = win.CaptureRenderedFrame();
    frame?.Save(Path.Combine(args[0],"scan.png"));
    Console.WriteLine(frame is null?"No frame captured":"Rendered UI frame.");
}
win.Close();
Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
Directory.Delete(temporaryArchive, true);
