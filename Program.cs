using System.Net.Http.Json;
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
    readonly TabControl tabs = new() { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
    readonly ToolStrip bar = new() { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6), ForeColor = Color.White };
    readonly ToolStripTextBox address = new() { AutoSize = false, Width = 600 };
    readonly HttpClient http = new();
    CoreWebView2Environment env;

    public Browser(string start)
    {
        Text = "Lumen"; Width = 1280; Height = 820; KeyPreview = true;
        Directory.CreateDirectory(Data);
        Add("←", () => View?.GoBack()); Add("→", () => View?.GoForward()); Add("⟳", () => View?.Reload());
        bar.Items.Add(address);
        Add("✳ Overview", async () => await Overview());
        Add("+", async () => await NewTab(Home));
        var menu = new ToolStripDropDownButton("⋮") { ForeColor = Color.White };
        void Item(string text, Action act) => menu.DropDownItems.Add(text, null, (_, _) => act());
        Item("New private tab", async () => await NewTab(Home, true));
        Item("Close tab (Ctrl+W)", CloseTab);
        Item("Claude API key", () => SaveKey("claude"));
        Item("Gemini API key", () => SaveKey("gemini"));
        Item("Use Claude", () => Write("provider", "claude"));
        Item("Use Gemini", () => Write("provider", "gemini"));
        foreach (var (name, hex) in new[] { ("Clay", "#d9714f"), ("Ocean", "#1e6fd9"), ("Forest", "#2e8b57"), ("Grape", "#7b4fd6"),
            ("Rose", "#e0527e"), ("Sunset", "#f07b2c"), ("Midnight", "#5661b3"), ("Gold", "#c99a14"), ("Teal", "#139c9c"), ("Crimson", "#c42b3a") })
            Item("Theme: " + name, () => { Write("theme", hex); Tint(); });
        bar.Items.Add(menu);
        Controls.Add(tabs); Controls.Add(bar);
        Tint();

        address.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Go(address.Text); } };
        address.TextBox.MouseUp += (_, _) => { if (address.SelectionLength == 0) address.SelectAll(); };
        tabs.SelectedIndexChanged += (_, _) => address.Text = View?.Source?.ToString() ?? "";
        KeyDown += async (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.T) await NewTab(Home);
            if (e.Control && e.KeyCode == Keys.W) CloseTab();
            if (e.Control && e.KeyCode == Keys.L) { address.Focus(); address.SelectAll(); }
        };
        Resize += (_, _) => address.Width = Math.Max(200, ClientSize.Width - 320);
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

    WebView2 View => tabs.SelectedTab?.Controls[0] as WebView2;

    void Add(string text, Action act) =>
        bar.Items.Add(new ToolStripButton(text, null, (_, _) => act()) { ForeColor = Color.White });

    void Tint()
    {
        bar.BackColor = ColorTranslator.FromHtml(Read("theme", "#d9714f"));
    }

    async Task<WebView2> NewTab(string url, bool isPrivate = false)
    {
        var view = new WebView2 { Dock = DockStyle.Fill };
        var page = new TabPage(isPrivate ? "🕶 Private" : "New tab");
        page.Controls.Add(view);
        tabs.TabPages.Add(page);
        tabs.SelectedTab = page;
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = isPrivate;
        await view.EnsureCoreWebView2Async(env, options);
        var core = view.CoreWebView2;
        core.DocumentTitleChanged += (_, _) =>
        {
            var t = core.DocumentTitle;
            page.Text = (isPrivate ? "🕶 " : "") + (t.Length > 24 ? t[..24] : t);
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
        core.WindowCloseRequested += (_, _) => Remove(page);
        if (url != null) core.Navigate(url);
        return view;
    }

    void Remove(TabPage page)
    {
        tabs.TabPages.Remove(page);
        page.Dispose();
        if (tabs.TabCount == 0) Close();
    }

    void CloseTab() { if (tabs.SelectedTab != null) Remove(tabs.SelectedTab); }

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

    async Task Overview()
    {
        var view = View;
        if (view?.CoreWebView2 == null) return;
        var source = view.Source;
        var query = source.Host == "www.google.com" ? HttpUtility.ParseQueryString(source.Query)["q"] : null;
        if (query == null) { MessageBox.Show("Search for something first."); return; }
        var provider = Read("provider", "claude");
        var saved = Read("key-" + provider, "");
        if (saved == "") { MessageBox.Show($"Add your {provider} key from the ⋮ menu."); return; }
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
