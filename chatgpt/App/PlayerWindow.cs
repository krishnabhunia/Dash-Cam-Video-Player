using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Qubo;

internal sealed class PlayerWindow : Window
{
    private const string Origin = "https://qubo.local";
    private const string Home = Origin + "/index.html";
    private readonly WebView2 browser = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource mediaTasks = new();
    private CancellationTokenSource? scanTasks, exportTask, checkTask;
    private readonly SemaphoreSlim encoders = new(2);
    private readonly string? initialFolder;
    private Preferences prefs = Preferences.Load();
    private string? libraryRoot;
    private Clip[] library = [];
    private List<SpanPart> day = [];
    private MediaEngine? engine;
    private AvailableUpdate? update;
    private TaskCompletionSource? exportFinished, fragmentsFinished;
    private int fragmentCount;
    private bool closing, closeRequested, started, installing;
    private CoreWebView2 Web => browser.CoreWebView2;
    private string version => Updates.InstalledVersion.TrimStart('v');

    public PlayerWindow(string? initialFolder)
    {
        this.initialFolder = initialFolder;
        Title = "Qubo Player"; Width = 1280; Height = 820; MinWidth = 620; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = System.Windows.Media.Brushes.Black; Content = browser;
        Loaded += async (_, _) => {
            try {
                Directory.CreateDirectory(Preferences.Data);
                var env = await OpenEnvironment();
                if (closing) return;
                await browser.EnsureCoreWebView2Async(env);
                Web.Settings.AreDefaultContextMenusEnabled = false;
                Web.Settings.AreDevToolsEnabled = false;
                Web.Settings.IsStatusBarEnabled = false;
                Web.Settings.AreHostObjectsAllowed = false;
                Web.NavigationStarting += (_, e) => e.Cancel = !string.Equals(e.Uri, Home, StringComparison.Ordinal);
                Web.NewWindowRequested += (_, e) => e.Handled = true;
                Web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
                Web.AddWebResourceRequestedFilter(Origin + "/*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
                Web.WebResourceRequested += Resource;
                Web.WebMessageReceived += Message;
                Web.Navigate(Home);
            } catch (Exception ex) {
                if (!closing) MessageBox.Show(this, "Qubo Player could not open. Verify that Microsoft Edge WebView2 Runtime is installed.\n\n" + ex.Message, Title);
                Close();
            }
        };
        Closing += (_, e) => {
            if (!closing && (exportFinished != null || fragmentsFinished != null)) {
                e.Cancel = true;
                if (closeRequested) return;
                if (exportTask != null && MessageBox.Show(this, "Cancel the active export and close Qubo Player?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                closeRequested = true;
                _ = CloseAfterCleanup();
                return;
            }
            closing = true; lifetime.Cancel(); scanTasks?.Cancel(); exportTask?.Cancel(); mediaTasks.Cancel(); checkTask?.Cancel();
        };
        Closed += (_, _) => browser.Dispose();
    }

    private async Task CloseAfterCleanup()
    {
        var exports = exportFinished?.Task ?? Task.CompletedTask;
        var fragments = fragmentsFinished?.Task ?? Task.CompletedTask;
        IsEnabled = false;
        lifetime.Cancel(); mediaTasks.Cancel();
        await Task.WhenAll(exports, fragments);
        // Defer even if both tasks finished during cancellation of the original close.
        await System.Windows.Threading.Dispatcher.Yield();
        closing = true;
        Close();
    }

    private async Task<CoreWebView2Environment> OpenEnvironment()
    {
        string profile = Path.Combine(Preferences.Data, "WebView");
        try { return await CoreWebView2Environment.CreateAsync(null, profile); }
        catch (WebView2RuntimeNotFoundException) {
            var installer = Path.Combine(AppContext.BaseDirectory, "tools", "MicrosoftEdgeWebview2Setup.exe");
            if (!File.Exists(installer) || MessageBox.Show(this, "Install Microsoft's WebView2 Runtime to display the player?", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) throw;
            using var setup = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(installer, "/silent /install") { UseShellExecute = true });
            if (setup == null) throw;
            await setup.WaitForExitAsync(lifetime.Token);
            return await CoreWebView2Environment.CreateAsync(null, profile);
        }
    }

    private void Post(object message)
    {
        if (!closing && browser.CoreWebView2 != null) Web.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }
    private void Status(string message) => Post(new { type = "status", message });
    private void Version() => Post(new { type = "version", version, update = update?.Version.TrimStart('v') });
    private MediaEngine Engine => engine ??= new(MediaTools.Find("ffmpeg"));

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (args.Source != Home || closing || closeRequested) return;
        try {
            using var msg = JsonDocument.Parse(args.WebMessageAsJson);
            var m = msg.RootElement;
            string? Field(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var op = Field("op");
            // Open modal Windows dialogs after WebView2 has returned from its COM callback.
            if (op is "folder" or "export" or "settings") await System.Windows.Threading.Dispatcher.Yield();
            if (closing || closeRequested) return;
            switch (op) {
                case "ready" when !started:
                    started = true; Version();
                    _ = CheckUpdates(false);
                    var root = initialFolder ?? prefs.Root;
                    if (root != null && Directory.Exists(root)) await Scan(root, false);
                    else PostLibrary(root == null ? "Choose your dashcam folder to load recordings." : "Reconnect the drive or choose a recording folder.");
                    break;
                case "folder":
                    var picker = new OpenFolderDialog {Title = "Choose your Qubo recording folder", Multiselect = false};
                    if (picker.ShowDialog(this) == true) await Scan(picker.FolderName, true);
                    break;
                case "resetMedia": ResetMedia(); break;
                case "day" when TryDay(Field("date"), out var d):
                    ResetMedia(); day = Timeline.Day(library, d);
                    Post(new {type = "day", date = Field("date"), parts = day.Select(p => new {
                        startMs = p.StartMs, endMs = p.EndMs, front = Path.GetFileName(p.Front?.Path), rear = Path.GetFileName(p.Rear?.Path)
                    })}); break;
                case "export" when TryDay(Field("date"), out var chosen) && Field("layout") is "front" or "rear" or "both":
                    await Export(chosen, Field("layout")!); break;
                case "cancelExport": exportTask?.Cancel(); break;
                case "settings":
                    var settings = new SettingsDialog(this, prefs.IncludeBeta);
                    if (settings.ShowDialog() == true) {
                        prefs = prefs with { IncludeBeta = settings.IncludeBeta }; prefs.Save(); await CheckUpdates(true);
                    } break;
                case "installUpdate": await Install(); break;
            }
        } catch (OperationCanceledException) { }
        catch (Exception ex) { Status(ex.Message); }
    }

    private static bool TryDay(string? date, out DateOnly value) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    private void ResetMedia()
    {
        var previous = mediaTasks; mediaTasks = new(); previous.Cancel(); previous.Dispose();
    }
    private async Task Scan(string root, bool remember)
    {
        scanTasks?.Cancel();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        scanTasks = operation;
        Status("Finding Qubo recordings…");
        try {
            var progress = new Progress<string>(m => { if (!operation.IsCancellationRequested && scanTasks == operation) Status(m); });
            var probe = MediaTools.Find("ffprobe");
            var result = await Task.Run(() => Library.ScanAsync(root, Preferences.Data, probe, progress, operation.Token), operation.Token);
            operation.Token.ThrowIfCancellationRequested(); ResetMedia();
            libraryRoot = Path.GetFullPath(root); library = result.Clips; day = [];
            string warning = result.Clips.Length == 0 ? "No playable Qubo recordings were found in this folder." : "";
            if (result.Unreadable + result.SkippedFolders > 0) warning += $" Skipped {result.Unreadable} unreadable recording(s) and {result.SkippedFolders} inaccessible folder(s).";
            PostLibrary(warning.Trim());
            if (remember) { prefs = prefs with {Root = libraryRoot}; prefs.Save(); }
        } finally { if (scanTasks == operation) scanTasks = null; }
    }
    private void PostLibrary(string warning) => Post(new {type = "library", dates = Timeline.Dates(library), root = libraryRoot ?? "", warning});

    private async void Resource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var deferral = e.GetDeferral();
        bool counted = false;
        try {
            var uri = new Uri(e.Request.Uri); var path = uri.AbsolutePath.TrimStart('/');
            if (e.Request.Method != "GET" || uri.GetLeftPart(UriPartial.Authority) != Origin) { Respond(e, 403, "Forbidden"); return; }
            if (path.StartsWith("media/", StringComparison.Ordinal)) {
                if (closeRequested) { Respond(e, 409, "Closing"); return; }
                var fields = path.Split('/');
                if (fields.Length != 4 || fields[1] is not ("front" or "rear" or "both") ||
                    !long.TryParse(fields[2], out var a) || !long.TryParse(fields[3], out var b) || b <= a || b-a > 16000) { Respond(e, 400, "Invalid range"); return; }
                var match = day.FirstOrDefault(p => p.StartMs <= a && p.EndMs >= b && p.Has(fields[1]));
                if (match == null) { Respond(e, 404, "No recording"); return; }
                var token = mediaTasks.Token;
                counted = true; if (fragmentCount++ == 0) fragmentsFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await encoders.WaitAsync(token);
                try {
                    var bytes = await Engine.FragmentAsync(match with {StartMs = a, EndMs = b}, fields[1], token);
                    token.ThrowIfCancellationRequested();
                    Respond(e, 200, "OK", "video/mp4", new MemoryStream(bytes, false));
                } finally { encoders.Release(); }
            } else {
                var mime = Path.GetExtension(path) switch { ".html" => "text/html; charset=utf-8", ".css" => "text/css", ".mjs" or ".js" => "text/javascript", ".svg" => "image/svg+xml", _ => null };
                if (path != Path.GetFileName(path) || mime == null) { Respond(e, 404, "Not found"); return; }
                var file = Path.Combine(AppContext.BaseDirectory, "ui", path);
                if (!File.Exists(file)) { Respond(e, 404, "Not found"); return; }
                Respond(e, 200, "OK", mime, new MemoryStream(await File.ReadAllBytesAsync(file), false));
            }
        } catch (OperationCanceledException) { if (!closing) Respond(e, 409, "Playback changed"); }
        catch (Exception ex) { if (!closing) { Respond(e, 500, "Media unavailable"); Status("Playback error. " + ex.Message); } }
        finally {
            if (!closing) deferral.Complete();
            if (counted && --fragmentCount == 0) { fragmentsFinished?.TrySetResult(); fragmentsFinished = null; }
        }
    }

    private void Respond(CoreWebView2WebResourceRequestedEventArgs args, int status, string reason, string type = "text/plain", Stream? body = null)
    {
        if (closing) return;
        args.Response = Web.Environment.CreateWebResourceResponse(body, status, reason,
            "Content-Type: " + type + "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Security-Policy: default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; media-src blob: 'self'; img-src 'self' data:; connect-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'");
    }

    private async Task Export(DateOnly date, string layout)
    {
        if (exportTask != null) { Status("An export is already running."); return; }
        var parts = Timeline.Day(library, date).Where(p => p.Has(layout)).ToList();
        if (parts.Count == 0) { Status("No footage for this date and layout."); return; }
        var save = new SaveFileDialog {Title="Save day as MP4", Filter="MP4 video|*.mp4", DefaultExt=".mp4", AddExtension=true, OverwritePrompt=true,
            InitialDirectory=Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), FileName=$"Qubo_{date:yyyy-MM-dd}_{(layout == "both" ? "side-by-side" : layout)}.mp4"};
        if (save.ShowDialog(this) != true) { ExportStatus(false, null, "Save cancelled."); return; }
        try { if (libraryRoot != null) ExportLocation.CheckOutsideLibrary(libraryRoot, save.FileName); }
        catch (IOException ex) { ExportStatus(false, null, ex.Message); return; }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); exportTask = operation;
        exportFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ExportStatus(true, 0, "Preparing the full day…");
        try {
            var progress = new Progress<double>(n => { if (exportTask == operation) ExportStatus(true, n, $"Saving {n:P0}"); });
            await Engine.ExportAsync(parts, layout, save.FileName, progress, operation.Token);
            ExportStatus(false, 1, "Saved to " + save.FileName);
        } catch (OperationCanceledException) { ExportStatus(false, null, "Export cancelled."); }
        catch (Exception ex) { ExportStatus(false, null, "Export failed. " + ex.Message); }
        finally { exportTask = null; exportFinished.TrySetResult(); exportFinished = null; }
    }
    private void ExportStatus(bool active, double? progress, string message) => Post(new { type = "export", active, progress, message });

    private async Task CheckUpdates(bool announce)
    {
        checkTask?.Cancel();
        using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); checkTask = check;
        update = null; Version();
        try {
            var result = await Updates.CheckAsync(prefs.IncludeBeta, check.Token);
            if (check.IsCancellationRequested) return;
            update = result; Version();
            if (announce) Status(update == null ? "You have the latest eligible version." : "An update is available.");
        } catch (OperationCanceledException) { if (announce && !check.IsCancellationRequested) Status("Update check timed out."); }
        catch (Exception ex) { if (announce && !check.IsCancellationRequested) Status("Could not check for updates. " + ex.Message); }
        finally { if (checkTask == check) checkTask = null; }
    }
    private async Task Install()
    {
        if (update == null || installing) return;
        if (exportTask != null) { Status("Finish or cancel the export before updating."); return; }
        installing = true;
        try { Status("Downloading the update…"); await Updates.InstallAsync(update, lifetime.Token); Close(); }
        finally { installing = false; }
    }
}
