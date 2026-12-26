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

partial class Browser : Form
{
    const string Home = "https://www.google.com/";
    static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LumenWebView2");
    static readonly Color Frame = Color.FromArgb(24, 25, 28), Surface = Color.FromArgb(43, 45, 49), Ink = Color.FromArgb(232, 234, 237);
    readonly WebView2 ui = new() { Dock = DockStyle.Bottom, DefaultBackgroundColor = Frame };
    readonly Panel content = new() { Dock = DockStyle.Fill, BackColor = Frame };
    readonly List<(WebView2 View, bool Private)> tabs = new();
    readonly ContextMenuStrip menu = new() { BackColor = Surface, ForeColor = Ink, ShowImageMargin = false, RenderMode = ToolStripRenderMode.System };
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
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
        void Item(string text, Action act) => menu.Items.Add(text, null, (_, _) => act());
        Item("New private tab", async () => await NewTab(null, true));
        Item("Bookmarks", () => ShowList("Bookmarks", Bookmarks()));
        Item("History", () => ShowList("History", History()));
        Item("Downloads", () => View?.CoreWebView2.OpenDefaultDownloadDialog());
        Item("Chrome Web Store", () => Go("https://chromewebstore.google.com/"));
        Item("Install this extension", async () => await InstallFromStore());
        Item("Extensions", async () => await Extensions());
        Item("Settings", async () => await Settings());
        Controls.Add(content); Controls.Add(ui);
        BackColor = Frame;
        Load += async (_, _) =>
        {
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, Data, new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
                ui.Height = LogicalToDeviceUnits(108);
                await ui.EnsureCoreWebView2Async(env);
                ui.CoreWebView2.WebMessageReceived += async (_, e) => await Command(e.TryGetWebMessageAsString());
                ui.CoreWebView2.NavigationCompleted += (_, _) => Draw();
                ui.NavigateToString(Bar);
                Apply();
                await Restore(start);
                FormClosing += (_, _) => SaveSession();
                if (Read("repo", "") != "") { await Sync(); Draw(); }
            }
            catch (Exception ex) { MessageBox.Show("Couldn't start the Edge engine: " + ex.Message); }
        };
    }

    async Task Command(string message)
    {
        var parts = message.Split('|', 2);
        var arg = parts.Length > 1 ? parts[1] : "";
        switch (parts[0])
        {
            case "back": View?.GoBack(); break;
            case "forward": View?.GoForward(); break;
            case "reload": View?.Reload(); break;
            case "home": if (View != null) ShowHome(View); break;
            case "go": Go(arg); break;
            case "new": await NewTab(null); break;
            case "select": Select_(tabs[int.Parse(arg)].View); break;
            case "close": Remove(tabs[int.Parse(arg)].View); break;
            case "star": Star(); break;
            case "overview": await Overview(View); break;
            case "share": if (View != null) Clipboard.SetText(View.Source.ToString()); break;
            case "bookmarks": ShowList("Bookmarks", Bookmarks()); break;
            case "history": ShowList("History", History()); break;
            case "downloads": View?.CoreWebView2.OpenDefaultDownloadDialog(); break;
            case "fold": Write("collapsed", Read("collapsed", "off") == "on" ? "off" : "on"); Apply(); break;
            case "context": TabMenu(int.Parse(arg)); break;
            case "move": MoveTab(arg); break;
            case "fg": if (!folded.Remove(arg)) folded.Add(arg); Draw(); break;
            case "reopen": await Reopen(); break;
            case "next": if (tabs.Count > 0) Select_(tabs[(tabs.FindIndex(t => t.View == View) + 1) % tabs.Count].View); break;
            case "menu": menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveLeft); break;
        }
    }

    List<string[]> Bookmarks() => JsonSerializer.Deserialize<List<string[]>>(Read("bookmarks", "[]"));

    void Star()
    {
        var url = View?.Source.ToString();
        if (url == null || !url.StartsWith("http")) return;
        var marks = Bookmarks();
        if (marks.RemoveAll(m => m[1] == url) == 0) marks.Add(new[] { View.CoreWebView2.DocumentTitle, url });
        Write("bookmarks", JsonSerializer.Serialize(marks));
        Draw();
    }

    void Draw()
    {
        if (ui.CoreWebView2 == null) return;
        var url = View?.Source?.ToString() ?? "";
        var state = new
        {
            accent = Read("theme", "#d9714f"),
            collapsed = Read("collapsed", "off") == "on",
            tools = Read("tools", DefaultTools).Split(','),
            vertical = Read("vertical", "off") == "on",
            url = url == "about:blank" ? "" : url,
            starred = Bookmarks().Any(m => m[1] == url),
            tabs = tabs.Select(t => new { title = (t.Private ? "🕶 " : "") + TabName(t.View, t.Private), on = t.View == View, hidden = t.Private, group = Group(t.View), folded = folded.Contains(Group(t.View)), pin = pinned.Contains(t.View), muted = t.View.CoreWebView2?.IsMuted == true })
        };
        _ = ui.CoreWebView2.ExecuteScriptAsync($"draw({JsonSerializer.Serialize(state)})");
    }

    void ShowHome(WebView2 view)
    {
        var accent = Read("theme", "#d9714f");
        var isPrivate = tabs.Any(t => t.View == view && t.Private);
        var tiles = isPrivate ? "<p>Private tab. History and cookies aren't kept.</p>" : string.Concat(Bookmarks().Concat(History().Where(h => !h[1].Contains("q=")).GroupBy(h => h[1]).OrderByDescending(g => g.Count()).Take(6).Select(g => g.First())).DistinctBy(m => m[1]).Select(m =>
            $"<a href='{HttpUtility.HtmlAttributeEncode(m[1])}'><img src='https://{HttpUtility.HtmlAttributeEncode(new Uri(m[1]).Host)}/favicon.ico' onerror='this.remove()'><span>{HttpUtility.HtmlEncode(m[0])}</span></a>"));
        view.CoreWebView2.NavigateToString($$"""
            <meta charset="utf-8"><title>{{(isPrivate ? "Private" : "Home")}}</title><style>
            body{margin:0;min-height:100vh;text-align:center;font-family:Segoe UI;color:#eee;background:linear-gradient({{(isPrivate ? "#2a174d" : accent + "55")}},#18191c 70%) #18191c}
            h1{font:bold 48px Georgia;margin:12px} svg{margin-top:14vh} div{display:flex;flex-wrap:wrap;justify-content:center;gap:22px;max-width:640px;margin:30px auto}
            a{width:92px;color:#eee;text-decoration:none;font-size:13px} img{width:32px;height:32px;padding:16px;border-radius:20px;background:#ffffff18}
            span{display:block;margin-top:8px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}</style>
            <svg width="80" height="80" viewBox="0 0 100 100"><path fill="{{accent}}" d="M50 4 C57 36 64 43 96 50 C64 57 57 64 50 96 C43 64 36 57 4 50 C36 43 43 36 50 4Z" stroke="{{accent}}" stroke-width="6" stroke-linejoin="round"/></svg>
            <h1>Lumen</h1><div>{{tiles}}</div>
            """);
    }

    void Select_(WebView2 view)
    {
        View = view;
        view.BringToFront();
        Draw();
    }

    void Shortcut(object sender, KeyEventArgs e)
    {
        if (!e.Control) return;
        if (e.Shift && e.KeyCode == Keys.T) { BeginInvoke(async () => await Reopen()); return; }
        if (e.KeyCode == Keys.Tab) BeginInvoke(async () => await Command("next"));
        var cmd = e.KeyCode switch { Keys.T => "new", Keys.D => "star", _ => null };
        if (cmd != null) BeginInvoke(async () => await Command(cmd));
        if (e.KeyCode == Keys.W) BeginInvoke(CloseTab);
    }

    const string Bar = """
        <meta charset="utf-8"><style>
        :root{--a:#d9714f} body{margin:0;background:#202124;color:#eee;font:14px Segoe UI;overflow:hidden;user-select:none}
        #tabs,nav{display:flex;align-items:center;gap:6px;padding:0 14px} #tabs{height:48px} nav{height:56px}
        .tab{display:flex;flex:0 1 210px;min-width:0;align-items:center;background:#2f3135;border-radius:14px;padding:6px 8px 6px 14px}
        .tab.on{background:var(--a)} .tab.pin{flex:0 0 22px;justify-content:center}
        .group{border-radius:10px;padding:5px 10px;white-space:nowrap;cursor:pointer;font-size:12px} .tab.hidden{border:1px solid #9b6ee8}
        .tab span{flex:1;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}
        button{border:0;background:none;color:var(--a);font-size:20px;min-width:40px;height:40px;border-radius:20px;cursor:pointer}
        button:hover{background:#ffffff18}
        .v{display:flex;flex-direction:column-reverse;justify-content:flex-end;height:100vh} .v nav{height:auto;flex-wrap:wrap;padding:8px} .v input{flex:1 0 100%;order:-1}
        .v #tabs{height:auto;flex:1;flex-direction:column;align-items:stretch;justify-content:flex-start;padding:8px;overflow:auto} .v .tab{flex:0 0 auto}
        .c nav button:not(.fold),.c input,.c .tab button{display:none} .c .tab{justify-content:center;padding:10px 0} .c .tab span{flex:none} .tab button{color:#eee;font-size:14px;min-width:24px;height:24px}
        input{flex:1;height:40px;border:0;outline:0;border-radius:20px;padding:0 20px;background:#35373c;color:#eee;font:15px Segoe UI}
        </style><div id="tabs"></div><nav></nav>
        <script>
        const send = (c, a = '') => chrome.webview.postMessage(c + '|' + a);
        const button = (text, cmd, tip, arg) => { const b = document.createElement('button'); b.textContent = text; b.title = tip;
          b.onclick = e => { e.stopPropagation(); send(cmd, arg); }; return b; };
        const nav = document.querySelector('nav'), box = document.createElement('input');
        box.placeholder = 'Search or enter address';
        box.onfocus = () => setTimeout(() => box.select(), 0);
        box.onkeydown = e => { if (e.key === 'Enter') { send('go', box.value); box.blur(); } };
        const star = button('☆', 'star', 'Bookmark');
        const make = { back: ['‹','back'], forward: ['›','forward'], reload: ['⟳','reload'], home: ['⌂','home'], overview: ['✳','overview'],
          share: ['⤴','share'], bookmarks: ['☰','bookmarks'], history: ['◷','history'], downloads: ['⬇','downloads'], newtab: ['＋','new'] };
        const item = t => t === 'star' ? star : button(make[t][0], make[t][1], t);
        const more = button('⋯','menu','Menu'), fold = button('«','fold','Collapse tabs'); fold.className = 'fold';
        function draw(s) {
          document.documentElement.style.setProperty('--a', s.accent);
          document.body.className = s.vertical ? (s.collapsed ? 'v c' : 'v') : '';
          fold.textContent = s.collapsed ? '»' : '«';
          const first = s.tools.filter(t => ['back','forward','reload','home'].includes(t)), last = s.tools.filter(t => !first.includes(t));
          if (document.activeElement !== box) nav.replaceChildren(...(s.vertical ? [fold] : []), ...first.map(item), box, ...last.map(item), more);
          if (document.activeElement !== box) box.value = s.url;
          star.textContent = s.starred ? '★' : '☆';
          let last = '';
          document.getElementById('tabs').replaceChildren(...s.tabs.flatMap((t, i) => {
            const out = [];
            if (t.group && t.group !== last && !t.pin) { const g = document.createElement('div'); g.className = 'group'; g.textContent = t.group + (t.folded ? ' ▸' : ' ▾');
              g.style.background = `hsl(${[...t.group].reduce((a, c) => a + c.charCodeAt(0) * 47, 0) % 360} 45% 40%)`; g.onclick = () => send('fg', t.group); out.push(g); }
            if (!t.pin) last = t.group;
            if (t.folded && !t.on && !t.pin) return out;
            const d = document.createElement('div'); d.className = 'tab' + (t.on ? ' on' : '') + (t.hidden ? ' hidden' : '');
            const n = document.createElement('span'); n.textContent = s.vertical && s.collapsed ? Array.from(t.title || 'N')[0] : t.title || 'New tab'; d.title = t.title;
            d.onclick = () => send('select', i); d.oncontextmenu = e => { e.preventDefault(); send('context', i); };
            d.draggable = true; d.ondragstart = e => e.dataTransfer.setData('text', i); d.ondragover = e => e.preventDefault();
            d.ondrop = e => { e.preventDefault(); const from = e.dataTransfer.getData('text'); if (from !== '' && +from !== i) send('move', from + ',' + i); };
            if (t.muted) n.textContent = '🔇 ' + n.textContent;
            if (t.pin) { d.classList.add('pin'); n.textContent = Array.from(t.title || 'N')[0]; d.append(n); } else d.append(n, button('×', 'close', 'Close', i));
            out.push(d); return out; }));
        }
        </script>
        """;

    async Task<WebView2> NewTab(string url, bool isPrivate = false)
    {
        var view = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Frame };
        view.KeyDown += Shortcut;
        tabs.Add((view, isPrivate));
        content.Controls.Add(view);
        Select_(view);
        var options = env.CreateCoreWebView2ControllerOptions();
        options.IsInPrivateModeEnabled = isPrivate;
        await view.EnsureCoreWebView2Async(env, options);
        var core = view.CoreWebView2;
        core.Settings.IsPasswordAutosaveEnabled = true;
        core.Settings.IsGeneralAutofillEnabled = true;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.NavigationCompleted += async (_, _) => { if (!isPrivate) Record(core.DocumentTitle, core.Source); if (!isPrivate && Read("auto", "on") == "on") await Overview(view, true); };
        core.DocumentTitleChanged += (_, _) => Draw();
        core.SourceChanged += (_, _) => Draw();
        // Real pop-ups, so "Sign in with Google" can report back to the page
        core.NewWindowRequested += async (_, e) =>
        {
            var wait = e.GetDeferral();
            var popup = await NewTab("about:blank", isPrivate);
            e.NewWindow = popup.CoreWebView2;
            e.Handled = true;
            wait.Complete();
        };
        core.WindowCloseRequested += (_, _) => Remove(view);
        if (url != null) core.Navigate(url);
        else ShowHome(view);
        return view;
    }

    void Remove(WebView2 view)
    {
        var i = tabs.FindIndex(t => t.View == view);
        if (i < 0) return;
        Forget(view, tabs[i].Private);
        tabs.RemoveAt(i);
        view.Dispose();
        if (tabs.Count == 0) { Close(); return; }
        if (View == view) Select_(tabs[Math.Min(i, tabs.Count - 1)].View);
        else Draw();
    }

    void CloseTab() { if (View != null) Remove(View); }

    void Go(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || View?.CoreWebView2 == null) return;
        var url = text.Contains("://") ? text
            : text.Contains('.') && !text.Contains(' ') ? "https://" + text
            : Engines.GetValueOrDefault(Read("engine", "Google"), Engines["Google"]) + Uri.EscapeDataString(text);
        try { View.CoreWebView2.Navigate(url); }
        catch (ArgumentException) { MessageBox.Show("That address doesn't look right."); }
    }

    static string Read(string name, string fallback)
    {
        var file = Path.Combine(Data, name + ".txt");
        return File.Exists(file) ? File.ReadAllText(file) : fallback;
    }

    static void Write(string name, string value) => File.WriteAllText(Path.Combine(Data, name + ".txt"), value);

    async Task Overview(WebView2 view, bool automatic = false)
    {
        if (view?.CoreWebView2 == null) return;
        var source = view.Source;
        var query = Engines.Values.Any(u => new Uri(u).Host == source.Host) ? HttpUtility.ParseQueryString(source.Query)["q"] : null;
        if (query == null) { if (!automatic) MessageBox.Show("Search for something first."); return; }
        var provider = Read("provider", "claude");
        var saved = Read("key-" + provider, "");

        if (saved == "") { await Card(view, $"Add your {provider} key in Settings."); return; }
        await Card(view, "Thinking…");
        string answer;
        try
        {
            var key = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser));
            var ask = "Give a search overview in under 100 words, plain text with no markdown. Say if unsure. Query: " + query;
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
            (document.getElementById('center_col') || document.getElementById('rso') || document.body).prepend(c); }
          c.style.cssText = 'margin:0 0 24px;padding:18px;border-radius:20px;line-height:1.5;background:#ffffff0c;white-space:pre-wrap;border:2px solid {{Read("theme", "#d9714f")}}';
          c.textContent = {{JsonSerializer.Serialize("✳ Overview\n" + text)}}; })()
        """);
}
