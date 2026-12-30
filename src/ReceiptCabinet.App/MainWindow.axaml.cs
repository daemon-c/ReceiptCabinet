using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ReceiptCabinet.Core;

namespace ReceiptCabinet.App;

public partial class MainWindow : Window
{
    sealed record FolderChoice(string Path, string Name) { public override string ToString() => Name; }
    CabinetSettings settings = new();
    Archive? archive;
    ScanBatch? batch;
    DocumentDraft? draft;
    FiledDocument? document;
    CancellationTokenSource? operation;
    bool ready, selectingDraft;
    string selectedFolder = "";
    FiledDocument? searchDocument;
    bool changingCategory;
    bool changingFolders;
    Bitmap? previewBitmap;
    MemoryStream? previewStream;
    CancellationTokenSource? previewLoad;
    readonly SupportDiagnostics diagnostics;
    ReleaseInfo? availableRelease;
    bool busy => operation is not null;

    public MainWindow() : this(null) { }
    public MainWindow(CabinetSettings? settingsOverride)
    {
        InitializeComponent();
        diagnostics=new SupportDiagnostics(settingsOverride is null?null:Path.Combine(settingsOverride.ArchiveRoot,"_TestSupport","events.json"));
        try { settings = settingsOverride ?? CabinetSettings.Load(); settings.CustomCategories ??= new(); archive = new Archive(settings.ArchiveRoot, settings.CustomCategories); }
        catch (Exception ex) { Status($"Cannot load archive: {ex.Message}. Choose a valid folder in Settings."); }
        RefreshCategoryChoices();
        RootBox.Text = settings.ArchiveRoot; OcrBox.Text = settings.TesseractPath; LanguageBox.Text = settings.Language;
        RepoBox.Text=settings.GithubRepository; SupportEmailBox.Text=settings.SupportEmail; AutoUpdateBox.IsChecked=settings.AutoCheckUpdates;
        VersionLabel.Text="Installed version "+BuildInfo.VersionText;
        RefreshSupportLabels();
        ready = true;
        UpdateCounts();
        if (!OperatingSystem.IsWindows())
        {
            ScannerList.IsEnabled = ScanMode.IsEnabled = ScanDpi.IsEnabled = ScanButton.IsEnabled = RefreshScanners.IsEnabled = false;
            ScannerNote.Text = "Direct scanner access requires Windows. Import images to develop and test on this computer.";
        }
        if(settingsOverride is null)
            Opened += async (_, _) =>
            {
                if(OperatingSystem.IsWindows())await RefreshDevices();
                if(settings.AutoCheckUpdates&&!string.IsNullOrWhiteSpace(settings.GithubRepository))await CheckForUpdatesCore();
            };
        Closing += (_, e) =>
        {
            if (busy) { e.Cancel = true; operation?.Cancel(); Status("Cancelling. Close the window when the operation finishes."); }
            else { try { batch?.Cleanup(); } catch {} previewLoad?.Cancel(); previewBitmap?.Dispose(); previewStream?.Dispose(); }
        };
    }

    void Status(string text) => StatusText.Text = text;
    Archive CurrentArchive => archive ?? throw new InvalidOperationException("Choose a valid archive location in Settings.");
    void NavigateScan(object? s, RoutedEventArgs e) => Navigate("scan");
    void NavigateLibrary(object? s, RoutedEventArgs e) => Navigate("library");
    void NavigateSearch(object? s, RoutedEventArgs e) => Navigate("search");
    void NavigateAnalysis(object? s, RoutedEventArgs e) => Navigate("analysis");
    void NavigateSettings(object? s, RoutedEventArgs e) => Navigate("settings");
    void NavigateHelp(object? s, RoutedEventArgs e) => Navigate("help");
    void Navigate(string target)
    {
        if (busy) return;
        ScanView.IsVisible = target == "scan";
        LibraryView.IsVisible = target == "library";
        SearchView.IsVisible = target == "search";
        AnalysisView.IsVisible = target == "analysis";
        SettingsView.IsVisible = target == "settings";
        HelpView.IsVisible = target == "help";
        NavHelp.Classes.Set("active",target=="help");
        NavScan.Classes.Set("active", target == "scan");
        NavLibrary.Classes.Set("active", target == "library");
        NavSearch.Classes.Set("active", target == "search");
        NavAnalysis.Classes.Set("active", target == "analysis");
        NavSettings.Classes.Set("active", target == "settings");
        if (LibraryView.IsVisible)
        {
            LibraryHeading.Text = "Documents";
            LibraryDescription.Text = "Browse folders and review document details in one place.";
            RefreshLibrary();
        }
        if (SearchView.IsVisible) RefreshSearch();
        if (AnalysisView.IsVisible) RefreshAnalysis();
    }
    void UpdateCounts()
    {
        if (archive is null) return;
        try
        {
            var docs = archive.List();
            int count = docs.Count(d => d.NeedsReview);
            FiledCount.Text = (docs.Count - count).ToString();
            ReviewCount.Text = count.ToString();
            var recent = docs.Where(d => !d.NeedsReview).Take(4).ToList();
            RecentList.ItemsSource = recent;
            EmptyRecent.IsVisible = recent.Count == 0;
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    void SearchChanged(object? s, TextChangedEventArgs e)
    {
        if (!ready) return;
        if (LibraryView.IsVisible && s == SearchBox) RefreshLibrary();
        if (SearchView.IsVisible) RefreshSearch();
    }
    void SearchFilterChanged(object? s, SelectionChangedEventArgs e) { if (ready && SearchView.IsVisible) RefreshSearch(); }
    void AnalysisChanged(object? s, TextChangedEventArgs e) { if (ready && AnalysisView.IsVisible) RefreshAnalysis(); }
    void RefreshAnalysisButton(object? s, RoutedEventArgs e) => RefreshAnalysis();
    void DocumentScopeChanged(object? s, RoutedEventArgs e) { if (ready && LibraryView.IsVisible && selectedFolder.Length == 0) RefreshLibrary(); }
    void RefreshAnalysis()
    {
        if (archive is null) return;
        try
        {
            DateOnly? from = DateOnly.TryParseExact(AnalysisFromDate.Text?.Trim(), "yyyy-MM-dd", out var fromDate) ? fromDate : null;
            DateOnly? to = DateOnly.TryParseExact(AnalysisToDate.Text?.Trim(), "yyyy-MM-dd", out var toDate) ? toDate : null;
            var report = CurrentArchive.Analyze(from, to);
            AnalysisDebits.Text = $"${report.Debits:0.00}";
            AnalysisCredits.Text = $"${report.Credits:0.00}";
            AnalysisItemCount.Text = report.ItemCount.ToString();
            AnalysisCategoryList.ItemsSource = report.Categories;
            AnalysisItemList.ItemsSource = report.Items;
            AnalysisEmptyCategories.IsVisible = report.Categories.Count == 0;
            AnalysisEmptyItems.IsVisible = report.Items.Count == 0;
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    void RefreshCategoryChoices()
    {
        changingCategory = true;
        DraftCategory.ItemsSource = Intelligence.CategoriesFor(settings.CustomCategories);
        DocCategory.ItemsSource = Intelligence.CategoriesFor(settings.CustomCategories);
        SearchCategory.ItemsSource = new[] { "All categories" }.Concat(Intelligence.CategoriesFor(settings.CustomCategories).Skip(1)).ToArray();
        SearchCategory.SelectedIndex = 0;
        changingCategory = false;
    }
    async void CategoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ready || changingCategory || (sender as ComboBox)?.SelectedItem is not string selected || selected != Intelligence.DefineCategory) return;
        var combo = (ComboBox)sender;
        var previous = combo == DraftCategory ? draft?.Category : document?.Category;
        var category = await PromptForCategory();
        if (category is null)
        {
            changingCategory = true; combo.SelectedItem = previous ?? "Other"; changingCategory = false;
            return;
        }
        try
        {
            if (Intelligence.Categories.Contains(category, StringComparer.OrdinalIgnoreCase) || settings.CustomCategories.Contains(category, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("That category already exists.");
            if (category.Length > 50 || Regex.IsMatch(category, "[<>:\"/\\\\|?*\\x00-\\x1F]"))
                throw new ArgumentException("Use a category name of 1–50 characters without Windows file-name characters.");
            settings.CustomCategories.Add(category);
            settings.Save();
            archive = new Archive(settings.ArchiveRoot, settings.CustomCategories);
            RefreshCategoryChoices();
            combo.SelectedItem = category;
            Status($"Category '{category}' added.");
        }
        catch (Exception ex)
        {
            changingCategory = true; combo.SelectedItem = previous ?? "Other"; changingCategory = false;
            Status(ex.Message);
        }
    }
    async Task<string?> PromptForCategory()
    {
        var input = new TextBox { Watermark = "Category name", MinWidth = 300 };
        var dialog = new Window { Title = "Define your own category", Width = 390, Height = 175, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var add = new Button { Content = "Add category", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right };
        add.Click += (_, _) => dialog.Close(input.Text?.Trim());
        cancel.Click += (_, _) => dialog.Close(null);
        input.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) dialog.Close(input.Text?.Trim()); };
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
        {
            new TextBlock { Text = "Enter a category name to keep in your list." }, input,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, add } }
        }};
        return await dialog.ShowDialog<string?>(this);
    }
    void RefreshLibrary(string? select = null)
    {
        if (archive is null) return;
        try
        {
            var name = (SearchBox.Text ?? "").Trim();
            var docs = archive.List().Where(d =>
                (selectedFolder.Length > 0
                    ? string.Equals(Path.GetDirectoryName(d.RelativePath), selectedFolder, StringComparison.OrdinalIgnoreCase)
                    : (FiledToggle.IsChecked == true) == IsInUserFolder(d)) &&
                (name.Length == 0 || d.DisplayName.Contains(name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(d.RelativePath).Contains(name, StringComparison.OrdinalIgnoreCase))).ToList();
            DocumentList.ItemsSource = docs;
            LibraryCount.Text = $"{docs.Count} DOCUMENT{(docs.Count == 1 ? "" : "S")}";
            RefreshFolders();
            DocumentList.SelectedItem = select is null ? docs.FirstOrDefault() : docs.FirstOrDefault(d => d.Id == select);
            if (DocumentList.SelectedItem is null) SetDocument(null);
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    void DocumentSelected(object? s, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        SetDocument(e.AddedItems.OfType<FiledDocument>().FirstOrDefault());
    }
    void FolderSelected(object? s, SelectionChangedEventArgs e)
    {
        if (!ready || changingFolders || FolderNavigation.SelectedItem is not FolderChoice choice) return;
        selectedFolder = choice.Path;
        SearchBox.Text = "";
        RefreshLibrary();
    }
    void SetDocument(FiledDocument? value)
    {
        document = value;
        DocEditor.IsEnabled = value is not null;
        SelectedDocumentTitle.Text = value?.DisplayName ?? "Select a document";
        DocumentReason.Text = value?.Reason ?? "";
        ReviewNotice.IsVisible = value?.NeedsReview == true;
        ReviewNoticeText.Text = value is null ? "" : $"Needs review: {value.Reason}";
        DocVendor.Text = value?.Vendor ?? ""; DocCategory.SelectedItem = value?.Category;
        DocDate.Text = value?.Date ?? ""; DocAmount.Text = value?.Amount ?? "";
        DocText.Text = value?.Text ?? "";
        DocItems.ItemsSource = value is null ? null : CurrentArchive.LineItems(value.Id);
        ResetDocumentPreview(value);
        var currentFolder = value is null ? "" : Path.GetFileName(Path.GetDirectoryName(value.RelativePath) ?? "Archive root");
        DocumentFolder.Text = value is null ? "" : $"Current folder: {currentFolder}";
        changingCategory = true;
        var currentPath = value is null ? "" : Path.GetDirectoryName(value.RelativePath) ?? "Folders";
        MoveFolderList.SelectedItem = value is null ? null : MoveFolderList.Items.OfType<FolderChoice>().FirstOrDefault(f => f.Path.Equals(currentPath, StringComparison.OrdinalIgnoreCase));
        changingCategory = false;
    }
    void ResetDocumentPreview(FiledDocument? value)
    {
        previewLoad?.Cancel();
        previewLoad = value is null ? null : new CancellationTokenSource();
        previewBitmap?.Dispose(); previewBitmap = null;
        previewStream?.Dispose(); previewStream = null;
        DocumentPreview.Source = null;
        DocumentPreview.IsVisible = false;
        OpenPreviewButton.IsEnabled = value is not null;
        PreviewPageLabel.Text = "";
        PreviewUnavailable.IsVisible = true;
        PreviewUnavailable.Text = value is null ? "Select a document to load its preview." : "Loading preview…";
        if (value is not null && previewLoad is not null) _ = LoadRegularPreviewAsync(value, previewLoad.Token);
    }
    async Task LoadRegularPreviewAsync(FiledDocument value, CancellationToken token)
    {
        try
        {
            await Task.Delay(120, token);
            var source = PreviewSourcePath(value);
            if (source is null) throw new FileNotFoundException();
            var bytes = await Task.Run(() => ReceiptCabinet.Core.DocumentPreview.CropToContent(source), token);
            token.ThrowIfCancellationRequested();
            if (previewLoad is null || previewLoad.IsCancellationRequested) return;
            var stream = new MemoryStream(bytes);
            var bitmap = new Bitmap(stream);
            previewStream = stream; previewBitmap = bitmap;
            DocumentPreview.Source = bitmap;
            DocumentPreview.IsVisible = true;
            PreviewUnavailable.IsVisible = false;
            PreviewPageLabel.Text = $"Regular preview — page 1 of {value.PageCount}";
        }
        catch (OperationCanceledException) { }
        catch { PreviewUnavailable.Text = "Regular preview unavailable. Use Quick Look to try the original scan."; }
    }
    string? PreviewSourcePath(FiledDocument value)
    {
        if (archive is null) return null;
        try
        {
            var source = !string.IsNullOrWhiteSpace(value.PreviewSource) ? CurrentArchive.Resolve(value.PreviewSource) : null;
            if (source is null || !File.Exists(source))
            {
                var sourceDirectory = CurrentArchive.Resolve(value.SourceDirectory);
                source = Directory.Exists(sourceDirectory)
                    ? Directory.GetFiles(sourceDirectory).Where(OcrPipeline.IsSupported).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                    : null;
            }
            if (source is null || !File.Exists(source))
            {
                return null;
            }
            return source;
        }
        catch
        {
            return null;
        }
    }
    async void OpenQuickPreview(object? s, RoutedEventArgs e)
    {
        if (document is null) return;
        try
        {
            var source = PreviewSourcePath(document);
            if (source is null) { Status("The original scan is not available for preview."); return; }
            var stream = new MemoryStream(await File.ReadAllBytesAsync(source));
            var bitmap = new Bitmap(stream);
            var image = new Image { Source = bitmap, Stretch = Avalonia.Media.Stretch.None };
            var viewer = new ScrollViewer
            {
                Content = image,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = Avalonia.Media.Brushes.White
            };
            var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right };
            var quickLook = new Window
            {
                Title = $"Preview — {document.DisplayName}",
                Width = 1100, Height = 800,
                MinWidth = 650, MinHeight = 450,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new DockPanel { LastChildFill = true, Children = { new Border { Padding = new Thickness(12, 8), Child = close }, viewer } }
            };
            close.Click += (_, _) => quickLook.Close();
            quickLook.Closed += (_, _) => { bitmap.Dispose(); stream.Dispose(); };
            quickLook.Show(this);
        }
        catch (Exception ex) { Status($"Preview unavailable: {ex.Message}"); }
    }
    void RefreshFolders()
    {
        try
        {
            changingFolders = true;
            var folders = CurrentArchive.ListUserFolders();
            var choices = new[] { new FolderChoice("", "All documents") }.Concat(folders.Where(f => !f.Equals("Folders", StringComparison.OrdinalIgnoreCase)).Select(f => new FolderChoice(f, Path.GetFileName(f)))).ToArray();
            FolderNavigation.ItemsSource = choices;
            EmptyFolders.IsVisible = folders.Count <= 1;
            AllDocumentsScope.IsEnabled = selectedFolder.Length == 0;
            FolderNavigation.SelectedItem = choices.FirstOrDefault(c => c.Path.Equals(selectedFolder, StringComparison.OrdinalIgnoreCase));
            MoveFolderList.ItemsSource = folders.Select(f => new FolderChoice(f, Path.GetFileName(f))).ToArray();
        }
        catch (Exception ex) { Status(ex.Message); }
        finally { changingFolders = false; }
    }
    static bool IsInUserFolder(FiledDocument document)
    {
        var path = document.RelativePath.Replace('/', '\\');
        return path.StartsWith("Folders\\", StringComparison.OrdinalIgnoreCase);
    }
    async void CreateFolder(object? s, RoutedEventArgs e)
    {
        try
        {
            var name = await PromptForFolder();
            if (name is null) return;
            var folder = CurrentArchive.CreateUserFolder(name);
            NewFolderBox.Text = ""; RefreshFolders(); FolderNavigation.SelectedItem = new FolderChoice(folder, Path.GetFileName(folder)); Status($"Folder created: {Path.GetFileName(folder)}");
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    async Task<string?> PromptForFolder()
    {
        var input = new TextBox { Watermark = "Folder name or Folders\\Subfolder", MinWidth = 300 };
        var dialog = new Window { Title = "Create folder", Width = 410, Height = 175, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var create = new Button { Content = "Create folder", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Right };
        create.Click += (_, _) => dialog.Close(input.Text?.Trim());
        cancel.Click += (_, _) => dialog.Close(null);
        input.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) dialog.Close(input.Text?.Trim()); };
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children =
        {
            new TextBlock { Text = "Choose a name for the new folder." }, input,
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, create } }
        }};
        return await dialog.ShowDialog<string?>(this);
    }
    void MoveDocument(object? s, RoutedEventArgs e)
    {
        if (document is null) return;
        try
        {
            var folder = (MoveFolderList.SelectedItem as FolderChoice)?.Path;
            if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Choose a destination folder first.");
            var result = CurrentArchive.MoveDocument(document, folder);
            RefreshLibrary(result.Id); Status("Document moved to the selected folder.");
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    void RefreshSearch()
    {
        if (archive is null) return;
        try
        {
            var name = NameSearchBox.Text?.Trim() ?? "";
            var category = SearchCategory.SelectedItem as string;
            var status = (SearchStatus.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "All documents";
            DateOnly? from = DateOnly.TryParseExact(SearchFromDate.Text?.Trim(), "yyyy-MM-dd", out var fromDate) ? fromDate : null;
            DateOnly? to = DateOnly.TryParseExact(SearchToDate.Text?.Trim(), "yyyy-MM-dd", out var toDate) ? toDate : null;
            var amount = SearchAmount.Text?.Trim() ?? "";
            var results = archive.List().Where(d =>
                (name.Length == 0 || d.DisplayName.Contains(name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(d.RelativePath).Contains(name, StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrWhiteSpace(category) || category == "All categories" || d.Category.Equals(category, StringComparison.OrdinalIgnoreCase)) &&
                (status == "All documents" || (status == "Needs review" && d.NeedsReview) || (status == "Reviewed" && !d.NeedsReview)) &&
                (!from.HasValue || (DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", out var docFrom) && docFrom >= from.Value)) &&
                (!to.HasValue || (DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", out var docTo) && docTo <= to.Value)) &&
                (amount.Length == 0 || d.Amount.Contains(amount, StringComparison.OrdinalIgnoreCase))).ToList();
            SearchResultsList.ItemsSource = results;
            SearchResultCount.Text = $"{results.Count} RESULT{(results.Count == 1 ? "" : "S")}";
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    void SearchDocumentSelected(object? s, SelectionChangedEventArgs e)
    {
        searchDocument = SearchResultsList.SelectedItem as FiledDocument;
        SearchSelectionCard.IsVisible = searchDocument is not null;
        SearchSelectionTitle.Text = searchDocument?.DisplayName ?? "";
        SearchSelectionSummary.Text = searchDocument?.Summary ?? "";
        SearchSelectionFolder.Text = searchDocument is null ? "" : $"Folder: {Path.GetFileName(Path.GetDirectoryName(searchDocument.RelativePath) ?? "Archive root")}";
    }
    void OpenSearchDocument(object? s, RoutedEventArgs e)
    {
        if (searchDocument is null) return;
        selectedFolder = "";
        Navigate("library");
        RefreshLibrary(searchDocument.Id);
    }
    void ApproveDocument(object? s, RoutedEventArgs e)
    {
        if (document is null) return;
        try
        {
            var result = CurrentArchive.Approve(document, DocVendor.Text?.Trim() ?? "", DocCategory.SelectedItem as string ?? "Other", DocDate.Text?.Trim() ?? "", DocAmount.Text?.Trim() ?? "");
            UpdateCounts(); RefreshLibrary(result.Id);
            Status("Document saved and marked reviewed.");
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    static void Launch(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException("File or folder not found: " + path);
        if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        else
        {
            var start = new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(path); Process.Start(start);
        }
    }
    void OpenDocument(object? s, RoutedEventArgs e) { if (document is not null) TryLaunch(() => CurrentArchive.Resolve(document.RelativePath)); }
    void OpenOriginals(object? s, RoutedEventArgs e) { if (document is not null) TryLaunch(() => CurrentArchive.Resolve(document.SourceDirectory)); }
    void OpenArchive(object? s, RoutedEventArgs e) => TryLaunch(() => CurrentArchive.Root);
    void OpenSourceScan(object? s, RoutedEventArgs e)
    {
        if (draft is not null && DraftPages.SelectedIndex >= 0 && DraftPages.SelectedIndex < draft.Pages.Count)
            TryLaunch(() => draft.Pages[DraftPages.SelectedIndex].SourcePath);
        else Status("Select a page to open its original scan.");
    }
    void TryLaunch(Func<string> path) { try { Launch(path()); } catch (Exception ex) { Status(ex.Message); } }

    async Task Operate(Func<CancellationToken,Task> action, SupportOperation kind=SupportOperation.Archive)
    {
        if (busy) return;
        operation = new();
        ScanView.IsEnabled = LibraryView.IsEnabled = SearchView.IsEnabled = AnalysisView.IsEnabled = SettingsView.IsEnabled = HelpView.IsEnabled = false;
        NavScan.IsEnabled = NavLibrary.IsEnabled = NavSearch.IsEnabled = NavAnalysis.IsEnabled = NavSettings.IsEnabled = NavHelp.IsEnabled = false;
        Progress.IsVisible = CancelButton.IsVisible = true;
        try { await action(operation.Token); }
        catch (OperationCanceledException) { Status("Cancelled. Any original scans already captured were kept."); }
        catch (Exception ex) { diagnostics.Record(kind,ex); ReportProblemButton.IsVisible=true; Status(ex.Message); }
        finally
        {
            operation.Dispose(); operation = null;
            ScanView.IsEnabled = LibraryView.IsEnabled = SearchView.IsEnabled = AnalysisView.IsEnabled = SettingsView.IsEnabled = HelpView.IsEnabled = true;
            NavScan.IsEnabled = NavLibrary.IsEnabled = NavSearch.IsEnabled = NavAnalysis.IsEnabled = NavSettings.IsEnabled = NavHelp.IsEnabled = true;
            Progress.IsVisible = CancelButton.IsVisible = false;
            UpdateCounts();
        }
    }
    void CancelOperation(object? s, RoutedEventArgs e) { operation?.Cancel(); Status("Cancelling…"); }

    async void RefreshScannerList(object? s, RoutedEventArgs e) => await RefreshDevices();
    async Task RefreshDevices()
    {
        if (!OperatingSystem.IsWindows()) return;
        await Operate(async token =>
        {
            Status("Looking for Windows WIA scanners…");
            var devices = await ScannerService.ListAsync(token);
            ScannerList.ItemsSource = devices; ScannerList.SelectedIndex = devices.Count > 0 ? 0 : -1;
            ScannerNote.Text = devices.Count == 0 ? "No WIA scanners found. Connect a scanner and install its Windows driver." : $"{devices.Count} scanner{(devices.Count == 1 ? "" : "s")} found. Select a supported source mode.";
            Status(devices.Count == 0 ? "No scanners found. Existing images can still be imported." : "Ready to scan.");
        },SupportOperation.DetectScanners);
    }
    bool CanStartBatch()
    {
        if (busy) return false;
        if (archive is null) { Status("Set an archive folder first."); return false; }
        if (batch is not null) { Status("File or discard the current batch before starting another."); return false; }
        return true;
    }
    async void StartScanning(object? s, RoutedEventArgs e)
    {
        if (!CanStartBatch()) return;
        if (ScannerList.SelectedItem is not ScannerDevice dev) { Status("Select a scanner first."); return; }
        string mode = (ScanMode.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Flatbed";
        int dpi = ScanDpi.SelectedIndex == 1 ? 200 : 300;
        string staging = Path.Combine(CurrentArchive.Root, "Scanner Intake", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        await Operate(async token =>
        {
            await OcrPipeline.CheckAsync(settings, token);
            Status("Scanning…");
            try
            {
                var paths = await ScannerService.ScanAsync(dev, mode, dpi, staging, token);
                await ProcessImages(paths, token);
                // Complete originals exist in Source Scans now.
                try { Directory.Delete(staging, true); } catch { }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { throw new InvalidOperationException($"{ex.Message} Captured scans, if any, are in: {staging}", ex); }
        },SupportOperation.Scan);
    }
    static string NaturalKey(string path) => Regex.Replace(Path.GetFileName(path), @"\d+", m => m.Value.PadLeft(16,'0'));
    async void ChooseImages(object? s, RoutedEventArgs e)
    {
        if (!CanStartBatch()) return;
        try
        {
            var items = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose scanned images (filename order)", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Scanned images") { Patterns = ["*.png","*.jpg","*.jpeg","*.bmp","*.webp"] }]
            });
            var paths = items.Select(f => f.TryGetLocalPath()).OfType<string>().OrderBy(NaturalKey,StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length > 0) await Operate(token => ProcessImages(paths, token),SupportOperation.Import);
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    async void ChooseFolder(object? s, RoutedEventArgs e)
    {
        if (!CanStartBatch()) return;
        try
        {
            var dirs = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose folder of scanned images", AllowMultiple = false });
            string? path = dirs.FirstOrDefault()?.TryGetLocalPath();
            if (path is null) return;
            var paths = Directory.GetFiles(path).Where(OcrPipeline.IsSupported).OrderBy(NaturalKey,StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0) { Status("No supported image files found in that folder."); return; }
            await Operate(token => ProcessImages(paths, token),SupportOperation.Import);
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    async Task ProcessImages(string[] paths, CancellationToken token)
    {
        Status("Preserving originals and recognizing text…");
        var progress = new Progress<string>(Status);
        batch = await Task.Run(() => OcrPipeline.ProcessAsync(paths, settings, progress, token), token);
        ShowBatch();
        Status(batch.Documents.Count == 0 ? "Only blank pages detected. Originals have been kept." : "Check the proposed groups, then file the batch.");
    }

    void ShowBatch(int index = 0)
    {
        selectingDraft = true;
        DraftList.ItemsSource = batch?.Documents.ToList();
        BatchCard.IsVisible = batch is not null;
        IntakeCard.IsEnabled = batch is null;
        if (batch is not null)
        {
            BatchSummary.Text = $"{batch.Documents.Count} documents proposed • {batch.BlankPages} blank separator page(s) • Original images preserved";
            DraftList.SelectedIndex = batch.Documents.Count == 0 ? -1 : Math.Clamp(index,0,batch.Documents.Count-1);
        }
        SetDraft(DraftList.SelectedItem as DocumentDraft);
        selectingDraft = false;
        if (batch is not null) BatchCard.BringIntoView();
    }
    void DraftSelected(object? s, SelectionChangedEventArgs e)
    {
        if (!ready || selectingDraft) return;
        var selected = DraftList.SelectedItem as DocumentDraft;
        if (draft is not null && !CommitDraft())
        {
            selectingDraft = true; DraftList.SelectedItem = draft; selectingDraft = false; return;
        }
        SetDraft(selected);
    }
    void SetDraft(DocumentDraft? selected)
    {
        draft = selected;
        DraftReason.Text = selected?.Reason ?? "No nonblank pages available.";
        DraftVendor.Text = selected?.Vendor ?? ""; DraftCategory.SelectedItem = selected?.Category;
        DraftDate.Text = selected?.Date ?? ""; DraftAmount.Text = selected?.Amount ?? "";
        DraftReview.IsChecked = selected?.NeedsReview ?? false;
        DraftText.Text = selected?.Text ?? "";
        DraftPages.ItemsSource = selected?.Pages.Select(p => $"Page {p.Number} — {Path.GetFileName(p.SourcePath)}").ToList();
        DraftPages.SelectedIndex = selected?.Pages.Count > 0 ? 0 : -1;
    }
    bool CommitDraft()
    {
        if (draft is null) return true;
        try
        {
            string category = DraftCategory.SelectedItem as string ?? "Other", date = DraftDate.Text?.Trim() ?? "", amount = DraftAmount.Text?.Trim() ?? "";
            Archive.Validate(category,date,amount,settings.CustomCategories);
            draft.Vendor = DraftVendor.Text?.Trim() ?? ""; draft.Category = category;
            draft.Date = date; draft.Amount = amount;
            bool requestedReview = DraftReview.IsChecked == true;
            if (draft.NeedsReview != requestedReview)
                draft.Reason = requestedReview ? "Flagged for review by user" : "Confirmed by user in batch review";
            draft.NeedsReview = requestedReview;
            return true;
        }
        catch (Exception ex) { Status(ex.Message); return false; }
    }
    void SaveDraft(object? s, RoutedEventArgs e)
    {
        if (draft is null || !CommitDraft()) return;
        ShowBatch(DraftList.SelectedIndex); Status("Document details updated.");
    }
    void SplitDraft(object? s, RoutedEventArgs e)
    {
        if (batch is null || draft is null || !CommitDraft()) return;
        int page = DraftPages.SelectedIndex, i = batch.Documents.IndexOf(draft);
        if (page <= 0) { Status("Select a page after the first page, then split before it."); return; }
        var next = new DocumentDraft(); next.Pages.AddRange(draft.Pages.Skip(page)); draft.Pages.RemoveRange(page,draft.Pages.Count-page);
        Intelligence.Populate(draft); Intelligence.Populate(next); batch.Documents.Insert(i+1,next);
        ShowBatch(i); Status("Split into two documents. Metadata has been recalculated.");
    }
    void MergeDraft(object? s, RoutedEventArgs e)
    {
        if (batch is null || draft is null || !CommitDraft()) return;
        int i = batch.Documents.IndexOf(draft);
        if (i+1 >= batch.Documents.Count) { Status("No next document to merge."); return; }
        draft.Pages.AddRange(batch.Documents[i+1].Pages); batch.Documents.RemoveAt(i+1);
        Intelligence.Populate(draft,true,"Manually merged; confirm details"); ShowBatch(i); Status("Documents merged. Metadata has been recalculated.");
    }
    void DiscardBatch(object? s, RoutedEventArgs e)
    {
        if (batch is null) return;
        try { batch.Cleanup(); } catch {}
        batch = null; ShowBatch(); Status("Pending batch cleared. Original images are still in Source Scans.");
    }
    async void FileBatch(object? s, RoutedEventArgs e)
    {
        if (batch is null || !CommitDraft()) return;
        if (batch.Documents.Count == 0) { DiscardBatch(s,e); return; }
        var pending = batch;
        var ar = CurrentArchive;
        int filed = 0, review = 0;
        await Operate(async token =>
        {
            while (pending.Documents.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var d = pending.Documents[0];
                Status($"Filing document {filed+1}…");
                await Task.Run(() => ar.FileDraft(d,pending.SourceDirectory),token);
                if (d.NeedsReview) review++;
                pending.Documents.RemoveAt(0); filed++;
            }
            try { pending.Cleanup(); } catch {}
            batch = null;
            Status($"Saved {filed} document(s), including {review} in Needs review.");
        },SupportOperation.File);
        ShowBatch();
    }

    async void BrowseRoot(object? s, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Choose archive folder", AllowMultiple = false });
            var path = folders.FirstOrDefault()?.TryGetLocalPath();
            if (path is not null) RootBox.Text = path;
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    async void BrowseOcr(object? s, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose Tesseract executable", AllowMultiple = false });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path is not null) OcrBox.Text = path;
        }
        catch (Exception ex) { Status(ex.Message); }
    }
    CabinetSettings EditedSettings() => new() { ArchiveRoot = RootBox.Text?.Trim() ?? "", TesseractPath = OcrBox.Text?.Trim() ?? "", Language = string.IsNullOrWhiteSpace(LanguageBox.Text) ? "eng" : LanguageBox.Text.Trim(),
        GithubRepository=RepoBox.Text?.Trim()??"",SupportEmail=SupportEmailBox.Text?.Trim()??"",AutoCheckUpdates=AutoUpdateBox.IsChecked==true };
    async void CheckOcr(object? s, RoutedEventArgs e)
    {
        var edited = EditedSettings();
        await Operate(async token =>
        {
            OcrResult.Text = (await OcrPipeline.CheckAsync(edited, token)).Split('\n').FirstOrDefault()?.Trim() ?? "Tesseract available.";
            Status("OCR executable is available.");
        },SupportOperation.OcrCheck);
    }
    void SaveSettings(object? s, RoutedEventArgs e)
    {
        try
        {
            var updated = EditedSettings();
            if (string.IsNullOrWhiteSpace(updated.ArchiveRoot) || !Path.IsPathFullyQualified(updated.ArchiveRoot)) throw new ArgumentException("Choose an absolute archive folder.");
            if (batch is not null && updated.ArchiveRoot != settings.ArchiveRoot) throw new InvalidOperationException("Finish or discard the pending batch before changing archive location.");
            if (!Regex.IsMatch(updated.Language,@"^[a-zA-Z0-9_+-]+$")) throw new ArgumentException("Use a Tesseract language code, e.g. eng or eng+spa.");
            if(updated.GithubRepository.Length>0)updated.GithubRepository=GithubRepository.Parse(updated.GithubRepository).Slug;
            updated.SupportEmail=SupportDiagnostics.ValidateEmail(updated.SupportEmail);
            if(updated.AutoCheckUpdates&&updated.GithubRepository.Length==0)throw new ArgumentException("Configure a GitHub repository before enabling startup checks.");
            var changedRepo=!string.Equals(updated.GithubRepository,settings.GithubRepository,StringComparison.OrdinalIgnoreCase);
            var next = new Archive(updated.ArchiveRoot, updated.CustomCategories);
            updated.Save(); settings = updated; archive = next;
            RepoBox.Text=settings.GithubRepository; SupportEmailBox.Text=settings.SupportEmail;
            if(changedRepo)ResetUpdateResult();
            RefreshSupportLabels();
            UpdateCounts(); Status("Settings saved.");
        }
        catch (Exception ex) { diagnostics.Record(SupportOperation.Settings,ex); Status(ex.Message); }
    }

    void RefreshSupportLabels()
    {
        UpdateRepoLabel.Text=string.IsNullOrWhiteSpace(settings.GithubRepository)?"No update repository configured. Set one in Settings.":"Repository: "+settings.GithubRepository;
        SupportAddressLabel.Text=string.IsNullOrWhiteSpace(settings.SupportEmail)?"No support email configured. You can still copy the report.":"Email reports to "+settings.SupportEmail;
    }
    void ResetUpdateResult()
    {
        availableRelease=null;
        UpdateResult.Text="No update check yet.";
        InstallUpdateButton.IsVisible=ReleasePageButton.IsVisible=false;
        NavHelp.Content="Help & updates";
    }
    async void CheckUpdates(object? s,RoutedEventArgs e)=>await CheckForUpdatesCore();
    async Task CheckForUpdatesCore()
    {
        if(busy)return;
        ResetUpdateResult();
        if(string.IsNullOrWhiteSpace(settings.GithubRepository))
        {
            UpdateResult.Text="Set the public GitHub repository in Settings first.";
            return;
        }
        await Operate(async token=>
        {
            UpdateResult.Text="Checking GitHub for a stable release…";
            Status("Checking for updates…");
            try
            {
                var repo=GithubRepository.Parse(settings.GithubRepository);
                using var updates=new ReleaseUpdates();
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                try{availableRelease=await updates.CheckAsync(repo,BuildInfo.Version,deadline.Token);}
                catch(OperationCanceledException) when(!token.IsCancellationRequested){throw new TimeoutException("GitHub update check timed out. Try again later.");}
                if(availableRelease is null)
                {
                    UpdateResult.Text="You're up to date.";
                    Status("No newer stable release.");
                    return;
                }
                NavHelp.Content="Help & updates •";
                UpdateResult.Text=$"Version {availableRelease.Version.ToString(3)} is available."+
                    (availableRelease.CanInstall?"":" This release has no matching SHA-256 verified Windows package; open the release page for manual review.");
                ReleasePageButton.IsVisible=true;
                InstallUpdateButton.IsVisible=WindowsInstall.Supported&&availableRelease.CanInstall;
                Status("An update is available.");
            }
            catch(OperationCanceledException){UpdateResult.Text="Update check cancelled.";throw;}
            catch(Exception){UpdateResult.Text="Could not check for updates. See the status below.";throw;}
        },SupportOperation.UpdateCheck);
    }
    static void LaunchExternal(Uri url)
    {
        if(OperatingSystem.IsWindows())Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
        else
        {
            var start=new ProcessStartInfo(OperatingSystem.IsMacOS()?"open":"xdg-open"){UseShellExecute=false};
            start.ArgumentList.Add(url.AbsoluteUri);Process.Start(start);
        }
    }
    void OpenRelease(object? s,RoutedEventArgs e)
    {
        if(availableRelease is null)return;
        try{LaunchExternal(availableRelease.ReleasePage);}catch(Exception ex){Status(ex.Message);}
    }
    async void InstallUpdate(object? s,RoutedEventArgs e)
    {
        if(busy||availableRelease is null)return;
        if(batch is not null){Status("File or discard your pending batch before installing an update.");return;}
        var release=availableRelease;
        if(!WindowsInstall.Supported||!release.CanInstall){Status("No verified Windows x64 package available.");return;}
        string? executable=null;
        await Operate(async token=>
        {
            try
            {
                using var client=new ReleaseUpdates();
                executable=await WindowsInstall.InstallAsync(client,release,new Progress<string>(Status),token);
                Status("New version staged. Creating the Start menu shortcut…");
                await WindowsInstall.CreateShortcutAsync(executable,token);
                Status("Update installed. Restarting Receipt Cabinet…");
            }
            catch(OperationCanceledException){executable=null;UpdateResult.Text="Installation cancelled; the current version is unchanged.";throw;}
            catch(Exception){executable=null;UpdateResult.Text="Installation did not complete. Your current version and archive are unchanged. See the status below.";throw;}
        },SupportOperation.UpdateInstall);
        if(executable is not null)
        {
            try{WindowsInstall.Launch(executable);Close();}
            catch(Exception ex){diagnostics.Record(SupportOperation.UpdateInstall,ex);Status("The new version is installed but could not launch. Open Receipt Cabinet from the Start menu. "+ex.Message);}
        }
    }
    void ReportProblem(object? s,RoutedEventArgs e)
    {
        if(busy)return;
        Navigate("help");ReportProblemButton.IsVisible=false;
        BugDescription.BringIntoView();BugDescription.Focus();
    }
    void PreviewReport(object? s,RoutedEventArgs e)
    {
        var description=BugDescription.Text?.Trim()??"";
        if(description.Length==0){Status("Describe the issue before creating a report.");return;}
        var mode=(ScanMode.SelectedItem as ComboBoxItem)?.Content?.ToString();
        BugPreview.Text=diagnostics.BuildReport(description,IncludeDiagnostics.IsChecked==true,mode,ScanDpi.SelectedIndex==1?200:300);
        Status("Review or edit the report before opening an email draft.");
        EmailReportButton.BringIntoView();
    }
    async void CopyReport(object? s,RoutedEventArgs e)
    {
        try
        {
            var preview=BugPreview.Text?.Trim()??"";
            if(preview.Length==0){Status("Preview the report first.");return;}
            if(Clipboard is null)throw new InvalidOperationException("Clipboard unavailable.");
            await Clipboard.SetTextAsync(preview);
            Status("Report copied. Paste it into your email.");
        }catch(Exception ex){Status(ex.Message);}
    }
    void EmailReport(object? s,RoutedEventArgs e)
    {
        try
        {
            var preview=BugPreview.Text?.Trim()??"";
            if(preview.Length==0){Status("Preview and review the report first.");return;}
            var url=SupportDiagnostics.Mailto(settings.SupportEmail,preview);
            if(url.AbsoluteUri.Length>4000){Status("Report is too long for a reliable email link. Use Copy report and paste it into your email.");return;}
            LaunchExternal(url);
            Status("Email draft requested. Review it in your mail app and send it when ready.");
        }catch(Exception ex){Status(ex.Message+" Use Copy report if a mail client is not configured.");}
    }
    void ClearDiagnostics(object? s,RoutedEventArgs e)
    {
        try{diagnostics.Clear();BugPreview.Text="";Status("Saved technical diagnostics cleared. Your documents were not changed.");}
        catch(Exception ex){Status("Could not remove saved diagnostics: "+ex.Message);}
    }
}
