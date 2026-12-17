using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PiiWiiWebAssetExtractor;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("APP", e.ExceptionObject as Exception);
        Application.Run(new MainForm());
    }
}

internal static class Log
{
    private static readonly object Gate = new();
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "PiiWii Code Capture");
    public static readonly string LogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiiWii", "CodeCapture", "logs");
    public static readonly string LogFile = Path.Combine(LogDir, "app.log");
    public static void Write(string area, Exception? ex = null, string? message = null)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{area}] {message ?? ex?.ToString() ?? ""}{Environment.NewLine}";
            lock (Gate) File.AppendAllText(LogFile, line, Encoding.UTF8);
        }
        catch { }
    }
}

internal sealed class ResourceItem
{
    public string RequestId { get; set; } = "";
    public string Url { get; set; } = "";
    public string Method { get; set; } = "GET";
    public string? RequestJson { get; set; }
    public string? Failure { get; set; }
    public int Status { get; set; }
    public string MimeType { get; set; } = "";
    public string ResourceType { get; set; } = "Autre";
    public long Size { get; set; }
    public DateTime Time { get; set; } = DateTime.Now;
    public string Domain { get; set; } = "";
    public string Query { get; set; } = "";
    public string FileName { get; set; } = "";
    public string? RedirectUrl { get; set; }
    public string? BodyPath { get; set; }
    public string? Sha256 { get; set; }
    public bool IsText { get; set; }
    public int SeenCount { get; set; } = 1;
    public int Sequence { get; set; }
    public bool BodyCaptured => !string.IsNullOrWhiteSpace(BodyPath) && File.Exists(BodyPath);
}

internal sealed class MainForm : Form
{
    private readonly WebView2 web = new() { Dock = DockStyle.Fill };
    private readonly TextBox txtUrl = new() { PlaceholderText = "Colle l'adresse du site ici…", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 12f), Margin = new Padding(0, 0, 10, 0) };
    private readonly TextBox txtSearch = new() { PlaceholderText = "Mot-clé facultatif (ex. CustomGenerator)", Width = 320 };
    private readonly ComboBox cmbType = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly Button btnOpenSite = PrimaryButton("OUVRIR LE SITE");
    private readonly Button btnFindCode = PrimaryButton("📦 EXPORTER LA CAPTURE");
    private readonly Button btnNetwork = AccentButton("RÉSEAU — HAR");
    private readonly Button btnPause = AccentButton("PAUSE CAPTURE");
    private CoreWebView2DevToolsProtocolEventReceiver? failedReceiver;
    private bool exporting;
    private string? lastExportPath;
    private readonly Button btnOpenExport = AccentButton("OUVRIR LE DOSSIER DU ZIP");
    private readonly Button btnTargetStart = AccentButton("🎯 SÉLECTIONNER UNE ZONE");
    private readonly Button btnTargetDone = AccentButton("📦 EXTRAIRE CETTE ZONE");
    private readonly Button btnSettings = SmallButton("⚙ Outils avancés");
    private readonly Button btnAnalyze = SmallButton("Analyser sans créer de ZIP");
    private readonly Button btnDownload = SmallButton("Télécharger la ressource sélectionnée");
    private readonly Button btnDownloadAll = SmallButton("Tout télécharger");
    private readonly Button btnHar = SmallButton("Exporter HAR");
    private readonly Button btnCopyUrl = SmallButton("Copier URL");
    private readonly Button btnEngine = SmallButton("Rechercher le moteur");
    private readonly Button btnMark = SmallButton("Poser un marqueur");
    private readonly Button btnPack = SmallButton("Créer ZIP");
    private readonly Button btnBack = SmallButton("← Retour");
    private readonly Button btnReload = SmallButton("Recharger");
    private readonly Button btnNoCache = SmallButton("Recharger sans cache");
    private readonly Button btnDevTools = SmallButton("DevTools");
    private readonly CheckBox chkNoCache = new() { Text = "Désactiver le cache pendant l'analyse", Checked = true, AutoSize = true };
    private readonly CheckBox chkContinuous = new() { Text = "Capture continue", Checked = true, AutoSize = true };
    private readonly Label lblStatus = new() { AutoSize = true, Text = "🟢 Prêt", Font = new Font("Segoe UI Semibold", 10f), Padding = new Padding(0, 5, 0, 0) };
    private readonly Label lblStats = new() { AutoSize = true, Text = "Colle une adresse puis ouvre le site", ForeColor = Color.FromArgb(165, 170, 180), Padding = new Padding(12, 5, 0, 0) };
    private readonly Label lblTarget = new() { AutoSize = true, Text = "", ForeColor = Color.FromArgb(110, 200, 150), Padding = new Padding(8, 7, 0, 0), Visible = false };
    private readonly Panel advancedPanel = new() { Dock = DockStyle.Fill, Visible = false, BackColor = Color.FromArgb(21, 23, 28), Padding = new Padding(10) };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill,
        ReadOnly = true,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoGenerateColumns = false,
        BackgroundColor = Color.FromArgb(22, 24, 28),
        ForeColor = Color.Gainsboro,
        BorderStyle = BorderStyle.None,
        RowHeadersVisible = false
    };

    private readonly ConcurrentDictionary<string, ResourceItem> byRequest = new();
    private readonly List<ResourceItem> items = new();
    private readonly object itemGate = new();
    private CoreWebView2DevToolsProtocolEventReceiver? responseReceiver;
    private CoreWebView2DevToolsProtocolEventReceiver? finishedReceiver;
    private CoreWebView2DevToolsProtocolEventReceiver? requestReceiver;
    private string sessionDir = "";
    private string bodiesDir = "";
    private int sequence = 0;
    private int markerSequence = 0;
    private bool initialized;
    private bool captureEnabled;
    private string initialUrl = "";
    private DateTime sessionStarted;
    private string? targetHtml;
    private string? targetSelector;
    private string? targetSummary;

    public MainForm()
    {
        Text = "PiiWii Code Capture 1.2.6";
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Width = 1380;
        Height = 900;
        MinimumSize = new Size(980, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(15, 17, 21);
        ForeColor = Color.Gainsboro;
        Font = new Font("Segoe UI", 10f);

        BuildGrid();
        Controls.Add(BuildLayout());
        Load += async (_, _) => await InitializeAsync();

        btnOpenSite.Click += async (_, _) => await OpenSiteAsync();
        txtUrl.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                await OpenSiteAsync();
            }
        };
        btnFindCode.Click += async (_, _) => await ScanCurrentSiteAndCreateZipAsync();
        btnOpenExport.Enabled = false;
        btnOpenExport.Click += (_, _) =>
        {
            if (lastExportPath != null && File.Exists(lastExportPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{lastExportPath}\"") { UseShellExecute = true });
        };
        btnNetwork.Click += async (_, _) => await ExportNetworkOnlyAsync();
        btnPause.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(sessionDir)) return;
            chkContinuous.Checked = !captureEnabled;
            captureEnabled = chkContinuous.Checked;
            btnPause.Text = captureEnabled ? "PAUSE CAPTURE" : "REPRENDRE CAPTURE";
            RefreshGrid();
        };
        btnTargetStart.Click += async (_, _) => await StartVisualTargetingAsync();
        btnTargetDone.Click += async (_, _) => await ExtractSelectedTargetAsync();
        btnTargetDone.Enabled = false;
        btnSettings.Click += (_, _) =>
        {
            advancedPanel.Visible = !advancedPanel.Visible;
            btnSettings.Text = advancedPanel.Visible ? "✕ Fermer les outils avancés" : "⚙ Outils avancés";
        };
        btnAnalyze.Click += async (_, _) => await AnalyzeAsync(false);
        btnDownload.Click += async (_, _) => await DownloadSelectedAsync();
        btnDownloadAll.Click += async (_, _) => await DownloadAllAsync();
        btnHar.Click += async (_, _) => await ExportHarAsync(true);
        btnCopyUrl.Click += (_, _) => CopySelectedUrl();
        btnEngine.Click += async (_, _) => await FindEngineAsync();
        btnMark.Click += (_, _) => MarkCurrentState();
        btnPack.Click += async (_, _) => await CreateChatGptPackAsync(true);
        btnBack.Click += (_, _) => { if (!exporting && web.CanGoBack) web.GoBack(); };
        btnReload.Click += (_, _) => { if (!exporting) web.Reload(); };
        btnNoCache.Click += async (_, _) => await ReloadNoCacheAsync();
        btnDevTools.Click += (_, _) => web.CoreWebView2?.OpenDevToolsWindow();
        txtSearch.TextChanged += (_, _) => RefreshGrid();
        cmbType.SelectedIndexChanged += (_, _) => RefreshGrid();
        chkContinuous.CheckedChanged += (_, _) => {
            captureEnabled = chkContinuous.Checked;
            btnPause.Text = captureEnabled ? "PAUSE CAPTURE" : "REPRENDRE CAPTURE";
            RefreshGrid();
        };
        grid.CellDoubleClick += async (_, _) => await DownloadSelectedAsync();
    }

    private static Button PrimaryButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Height = 48,
        Padding = new Padding(22, 8, 22, 8),
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(46, 122, 228),
        ForeColor = Color.White,
        Font = new Font("Segoe UI Semibold", 10.5f),
        Cursor = Cursors.Hand
    };

    private static Button AccentButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Height = 42,
        Padding = new Padding(16, 6, 16, 6),
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(38, 42, 50),
        ForeColor = Color.White,
        Font = new Font("Segoe UI Semibold", 9.5f),
        Cursor = Cursors.Hand
    };

    private static Button SmallButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Height = 34,
        Padding = new Padding(8, 3, 8, 3),
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(45, 48, 55),
        ForeColor = Color.White,
        Cursor = Cursors.Hand
    };

    private Control BuildLayout()
    {
        cmbType.Items.AddRange(new object[] { "Tous", "JS", "CSS", "JSON", "Images", "XHR", "HTML", "SVG", "Fonts", "Autres" });
        cmbType.SelectedIndex = 0;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(18) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));

        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 0, 0, 10) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var titleBlock = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        titleBlock.Controls.Add(new Label { Text = "PiiWii Code Capture", AutoSize = true, Font = new Font("Segoe UI Semibold", 18f), ForeColor = Color.White, Margin = new Padding(0) });
        titleBlock.Controls.Add(new Label { Text = "Ouvre un site, scanne tout ou sélectionne exactement la zone dont tu veux récupérer le code.", AutoSize = true, ForeColor = Color.FromArgb(165, 170, 180), Margin = new Padding(1, 4, 0, 0) });
        header.Controls.Add(titleBlock, 0, 0);
        header.Controls.Add(btnSettings, 1, 0);

        var actionCard = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(14), BackColor = Color.FromArgb(25, 28, 34), Margin = new Padding(0, 0, 0, 12) };
        var urlRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 10) };
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        urlRow.Controls.Add(txtUrl, 0, 0);
        urlRow.Controls.Add(btnOpenSite, 1, 0);

        var modeLabel = new Label { Text = "Export local : le ZIP brut peut contenir des données privées. Vérifie-le avant de le partager.", AutoSize = true, ForeColor = Color.FromArgb(190, 195, 205), Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 4, 0, 6) };
        var actionRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        actionRow.Controls.Add(btnFindCode);
        actionRow.Controls.Add(btnNetwork);
        actionRow.Controls.Add(btnPause);
        actionRow.Controls.Add(btnOpenExport);
        actionRow.Controls.Add(btnTargetStart);
        actionRow.Controls.Add(btnTargetDone);
        actionRow.Controls.Add(lblTarget);

        actionCard.Controls.Add(urlRow, 0, 0);
        actionCard.Controls.Add(modeLabel, 0, 1);
        actionCard.Controls.Add(actionRow, 0, 2);

        var browserWrap = new Panel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(22, 24, 29), Padding = new Padding(1), Margin = new Padding(0, 0, 0, 10) };
        browserWrap.Controls.Add(web);

        var statusBar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(2, 8, 2, 0) };
        statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var statusLeft = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        statusLeft.Controls.Add(lblStatus);
        statusLeft.Controls.Add(lblStats);
        statusBar.Controls.Add(statusLeft, 0, 0);
        statusBar.Controls.Add(new Label { Text = "Résultat : un seul ZIP dans Documents\\PiiWii Code Capture", AutoSize = true, ForeColor = Color.FromArgb(120, 125, 135), Padding = new Padding(0, 5, 0, 0) }, 1, 0);

        var advancedTools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 8) };
        advancedTools.Controls.AddRange(new Control[] { btnBack, btnReload, btnNoCache, btnDevTools, chkNoCache, chkContinuous, txtSearch, cmbType, btnAnalyze, btnDownload, btnDownloadAll, btnHar, btnCopyUrl, btnEngine, btnMark, btnPack });
        advancedPanel.Controls.Add(grid);
        advancedPanel.Controls.Add(advancedTools);
        advancedTools.BringToFront();

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(actionCard, 0, 1);
        root.Controls.Add(browserWrap, 0, 2);
        root.Controls.Add(statusBar, 0, 3);
        root.Controls.Add(advancedPanel, 0, 4);

        advancedPanel.VisibleChanged += (_, _) => root.RowStyles[4].Height = advancedPanel.Visible ? 280 : 0;
        return root;
    }

    private void BuildGrid()
    {
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(34, 37, 43);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        grid.DefaultCellStyle.BackColor = Color.FromArgb(23, 25, 30);
        grid.DefaultCellStyle.ForeColor = Color.Gainsboro;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(45, 86, 145);
        grid.EnableHeadersVisualStyles = false;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Type", DataPropertyName = nameof(ResourceItem.ResourceType), Width = 75 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Fichier", DataPropertyName = nameof(ResourceItem.FileName), Width = 310 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Statut", DataPropertyName = nameof(ResourceItem.Status), Width = 70 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Taille", DataPropertyName = nameof(ResourceItem.Size), Width = 95 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Domaine", DataPropertyName = nameof(ResourceItem.Domain), Width = 180 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "URL", DataPropertyName = nameof(ResourceItem.Url), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
    }

    private async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(Log.Root);
            var userData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PiiWii", "CodeCapture", "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, userData);
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.Settings.AreDevToolsEnabled = true;
            web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            web.CoreWebView2.NavigationCompleted += (_, e) => SetStatus(e.IsSuccess ? "🟢 Site ouvert — choisis Scanner tout ou Sélectionner une zone" : "🔴 Échec de navigation");
            web.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            await HookNetworkAsync();
            initialized = true;
            SetStatus("🟢 Prêt — colle une adresse puis clique Ouvrir le site");
        }
        catch (Exception ex)
        {
            Log.Write("INIT", ex);
            MessageBox.Show("WebView2 n'a pas pu démarrer. Vérifie que Microsoft Edge WebView2 Runtime est installé.\n\n" + ex.Message,
                "PiiWii Code Capture", MessageBoxButtons.OK, MessageBoxIcon.Error);
            SetStatus("🔴 WebView2 indisponible");
        }
    }

    private async Task HookNetworkAsync()
    {
        if (web.CoreWebView2 is null) return;
        await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.enable", "{\"maxTotalBufferSize\":67108864,\"maxResourceBufferSize\":8388608,\"maxPostDataSize\":262144}");

        requestReceiver = web.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        responseReceiver = web.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.responseReceived");
        finishedReceiver = web.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.loadingFinished");

        requestReceiver.DevToolsProtocolEventReceived += OnRequestWillBeSent;
        responseReceiver.DevToolsProtocolEventReceived += OnResponseReceived;
        finishedReceiver.DevToolsProtocolEventReceived += OnLoadingFinished;
        failedReceiver = web.CoreWebView2.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
        failedReceiver.DevToolsProtocolEventReceived += (_, e) => {
            if (!captureEnabled) return;
            try {
                using var d = JsonDocument.Parse(e.ParameterObjectAsJson);
                var r = d.RootElement;
                var id = r.GetProperty("requestId").GetString() ?? "";
                if (byRequest.TryGetValue(id, out var item)) {
                    item.Failure = r.TryGetProperty("errorText", out var error) ? error.GetString() : "Échec réseau";
                    AddOrUpdateItem(item);
                }
            } catch (Exception ex) { Log.Write("NETWORK_FAILED", ex); }
        };
    }

    private void OnRequestWillBeSent(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!captureEnabled) return;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            var id = root.GetProperty("requestId").GetString() ?? "";
            var req = root.GetProperty("request");
            var url = req.GetProperty("url").GetString() ?? "";
            var method = req.TryGetProperty("method", out var m) ? m.GetString() ?? "GET" : "GET";
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(url)) return;
            var item = byRequest.GetOrAdd(id, _ => NewResource(id, url));
            item.Url = url;
            item.Method = method;
            var protocolType = root.TryGetProperty("type", out var requestType) ? requestType.GetString() ?? "" : "";
            FillDerived(item, protocolType);
            if (req.TryGetProperty("postData", out var pd) && pd.ValueKind == JsonValueKind.String)
                item.RequestJson = SafeJson(pd.GetString());
            AddOrUpdateItem(item);
            if (root.TryGetProperty("redirectResponse", out var rr) && rr.TryGetProperty("url", out var ru)) item.RedirectUrl = ru.GetString();
        }
        catch (Exception ex) { Log.Write("requestWillBeSent", ex); }
    }

    private void OnResponseReceived(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!captureEnabled) return;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var root = doc.RootElement;
            var id = root.GetProperty("requestId").GetString() ?? "";
            var response = root.GetProperty("response");
            var url = response.GetProperty("url").GetString() ?? "";
            var item = byRequest.GetOrAdd(id, _ => NewResource(id, url));
            item.Url = url;
            item.Status = response.TryGetProperty("status", out var s) ? (int)Math.Round(s.GetDouble()) : 0;
            item.MimeType = response.TryGetProperty("mimeType", out var mt) ? mt.GetString() ?? "" : "";
            if (response.TryGetProperty("encodedDataLength", out var len) && len.ValueKind == JsonValueKind.Number) item.Size = (long)len.GetDouble();
            var protocolType = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            FillDerived(item, protocolType);
            AddOrUpdateItem(item);
        }
        catch (Exception ex) { Log.Write("responseReceived", ex); }
    }

    private async void OnLoadingFinished(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
    {
        if (!captureEnabled || web.CoreWebView2 is null) return;
        try
        {
            using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
            var id = doc.RootElement.GetProperty("requestId").GetString() ?? "";
            if (!byRequest.TryGetValue(id, out var item)) return;
            if (doc.RootElement.TryGetProperty("encodedDataLength", out var len) && len.ValueKind == JsonValueKind.Number) item.Size = (long)len.GetDouble();
            await CaptureBodyAsync(item);
            AddOrUpdateItem(item);
        }
        catch (Exception ex) { Log.Write("loadingFinished", ex); }
    }

    private ResourceItem NewResource(string id, string url)
    {
        var item = new ResourceItem { RequestId = id, Url = url, Sequence = Interlocked.Increment(ref sequence) };
        FillDerived(item, "");
        return item;
    }

    private void FillDerived(ResourceItem item, string protocolType)
    {
        if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri))
        {
            item.Domain = uri.Host;
            item.Query = uri.Query;
            var name = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            item.FileName = string.IsNullOrWhiteSpace(name) ? SanitizeFileName(uri.Host + "-document.html") : SanitizeFileName(name);
        }
        else item.FileName = "resource.bin";

        var ext = Path.GetExtension(item.FileName).ToLowerInvariant();
        var mime = item.MimeType.ToLowerInvariant();
        item.ResourceType = Classify(ext, mime, protocolType);
        item.IsText = item.ResourceType is "JS" or "CSS" or "JSON" or "HTML" or "SVG" or "XHR" || mime.StartsWith("text/");
    }

    private static string Classify(string ext, string mime, string protocolType)
    {
        if (ext is ".js" or ".mjs" or ".map" || mime.Contains("javascript")) return "JS";
        if (ext == ".css" || mime.Contains("text/css")) return "CSS";
        if (ext == ".json" || mime.Contains("json")) return protocolType is "XHR" or "Fetch" ? "XHR" : "JSON";
        if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".avif" or ".ico" || mime.StartsWith("image/") && !mime.Contains("svg")) return "Images";
        if (ext == ".svg" || mime.Contains("svg")) return "SVG";
        if (ext is ".woff" or ".woff2" or ".ttf" or ".otf" or ".eot" || mime.Contains("font")) return "Fonts";
        if (protocolType is "XHR" or "Fetch") return "XHR";
        if (ext is ".html" or ".htm" || mime.Contains("text/html") || protocolType == "Document") return "HTML";
        return "Autres";
    }

    private async Task CaptureBodyAsync(ResourceItem item)
    {
        if (item.BodyCaptured || web.CoreWebView2 is null || string.IsNullOrWhiteSpace(item.RequestId) || string.IsNullOrWhiteSpace(bodiesDir)) return;
        var captureDir = bodiesDir;
        try
        {
            var json = await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.getResponseBody", JsonSerializer.Serialize(new { requestId = item.RequestId }));
            using var doc = JsonDocument.Parse(json);
            var body = doc.RootElement.GetProperty("body").GetString() ?? "";
            var base64 = doc.RootElement.TryGetProperty("base64Encoded", out var b) && b.GetBoolean();
            byte[] bytes = base64 ? Convert.FromBase64String(body) : Encoding.UTF8.GetBytes(body);
            if (captureDir != bodiesDir) return;
            var safe = $"{item.Sequence:0000}_{SanitizeFileName(item.FileName)}";
            var path = Path.Combine(captureDir, safe);
            Directory.CreateDirectory(captureDir);
            await File.WriteAllBytesAsync(path, bytes);
            item.BodyPath = path;
            item.Size = bytes.LongLength;
            item.Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        catch (Exception ex)
        {
            Log.Write("BODY", ex, item.Url);
        }
    }

    private void AddOrUpdateItem(ResourceItem item)
    {
        lock (itemGate)
        {
            var existing = items.FirstOrDefault(x => ReferenceEquals(x, item));
            if (existing is null) items.Add(item);
        }
        if (IsHandleCreated) BeginInvoke(RefreshGrid);
    }

    private async Task OpenSiteAsync()
    {
        if (exporting) return;
        if (!initialized || web.CoreWebView2 is null) return;
        var url = txtUrl.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            MessageBox.Show("Colle une adresse de site valide, par exemple https://exemple.ch", "Adresse invalide", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            StartNewSession(url);
            captureEnabled = true;
            chkContinuous.Checked = true;
            btnPause.Text = "PAUSE CAPTURE";
            SetStatus("🟠 Ouverture du site…");
            web.CoreWebView2.Navigate(url);
            await WaitForNavigationAndQuietAsync();
            await SaveDomFinalAsync();
            SetStatus("🟢 Site ouvert — choisis Scanner tout ou Sélectionner une zone");
        }
        catch (Exception ex)
        {
            Log.Write("OPEN", ex);
            SetStatus("🔴 Impossible d'ouvrir le site");
        }
    }

    private async Task ScanCurrentSiteAndCreateZipAsync()
    {
        if (exporting) return;
        if (string.IsNullOrWhiteSpace(sessionDir)) { SetStatus("Ouvre un site pour commencer une capture."); return; }
        targetHtml = null;
        targetSelector = null;
        targetSummary = null;
        lblTarget.Visible = false;
        btnTargetDone.Enabled = false;
        await CreateChatGptPackAsync(true);
    }

    private async Task StartVisualTargetingAsync()
    {
        if (web.CoreWebView2 is null) return;
        if (exporting || string.IsNullOrWhiteSpace(sessionDir)) return;

        targetHtml = null;
        targetSelector = null;
        targetSummary = null;
        lblTarget.Visible = false;
        btnTargetDone.Enabled = false;
        markerSequence = sequence;

        var script = """
(() => {
  if (window.__piiwiiTargetCleanup) window.__piiwiiTargetCleanup();
  const old = {el:null, outline:'', cursor: document.body.style.cursor};
  const hover = (e) => {
    if (old.el && old.el !== e.target) old.el.style.outline = old.outline;
    old.el = e.target; old.outline = e.target.style.outline;
    e.target.style.outline = '3px solid #2e7ae4';
    document.body.style.cursor = 'crosshair';
  };
  const selector = (el) => {
    if (el.id) return '#' + CSS.escape(el.id);
    const parts=[]; let n=el;
    while(n && n.nodeType===1 && parts.length<5){
      let p=n.tagName.toLowerCase();
      if(n.classList && n.classList.length) p += '.' + [...n.classList].slice(0,2).map(x=>CSS.escape(x)).join('.');
      if(n.parentElement){ const same=[...n.parentElement.children].filter(x=>x.tagName===n.tagName); if(same.length>1) p += ':nth-of-type('+(same.indexOf(n)+1)+')'; }
      parts.unshift(p); n=n.parentElement;
    }
    return parts.join(' > ');
  };
  const click = (e) => {
    e.preventDefault(); e.stopPropagation(); e.stopImmediatePropagation();
    const el=e.target;
    if (old.el) old.el.style.outline=old.outline;
    document.body.style.cursor=old.cursor;
    document.removeEventListener('mousemove',hover,true);
    document.removeEventListener('click',click,true);
    const data={selector:selector(el), tag:el.tagName, id:el.id||'', classes:el.className||'', text:(el.innerText||'').trim().slice(0,500), html:el.outerHTML};
    chrome.webview.postMessage('PIIWII_TARGET:' + JSON.stringify(data));
  };
  window.__piiwiiTargetCleanup=()=>{ if(old.el) old.el.style.outline=old.outline; document.body.style.cursor=old.cursor; document.removeEventListener('mousemove',hover,true); document.removeEventListener('click',click,true); };
  document.addEventListener('mousemove',hover,true);
  document.addEventListener('click',click,true);
})();
""";
        await web.CoreWebView2.ExecuteScriptAsync(script);
        SetStatus("🎯 Survole la page : la zone bleue sera sélectionnée quand tu cliqueras");
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = e.TryGetWebMessageAsString();
            if (!msg.StartsWith("PIIWII_TARGET:", StringComparison.Ordinal)) return;
            using var doc = JsonDocument.Parse(msg[14..]);
            var root = doc.RootElement;
            targetSelector = root.TryGetProperty("selector", out var s) ? s.GetString() : null;
            targetHtml = root.TryGetProperty("html", out var h) ? h.GetString() : null;
            var tag = root.TryGetProperty("tag", out var t) ? t.GetString() : "élément";
            var text = root.TryGetProperty("text", out var tx) ? tx.GetString() ?? "" : "";
            targetSummary = $"{tag} {targetSelector} {text}".Trim();
            lblTarget.Text = "✓ Zone sélectionnée : " + ShortText(targetSelector ?? tag ?? "élément", 60);
            lblTarget.Visible = true;
            btnTargetDone.Enabled = true;
            SetStatus("🟢 Zone sélectionnée — clique maintenant sur Extraire cette zone");
        }
        catch (Exception ex) { Log.Write("TARGET", ex); }
    }

    private async Task ExtractSelectedTargetAsync()
    {
        if (string.IsNullOrWhiteSpace(targetHtml) || string.IsNullOrWhiteSpace(sessionDir))
        {
            MessageBox.Show("Clique d'abord sur « Sélectionner une zone », puis choisis une partie de la page.", "Aucune zone sélectionnée", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            var targetDir = Path.Combine(sessionDir, "cible");
            Directory.CreateDirectory(targetDir);
            await File.WriteAllTextAsync(Path.Combine(targetDir, "zone-selectionnee.html"), targetHtml, Encoding.UTF8);
            var info = JsonSerializer.Serialize(new { url = initialUrl, selector = targetSelector, description = targetSummary, date = DateTime.Now }, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(Path.Combine(targetDir, "zone-selectionnee.json"), info, Encoding.UTF8);
            await SaveDomFinalAsync();
            await CreateChatGptPackAsync(true);
            SetStatus("🟢 ZIP ciblé créé — prêt à être envoyé dans ChatGPT");
        }
        catch (Exception ex)
        {
            Log.Write("TARGET_EXPORT", ex);
            SetStatus("🔴 Impossible de créer le ZIP ciblé");
        }
    }

    private static string ShortText(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private async Task AnalyzeAsync(bool autoPack)
    {
        if (exporting) return;
        if (!initialized || web.CoreWebView2 is null) return;
        var url = txtUrl.Text.Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            MessageBox.Show("Colle une URL http:// ou https:// valide.", "URL invalide", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            StartNewSession(url);
            SetStatus("🟠 Analyse en cours");
            if (chkNoCache.Checked) await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}");
            captureEnabled = true;
            web.CoreWebView2.Navigate(url);
            await WaitForNavigationAndQuietAsync();
            await SaveDomFinalAsync();
            SetStatus($"🟢 Analyse terminée — {CountItems()} ressources capturées");
            if (autoPack)
            {
                await FindEngineAsync();
                await CreateChatGptPackAsync(true);
            }
        }
        catch (Exception ex)
        {
            Log.Write("ANALYZE", ex);
            SetStatus("🔴 Analyse interrompue");
            MessageBox.Show("L'analyse a rencontré une erreur, mais les ressources déjà capturées restent disponibles.\n\n" + ex.Message,
                "Analyse", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void StartNewSession(string url)
    {
        TryDeleteSessionDirectory();
        targetHtml = null; targetSelector = null; targetSummary = null;
        initialUrl = url;
        sessionStarted = DateTime.Now;
        sequence = 0;
        markerSequence = 0;
        byRequest.Clear();
        lock (itemGate) items.Clear();
        var tempRoot = Path.Combine(Path.GetTempPath(), "PiiWii-Code-Capture");
        Directory.CreateDirectory(tempRoot);
        sessionDir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        bodiesDir = Path.Combine(sessionDir, "_bodies");
        Directory.CreateDirectory(bodiesDir);
        RefreshGrid();
    }

    private void TryDeleteSessionDirectory()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(sessionDir) && Directory.Exists(sessionDir)) Directory.Delete(sessionDir, true);
        }
        catch { }
    }

    private async Task WaitForNavigationAndQuietAsync()
    {
        if (web.CoreWebView2 is null) return;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<CoreWebView2NavigationCompletedEventArgs>? handler = null;
        handler = (_, _) => tcs.TrySetResult(true);
        web.CoreWebView2.NavigationCompleted += handler;
        try { await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(30))); }
        finally { web.CoreWebView2.NavigationCompleted -= handler; }

        var last = CountItems();
        var stableTicks = 0;
        for (var i = 0; i < 25; i++)
        {
            await Task.Delay(400);
            var now = CountItems();
            if (now == last) stableTicks++; else stableTicks = 0;
            last = now;
            SetStatus($"🟠 Chargement — {now} ressources détectées…");
            if (stableTicks >= 5) break;
        }
    }

    private async Task ReloadNoCacheAsync()
    {
        if (exporting || web.CoreWebView2 is null) return;
        try
        {
            await web.CoreWebView2.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}");
            web.Reload();
        }
        catch (Exception ex) { Log.Write("RELOAD", ex); }
    }

    private async Task SaveDomFinalAsync()
    {
        if (web.CoreWebView2 is null || string.IsNullOrWhiteSpace(sessionDir)) return;
        try
        {
            var result = await web.CoreWebView2.ExecuteScriptAsync("document.documentElement.outerHTML");
            var html = JsonSerializer.Deserialize<string>(result) ?? "";
            var dir = Path.Combine(sessionDir, "html");
            Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(Path.Combine(dir, "dom-final.html"), html, Encoding.UTF8);
            var main = SnapshotItems().FirstOrDefault(x => x.ResourceType == "HTML" && x.BodyCaptured);
            if (main?.BodyPath is not null) File.Copy(main.BodyPath, Path.Combine(dir, "initial.html"), true);
        }
        catch (Exception ex) { Log.Write("DOM", ex); }
    }

    private void RefreshGrid()
    {
        if (InvokeRequired) { BeginInvoke(RefreshGrid); return; }
        var q = txtSearch.Text.Trim();
        var type = cmbType.SelectedItem?.ToString() ?? "Tous";
        var data = SnapshotItems()
            .Where(x => type == "Tous" || type == "Autres" && x.ResourceType == "Autres" || x.ResourceType.Equals(type, StringComparison.OrdinalIgnoreCase))
            .Where(x => string.IsNullOrWhiteSpace(q) || x.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Url.Contains(q, StringComparison.OrdinalIgnoreCase) || ContentContains(x, q))
            .OrderBy(x => x.Sequence)
            .ToList();
        grid.DataSource = data;
        lblStats.Text = $"{(captureEnabled ? "● Capture active" : "Ⅱ Capture en pause")} • {SnapshotItems().Count} requêtes • {SnapshotItems().Count(x => x.ResourceType == "XHR")} Fetch/XHR • {SnapshotItems().Count(x => x.BodyCaptured)} réponses";
    }

    private static bool ContentContains(ResourceItem item, string q)
    {
        if (!item.IsText || !item.BodyCaptured || q.Length < 3 || item.Size > 3_000_000) return false;
        try { return File.ReadAllText(item.BodyPath!, Encoding.UTF8).Contains(q, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private List<ResourceItem> SnapshotItems()
    {
        lock (itemGate) return items.Distinct().ToList();
    }

    private int CountItems() { lock (itemGate) return items.Count; }

    private ResourceItem? SelectedItem => grid.CurrentRow?.DataBoundItem as ResourceItem;

    private async Task DownloadSelectedAsync()
    {
        var item = SelectedItem;
        if (item is null) return;
        if (!item.BodyCaptured) await CaptureBodyAsync(item);
        if (!item.BodyCaptured)
        {
            MessageBox.Show("Impossible de récupérer le corps exact de cette ressource.", "Téléchargement", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        using var dlg = new SaveFileDialog { FileName = item.FileName, Filter = "Tous les fichiers|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            File.Copy(item.BodyPath!, dlg.FileName, true);
            SetStatus("🟢 Fichier enregistré");
        }
    }

    private async Task DownloadAllAsync()
    {
        if (string.IsNullOrWhiteSpace(sessionDir)) return;
        var snapshot = SnapshotItems();
        var ok = 0; var fail = 0; var ignored = 0;
        foreach (var item in snapshot)
        {
            try
            {
                if (!item.BodyCaptured) await CaptureBodyAsync(item);
                if (!item.BodyCaptured) { fail++; continue; }
                var dir = Path.Combine(sessionDir, FolderFor(item.ResourceType));
                Directory.CreateDirectory(dir);
                var name = UniqueFileName(dir, item.FileName);
                File.Copy(item.BodyPath!, Path.Combine(dir, name), true);
                ok++;
            }
            catch { fail++; }
        }
        await SaveDomFinalAsync();
        await ExportHarAsync(false);
        await WriteReportAsync(ok, fail, ignored);
        SetStatus($"🟢 Export terminé — Réussis {ok}, échecs {fail}, ignorés {ignored}");
        Process.Start(new ProcessStartInfo("explorer.exe", sessionDir) { UseShellExecute = true });
    }

    private static string FolderFor(string type) => type switch
    {
        "JS" => "js", "CSS" => "css", "JSON" => "json", "XHR" => "xhr", "SVG" => "svg",
        "Images" => "images", "Fonts" => "fonts", "HTML" => "html", _ => "autres"
    };

    private async Task WaitForCaptureQuietAsync()
    {
        int last = CountItems(), stable = 0;
        for (int i = 0; i < 16; i++)
        {
            await Task.Delay(250);
            int count = CountItems();
            stable = count == last ? stable + 1 : 0;
            last = count;
            if (stable >= 4) break;
        }
    }

    private async Task ExportNetworkOnlyAsync()
    {
        if (exporting || string.IsNullOrWhiteSpace(sessionDir)) return;
        exporting = true;
        try
        {
            await WaitForCaptureQuietAsync();
            var file = await ExportHarAsync(true);
            if (file != null) SetStatus("🟢 HAR exporté sans recharger le site — vérifie les données avant partage");
        }
        finally { exporting = false; }
    }

    private static bool Sensitive(string name)
    {
        var k = new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return k.Contains("token") || k.Contains("password") || k.Contains("secret") ||
            k.Contains("cookie") || k.Contains("authorization") || k.Contains("session") ||
            k.Contains("captcha") || k.Contains("csrf") || k.Contains("apikey") ||
            k.Contains("email") || k.Contains("phone") || k.Contains("address") ||
            k.Contains("firstname") || k.Contains("lastname") || k.Contains("credential") ||
            k == "pin" || k == "key" || k == "signature" || k == "code" ||
            k == "owner" || k == "name" || k == "username" || k == "login";
    }

    private static object? Scrub(JsonElement x)
    {
        switch (x.ValueKind)
        {
            case JsonValueKind.Object:
                var result = new Dictionary<string, object?>();
                foreach (var p in x.EnumerateObject())
                    result[p.Name] = Sensitive(p.Name) ? "[REDACTED]" : Scrub(p.Value);
                return result;
            case JsonValueKind.Array: return x.EnumerateArray().Select(Scrub).ToArray();
            case JsonValueKind.String:
                var value = x.GetString() ?? "";
                if (value.Length > 4096 || value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                    System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+$"))
                    return "[REDACTED]";
                return value;
            case JsonValueKind.Number: return x.Clone();
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            default: return null;
        }
    }

    private static string? SafeJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2_000_000) return null;
        try { using var d = JsonDocument.Parse(value); return JsonSerializer.Serialize(Scrub(d.RootElement)); }
        catch { return null; }
    }

    private static string SafeUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return "[URL non HTTP omise]";
        return u.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
    }

    private static object[] ParseQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<object>();
        return query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var kv = p.Split('=', 2);
            return (object)new { name = Uri.UnescapeDataString(kv[0]), value = "[REDACTED]" };
        }).ToArray();
    }

    private static string? ReadSafeResponse(ResourceItem item)
    {
        if (!item.BodyCaptured || !item.MimeType.Contains("json", StringComparison.OrdinalIgnoreCase) || item.Size > 2_000_000) return null;
        try { return SafeJson(File.ReadAllText(item.BodyPath!, Encoding.UTF8)); }
        catch { return null; }
    }

    private async Task<string?> ExportHarAsync(bool choosePath)
    {
        if (string.IsNullOrWhiteSpace(sessionDir)) return null;
        var path = Path.Combine(sessionDir, "network.har");
        if (choosePath)
        {
            using var dlg = new SaveFileDialog { FileName = "network.har", Filter = "HAR|*.har|Tous les fichiers|*.*" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return null;
            path = dlg.FileName;
        }
        var entries = SnapshotItems().Select(x => new
        {
            startedDateTime = x.Time.ToUniversalTime().ToString("O"),
            time = -1,
            request = new { method = x.Method, url = SafeUrl(x.Url), httpVersion = "", headers = Array.Empty<object>(), queryString = ParseQuery(x.Query), cookies = Array.Empty<object>(), headersSize = -1, bodySize = -1, postData = x.RequestJson == null ? null : new { mimeType = "application/json", text = x.RequestJson } },
            response = new { status = x.Status, statusText = x.Failure ?? "", httpVersion = "", headers = Array.Empty<object>(), cookies = Array.Empty<object>(), content = new { size = x.Size, mimeType = x.MimeType, text = ReadSafeResponse(x) }, redirectURL = x.RedirectUrl == null ? "" : SafeUrl(x.RedirectUrl), headersSize = -1, bodySize = x.Size },
            cache = new { }, timings = new { send = -1, wait = -1, receive = -1 },
            _resourceType = x.ResourceType, _bodyCaptured = x.BodyCaptured, _failure = x.Failure
        }).ToArray();
        var har = new { log = new { version = "1.2", creator = new { name = "PiiWii Code Capture", version = "1.2.6" }, pages = Array.Empty<object>(), entries, comment = "Filtrage des en-têtes, cookies, paramètres URL et clés JSON sensibles. Vérification humaine indispensable. Les réponses non JSON et champs sensibles sont omis. Les timings non mesurés valent -1." } };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(har, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }), Encoding.UTF8);
        if (choosePath) SetStatus("🟢 HAR exporté");
        return path;
    }

    private void CopySelectedUrl()
    {
        var item = SelectedItem;
        if (item is null) return;
        try { Clipboard.SetText(item.Url); SetStatus("🟢 URL copiée"); } catch { }
    }

    private async Task FindEngineAsync()
    {
        var terms = new[] { "shape", "silhouette", "shapePixelate", "emoji", "mask", "matrix", "qr", "canvas", "finder", "module", "dotType" };
        var scored = new List<(ResourceItem item, int score, List<string> hits)>();
        foreach (var item in SnapshotItems().Where(x => x.ResourceType == "JS"))
        {
            if (!item.BodyCaptured) await CaptureBodyAsync(item);
            if (!item.BodyCaptured || item.Size > 15_000_000) continue;
            try
            {
                var text = await File.ReadAllTextAsync(item.BodyPath!, Encoding.UTF8);
                var hits = terms.Where(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var score = hits.Sum(h => h.Equals("qr", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
                if (score > 0) scored.Add((item, score, hits));
            }
            catch { }
        }

        var top = scored.OrderByDescending(x => x.score).ThenBy(x => x.item.FileName).Take(15).ToList();
        if (top.Count == 0)
        {
            SetStatus("🟢 Capture prête");
            return;
        }

        var best = top[0].item.FileName;
        txtSearch.Text = Path.GetFileNameWithoutExtension(best).Split('.')[0];
        SetStatus($"🟢 Code principal probable : {best}");
    }

    private void MarkCurrentState()
    {
        markerSequence = sequence;
        SetStatus($"🟢 Marqueur posé après {markerSequence} requêtes");
    }

    private async Task<string?> CreateChatGptPackAsync(bool reveal)
    {
        if (exporting || string.IsNullOrWhiteSpace(sessionDir)) return null;
        exporting = true;
        btnFindCode.Enabled = false;
        btnPack.Enabled = false;
        btnTargetDone.Enabled = false;
        btnOpenSite.Enabled = false;
        try
        {
        // Snapshot the current page before any lengthy export work, without navigating.
        await SaveDomFinalAsync();
        await DownloadAllToSessionSilentlyAsync();
        var snapshot = SnapshotItems();
        var jsInteresting = await ScoreJsAsync(snapshot);
        var readme = new StringBuilder();
        readme.AppendLine("PIIWII CODE CAPTURE - PACK POUR CHATGPT");
        readme.AppendLine("======================================");
        readme.AppendLine($"URL analysée : {initialUrl}");
        readme.AppendLine($"Date : {sessionStarted:yyyy-MM-dd HH:mm:ss}");
        readme.AppendLine($"Nombre de ressources capturées : {snapshot.Count}");
        if (!string.IsNullOrWhiteSpace(targetSelector))
        {
            readme.AppendLine();
            readme.AppendLine("MODE CIBLÉ");
            readme.AppendLine($"Sélecteur : {targetSelector}");
            readme.AppendLine($"Description : {targetSummary}");
            readme.AppendLine("Le dossier cible contient exactement l'élément sélectionné sur la page.");
        }
        readme.AppendLine();
        readme.AppendLine("JS intéressants détectés :");
        var idx = 1;
        foreach (var x in jsInteresting.Take(12)) readme.AppendLine($"{idx++}. {x.item.FileName} (score {x.score})");
        readme.AppendLine();
        readme.AppendLine("Objectif : analyser le code de la page ou de la zone sélectionnée.");
        await File.WriteAllTextAsync(Path.Combine(sessionDir, "CHATGPT-README.txt"), readme.ToString(), Encoding.UTF8);
        await WriteResourceListAsync(snapshot);
        await WriteHashesAsync(sessionDir);

        Directory.CreateDirectory(Log.Root);
        var site = GetSiteSlug();
        var zip = Path.Combine(Log.Root, $"PiiWii-Code-Capture-{site}-{DateTime.Now:yyyy-MM-dd-HHmmssfff}-{Guid.NewGuid():N}.zip");
        // Pack a stable copy; the live session is never deleted or restarted by export.
        var staging = Path.Combine(Path.GetTempPath(), "PiiWii-Code-Capture-Export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var file in Directory.EnumerateFiles(sessionDir, "*", SearchOption.AllDirectories).ToArray())
            {
                var relative = Path.GetRelativePath(sessionDir, file);
                if (relative.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(staging, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, true);
            }
            await WriteHashesAsync(staging);
            await Task.Run(() => ZipFile.CreateFromDirectory(staging, zip, CompressionLevel.Optimal, false));
        }
        finally { try { Directory.Delete(staging, true); } catch { } }
        lastExportPath = zip;
        btnOpenExport.Enabled = true;
        if (reveal) SetStatus($"🟢 ZIP créé : {Path.GetFileName(zip)} — page et capture conservées");
        return zip;
        }
        catch (Exception ex) { Log.Write("EXPORT", ex); SetStatus("🔴 Export interrompu — page et capture conservées"); return null; }
        finally
        {
            exporting = false;
            btnFindCode.Enabled = true;
            btnPack.Enabled = true;
            btnOpenSite.Enabled = true;
            btnTargetDone.Enabled = !string.IsNullOrWhiteSpace(targetHtml);
        }
    }

    private string GetSiteSlug()
    {
        try
        {
            var host = new Uri(initialUrl).Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host[4..];
            return SanitizeFileName(host).Replace(' ', '-');
        }
        catch { return "site"; }
    }

    private async Task DownloadAllToSessionSilentlyAsync()
    {
        var packItems = await GetItemsForPackAsync();
        foreach (var item in packItems)
        {
            try
            {
                if (!item.BodyCaptured) await CaptureBodyAsync(item);
                if (!item.BodyCaptured) continue;
                var dir = Path.Combine(sessionDir, FolderFor(item.ResourceType));
                Directory.CreateDirectory(dir);
                var dst = Path.Combine(dir, $"{item.Sequence:0000}_{SanitizeFileName(item.FileName)}");
                if (!File.Exists(dst)) File.Copy(item.BodyPath!, dst, false);
            }
            catch { }
        }
        await ExportHarAsync(false);
    }

    private async Task<List<ResourceItem>> GetItemsForPackAsync()
    {
        var all = SnapshotItems();
        if (string.IsNullOrWhiteSpace(targetHtml)) return all;

        var tokenSource = (targetSelector + " " + targetSummary).ToLowerInvariant();
        var tokens = tokenSource.Split(new[] { ' ', '.', '#', '>', ':', '[', ']', '(', ')', '/', '\\', '-', '_', '"', '\'', '=' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(x => x.Length >= 4)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(24)
            .ToArray();
        var selected = new List<ResourceItem>();
        foreach (var item in all)
        {
            if (item.Sequence > markerSequence)
            {
                selected.Add(item);
                continue;
            }
            if (item.ResourceType is not ("JS" or "CSS" or "JSON" or "XHR" or "SVG")) continue;
            if (!item.BodyCaptured) await CaptureBodyAsync(item);
            if (!item.BodyCaptured || item.Size > 12_000_000) continue;
            try
            {
                var text = await File.ReadAllTextAsync(item.BodyPath!, Encoding.UTF8);
                if (tokens.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase))) selected.Add(item);
            }
            catch { }
        }
        if (selected.Count == 0)
        {
            selected.AddRange(all.Where(x => x.ResourceType is "JS" or "CSS").Take(20));
        }
        return selected.Distinct().ToList();
    }

    private async Task<List<(ResourceItem item, int score)>> ScoreJsAsync(List<ResourceItem> snapshot)
    {
        var terms = new[] { "shape", "silhouette", "shapePixelate", "emoji", "mask", "matrix", "qr", "canvas", "finder", "module", "dotType" };
        var list = new List<(ResourceItem item, int score)>();
        foreach (var item in snapshot.Where(x => x.ResourceType == "JS" && x.BodyCaptured))
        {
            try
            {
                var text = await File.ReadAllTextAsync(item.BodyPath!, Encoding.UTF8);
                var score = terms.Count(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(targetSummary))
                {
                    var targetTokens = targetSummary.Split(new[] { ' ', '.', '#', '>', ':', '-', '_' }, StringSplitOptions.RemoveEmptyEntries).Where(x => x.Length >= 4).Take(12);
                    score += targetTokens.Count(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)) * 2;
                }
                if (score > 0) list.Add((item, score));
            }
            catch { }
        }
        return list.OrderByDescending(x => x.score).ToList();
    }

    private async Task WriteResourceListAsync(List<ResourceItem> snapshot)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Type\tStatus\tTaille\tSHA-256\tFichier\tURL");
        foreach (var x in snapshot.OrderBy(x => x.Sequence)) sb.AppendLine($"{x.ResourceType}\t{x.Status}\t{x.Size}\t{x.Sha256}\t{x.FileName}\t{x.Url}");
        await File.WriteAllTextAsync(Path.Combine(sessionDir, "resources.tsv"), sb.ToString(), Encoding.UTF8);
    }

    private async Task WriteReportAsync(int ok, int fail, int ignored)
    {
        var sb = new StringBuilder();
        sb.AppendLine("PiiWii Code Capture 1.2.6");
        sb.AppendLine($"URL : {initialUrl}");
        sb.AppendLine($"Date : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Ressources : {CountItems()}");
        sb.AppendLine($"Réussis : {ok}");
        sb.AppendLine($"Échecs : {fail}");
        sb.AppendLine($"Ignorés : {ignored}");
        await File.WriteAllTextAsync(Path.Combine(sessionDir, "rapport.txt"), sb.ToString(), Encoding.UTF8);
    }

    private static async Task WriteHashesAsync(string root)
    {
        var sb = new StringBuilder();
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                await using var stream = File.OpenRead(file);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
                sb.AppendLine($"{hash}  {Path.GetRelativePath(root, file)}");
            }
            catch { }
        }
        await File.WriteAllTextAsync(Path.Combine(root, "SHA256SUMS.txt"), sb.ToString(), Encoding.UTF8);
    }

    private void SetStatus(string text)
    {
        if (InvokeRequired) { BeginInvoke(() => SetStatus(text)); return; }
        lblStatus.Text = text;
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "resource.bin";
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Length > 180 ? name[..180] : name;
    }

    private static string UniqueFileName(string dir, string name)
    {
        name = SanitizeFileName(name);
        var path = Path.Combine(dir, name);
        if (!File.Exists(path)) return name;
        var stem = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name);
        for (var i = 2; i < 10000; i++)
        {
            var candidate = $"{stem}_{i}{ext}";
            if (!File.Exists(Path.Combine(dir, candidate))) return candidate;
        }
        return Guid.NewGuid().ToString("N") + ext;
    }
}
