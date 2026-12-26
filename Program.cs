using System.Drawing.Drawing2D;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new Browser(args.Length > 0 && args[0].StartsWith("http") ? args[0] : null));
    }
}

class Browser : Form
{
    const string Home = "https://www.google.com/";
    static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenWebView2");
    static readonly Color Frame = Color.FromArgb(24, 25, 28), Surface = Color.FromArgb(43, 45, 49), Ink = Color.FromArgb(232, 234, 237);
    readonly FlowLayoutPanel strip = new() { Dock = DockStyle.Top, Height = 44, WrapContents = false, AutoScroll = false, BackColor = Frame, Padding = new Padding(8, 8, 8, 0) };
    readonly TableLayoutPanel bar = new() { Dock = DockStyle.Top, Height = 54, ColumnCount = 7, BackColor = Surface, Padding = new Padding(8) };
    readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = Frame };
    readonly TextBox address = new() { BorderStyle = BorderStyle.None, BackColor = Frame, ForeColor = Ink, Dock = DockStyle.Fill, PlaceholderText = "Search Google or type an address" };
    readonly List<(Button Head, WebView2 View)> tabs = new();
    WebView2 View;
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int dark = 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }
    readonly HttpClient http = new();
    CoreWebView2Environment env;

    public Browser(string start)
    {
        Text = "Lumen"; Width = 1280; Height = 820; KeyPreview = true;
        Directory.CreateDirectory(Data);
        Font = new Font("Segoe UI", 10.5f);
        foreach (var width in new[] { 40, 40, 40 }) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var width in new[] { 120, 40, 40 }) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, width));
        bar.Controls.Add(Flat("←", () => View?.GoBack()), 0, 0);
        bar.Controls.Add(Flat("→", () => View?.GoForward()), 1, 0);
        bar.Controls.Add(Flat("⟳", () => View?.Reload()), 2, 0);
        var box = new Panel { Dock = DockStyle.Fill, BackColor = Frame, Padding = new Padding(16, 8, 16, 0), Margin = new Padding(6, 0, 6, 0) };
        box.Controls.Add(address);
        box.Resize += (_, _) => Round(box, box.Height);
        bar.Controls.Add(box, 3, 0);
        bar.Controls.Add(Flat("✳ Overview", async () => await Overview(View)), 4, 0);
        bar.Controls.Add(Flat("+", async () => await NewTab(Home)), 5, 0);
        var menu = new ContextMenuStrip { BackColor = Surface, ForeColor = Ink, ShowImageMargin = false, RenderMode = ToolStripRenderMode.System };
        var menu = new ToolStripDropDownButton("⋮") { ForeColor = Color.White };
        void Item(string text, Action act) => menu.Items.Add(text, null, (_, _) => act());
        Item("New private tab", async () => await NewTab(Home, true));
        Item("Close tab (Ctrl+W)", CloseTab);
        Item("Automatic overviews on or off", () => { var on = Read("auto", "on") == "on"; Write("auto", on ? "off" : "on"); MessageBox.Show("Automatic overviews are " + (on ? "off" : "on")); });
        Item("Claude API key", () => SaveKey("claude"));
        Item("Gemini API key", () => SaveKey("gemini"));
        Item("Use Claude", () => Write("provider", "claude"));
        Item("Use Gemini", () => Write("provider", "gemini"));
        foreach (var (name, hex) in new[] { ("Clay", "#d9714f"), ("Ocean", "#1e6fd9"), ("Forest", "#2e8b57"), ("Grape", "#7b4fd6"),
            ("Rose", "#e0527e"), ("Sunset", "#f07b2c"), ("Midnight", "#5661b3"), ("Gold", "#c99a14"), ("Teal", "#139c9c"), ("Crimson", "#c42b3a") })
            Item("Theme: " + name, () => { Write("theme", hex); Tint(); });
        Button more = null;
        more = Flat("⋮", () => menu.Show(more, new Point(0, more.Height)));
        bar.Controls.Add(more, 6, 0);
        Controls.Add(content); Controls.Add(bar); Controls.Add(strip);
        BackColor = Frame;

        address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Go(address.Text); } };
        address.MouseUp += (_, _) => { if (address.SelectionLength == 0) address.SelectAll(); };
        KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.T) await NewTab(Home);
            if (e.Control && e.KeyCode == Keys.W) CloseTab();
            if (e.Control && e.KeyCode == Keys.L) { address.Focus(); address.SelectAll(); }
        };
        Resize += (_, _) => Layout_();
        Load += async (_, _) =>
        {
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, Data);
                await NewTab(start ?? Home);
            }
            catch (Exception ex) { MessageBox.Show("Couldn't start the Edge engine: " + ex.Message); }
        };
    }

    Button Flat(string text, Action act)
    {
        var b = new Button { Text = text, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, ForeColor = Ink, Margin = Padding.Empty, TabStop = false };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(70, 72, 78);
        b.Click += (_, _) => act();
        return b;
    }

    static void Round(Control c, int diameter)
    {
        var d = Math.Max(2, Math.Min(diameter, c.Height));
        using var path = new GraphicsPath();
        path.AddArc(0, 0, d, d, 180, 90); path.AddArc(c.Width - d, 0, d, d, 270, 90);
        path.AddArc(c.Width - d, c.Height - d, d, d, 0, 90); path.AddArc(0, c.Height - d, d, d, 90, 90);
        path.CloseFigure();
        c.Region = new Region(path);
    }

    void Layout_()
    {
        if (tabs.Count == 0) return;
        var width = Math.Min(230, (strip.Width - 20) / tabs.Count - 4);
        foreach (var t in tabs) { t.Head.Width = Math.Max(40, width); Round(t.Head, 20); }
    }

    void Select_(WebView2 view)
    {
        View = view;
        view.BringToFront();
        address.Text = view.Source?.ToString() ?? "";
        Tint();
    }

    void Tint()
    {
        var accent = ColorTranslator.FromHtml(Read("theme", "#d9714f"));
        foreach (var t in tabs) t.Head.BackColor = t.View == View ? accent : Surface;
    }

    async Task<WebView2> NewTab(string url, bool isPrivate = false)
    {
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Frame };
        Button head = null;
        head = Flat(isPrivate ? "🕶 Private" : "New tab", () => Select_(view));
        head.Dock = DockStyle.None; head.Height = 36; head.AutoEllipsis = true; head.Margin = new Padding(0, 0, 4, 0);
        head.MouseUp += (_, e) => { if (e.Button == MouseButtons.Middle) Remove(view); };
        tabs.Add((head, view));
        strip.Controls.Add(head);
        content.Controls.Add(view);
        Select_(view);
        Layout_();
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = isPrivate;
        await view.EnsureCoreWebView2Async(env, options);
        var core = view.CoreWebView2;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.NavigationCompleted += async (_, _) => { if (Read("auto", "on") == "on") await Overview(view, true); };
        core.DocumentTitleChanged += (_, _) =>
        {
            var t = core.DocumentTitle;
            head.Text = (isPrivate ? "🕶 " : "") + t;
        };
        core.SourceChanged += (_, _) => { if (View == view) address.Text = core.Source; };
        // Real pop-ups, so "Sign in with Google" can report back to the page
        core.NewWindowRequested += async (_, e) =>
        {
            var wait = e.GetDeferral();
            var popup = await NewTab(null, isPrivate);
            e.NewWindow = popup.CoreWebView2;
            e.Handled = true;
            wait.Complete();
        };
        core.WindowCloseRequested += (_, _) => Remove(view);
        if (url != null) core.Navigate(url);
        return view;
    }

    void Remove(WebView2 view)
    {
        var i = tabs.FindIndex(t => t.View == view);
        if (i < 0) return;
        var head = tabs[i].Head;
        tabs.RemoveAt(i);
        head.Dispose(); view.Dispose();
        if (tabs.Count == 0) { Close(); return; }
        if (View == view) Select_(tabs[Math.Min(i, tabs.Count - 1)].View);
        Layout_();
    }

    void CloseTab() { if (View != null) Remove(View); }

    void Go(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || View?.CoreWebView2 == null) return;
        var url = text.Contains("://") ? text
            : text.Contains('.') && !text.Contains(' ') ? "https://" + text
            : "https://www.google.com/search?udm=14&q=" + Uri.EscapeDataString(text);
        try { View.CoreWebView2.Navigate(url); }
        catch (ArgumentException) { MessageBox.Show("That address doesn't look right."); }
    }

    static string Read(string name, string fallback)
    {
        var file = Path.Combine(Data, name + ".txt");
        return File.Exists(file) ? File.ReadAllText(file) : fallback;
    }

    static void Write(string name, string value) => File.WriteAllText(Path.Combine(Data, name + ".txt"), value);

    // Keys are encrypted so only your Windows account can read them
    void SaveKey(string provider)
    {
        using var box = new Form { Text = provider + " API key", Width = 420, Height = 140, StartPosition = FormStartPosition.CenterParent };
        var input = new TextBox { Dock = DockStyle.Top, UseSystemPasswordChar = true };
        var ok = new Button { Text = "Save", Dock = DockStyle.Bottom, DialogResult = DialogResult.OK };
        box.Controls.Add(input); box.Controls.Add(ok); box.AcceptButton = ok;
        if (box.ShowDialog(this) != DialogResult.OK || input.Text.Trim() == "") return;
        var secret = ProtectedData.Protect(Encoding.UTF8.GetBytes(input.Text.Trim()), null, DataProtectionScope.CurrentUser);
        Write("key-" + provider, Convert.ToBase64String(secret));
    }

    async Task Overview(WebView2 view, bool automatic = false)
    {
        if (view?.CoreWebView2 == null) return;
        var source = view.Source;
        var query = source.Host == "www.google.com" ? HttpUtility.ParseQueryString(source.Query)["q"] : null;
        if (query == null || source.AbsolutePath != "/search") { if (!automatic) MessageBox.Show("Search for something first."); return; }
        var provider = Read("provider", "claude");
        var saved = Read("key-" + provider, "");
        if (saved == "") { await Card(view, $"Add your {provider} key from the ⋮ menu."); return; }
        await Card(view, "Thinking…");
        string answer;
        try
        {
            var key = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser));
            var ask = "Give a search overview in under 100 words, plain text. Say if unsure. Query: " + query;
            var claude = provider == "claude";
            var request = new HttpRequestMessage(HttpMethod.Post, claude ? "https://api.anthropic.com/v1/messages"
                : "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent");
            if (claude)
            {
                request.Headers.Add("x-api-key", key);
                request.Headers.Add("anthropic-version", "2023-06-01");
                request.Content = JsonContent.Create(new { model = "claude-haiku-5-5", max_tokens = 1000, messages = new[] { new { role = "user", content = ask } } });
            }
            else
            {
                request.Headers.Add("x-goog-api-key", key);
                request.Content = JsonContent.Create(new { contents = new[] { new { parts = new[] { new { text = ask } } } } });
            }
            using var reply = await http.SendAsync(request);
            reply.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            var parts = claude ? json.RootElement.GetProperty("content")
                : json.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
            answer = string.Concat(parts.EnumerateArray().Select(p => p.TryGetProperty("text", out var t) ? t.GetString() : ""));
        }
        catch (Exception) { answer = "Couldn't get an overview. Check your key, credit and connection."; }
        if (!view.IsDisposed && view.Source == source) await Card(view, answer);
    }

    static Task Card(WebView2 view, string text) => view.CoreWebView2.ExecuteScriptAsync($$"""
        (() => { let c = document.getElementById('lumen');
          if (!c) { c = document.createElement('div'); c.id = 'lumen';
            (document.getElementById('rcnt') || document.body).prepend(c); }
          c.style.cssText = 'margin:16px;padding:16px;max-width:700px;border-radius:16px;white-space:pre-wrap;border:2px solid {{Read("theme", "#d9714f")}}';
          c.textContent = {{JsonSerializer.Serialize("✳ Overview\n" + text)}}; })()
        """);
}
