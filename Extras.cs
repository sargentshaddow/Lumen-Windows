using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using Microsoft.Web.WebView2.WinForms;

partial class Browser
{
    static readonly Dictionary<string, string> Themes = new() { ["Clay"] = "#d9714f", ["Ocean"] = "#1e6fd9", ["Forest"] = "#2e8b57", ["Grape"] = "#7b4fd6",
        ["Rose"] = "#e0527e", ["Sunset"] = "#f07b2c", ["Midnight"] = "#5661b3", ["Gold"] = "#c99a14", ["Teal"] = "#139c9c", ["Crimson"] = "#c42b3a" };
    static readonly Dictionary<string, string> Engines = new() { ["Google"] = "https://www.google.com/search?udm=14&q=", ["DuckDuckGo"] = "https://duckduckgo.com/?q=",
        ["Bing"] = "https://www.bing.com/search?q=", ["Brave"] = "https://search.brave.com/search?q=", ["Ecosia"] = "https://www.ecosia.org/search?q=" };
    const string DefaultTools = "back,forward,reload,home,star,overview,newtab";

    static string Secret(string name)
    {
        var saved = Read("key-" + name, "");
        return saved == "" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(saved), null, DataProtectionScope.CurrentUser));
    }
    static void SetSecret(string name, string value) =>
        Write("key-" + name, value == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)));

    List<string[]> History() => JsonSerializer.Deserialize<List<string[]>>(Read("history", "[]"));

    void Record(string title, string url)
    {
        if (!url.StartsWith("http")) return;
        var list = History();
        list.Insert(0, new[] { title, url });
        Write("history", JsonSerializer.Serialize(list.Take(500)));
    }

    void ShowList(string title, IEnumerable<string[]> pages)
    {
        var rows = string.Concat(pages.Select(p => $"<a href='{HttpUtility.HtmlAttributeEncode(p[1])}'>{HttpUtility.HtmlEncode(p[0])}<small>{HttpUtility.HtmlEncode(p[1])}</small></a>"));
        View?.CoreWebView2.NavigateToString("<meta charset='utf-8'><title>" + title + "</title><style>body{background:#18191c;color:#eee;font:15px Segoe UI;max-width:760px;margin:40px auto}" +
            "a{display:block;color:#eee;text-decoration:none;background:#ffffff0c;border-radius:14px;padding:12px 18px;margin:8px}small{display:block;color:#999;overflow:hidden;white-space:nowrap}</style><h1>" + title + "</h1>" + rows);
    }

    void Import()
    {
        using var pick = new OpenFileDialog { Filter = "Bookmarks file|*.html" };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        var marks = Bookmarks();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(pick.FileName), "(?i)<a\\s[^>]*href=\"(https?:[^\"]+)\"[^>]*>([^<]*)"))
        {
            var url = HttpUtility.HtmlDecode(m.Groups[1].Value);
            if (marks.All(b => b[1] != url)) marks.Add(new[] { HttpUtility.HtmlDecode(m.Groups[2].Value), url });
        }
        Write("bookmarks", JsonSerializer.Serialize(marks));
        MessageBox.Show("Bookmarks imported.");
    }

    async Task Settings()
    {
        using var window = new Form { Text = "Lumen Settings", Width = LogicalToDeviceUnits(620), Height = LogicalToDeviceUnits(720), StartPosition = FormStartPosition.CenterParent, Icon = Icon };
        var page = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Frame };
        window.Controls.Add(page);
        window.Load += async (_, _) =>
        {
            await page.EnsureCoreWebView2Async(env);
            page.CoreWebView2.NavigationCompleted += async (_, _) => await page.ExecuteScriptAsync("show(" + JsonSerializer.Serialize(new
            {
                themes = Themes.Keys, engines = Engines.Keys, tools = Read("tools", DefaultTools).Split(','),
                all = "back,forward,reload,home,star,overview,share,bookmarks,history,downloads,newtab".Split(','),
                values = new { theme = Themes.FirstOrDefault(t => t.Value == Read("theme", "#d9714f")).Key, engine = Read("engine", "Google"), provider = Read("provider", "claude"),
                    auto = Read("auto", "on"), vertical = Read("vertical", "off"), repo = Read("repo", "") }
            }) + ")");
            page.CoreWebView2.WebMessageReceived += async (_, e) =>
            {
                var p = e.TryGetWebMessageAsString().Split('|', 3);
                if (p[0] == "set") Write(p[1], p[1] == "theme" ? Themes[p[2]] : p[2]);
                if (p[0] == "secret" && p[2] != "") SetSecret(p[1], p[2].Trim());
                if (p[0] == "import") Import();
                if (p[0] == "clear") { Write("history", "[]"); await View.CoreWebView2.Profile.ClearBrowsingDataAsync(); MessageBox.Show("Cleared."); }
                if (p[0] == "sync") MessageBox.Show(await Sync());
                Apply();
            };
            page.NavigateToString(SettingsPage);
        };
        window.ShowDialog(this);
        if (View?.Source.ToString() == "about:blank") ShowHome(View);
        await Task.CompletedTask;
    }

    void Apply()
    {
        var vertical = Read("vertical", "off") == "on";
        ui.Dock = vertical ? DockStyle.Left : DockStyle.Bottom;
        if (vertical) ui.Width = LogicalToDeviceUnits(Read("collapsed", "off") == "on" ? 64 : 250); else ui.Height = LogicalToDeviceUnits(108);
        Draw();
    }

    // Three-way merge, so something deleted on one device stays deleted
    async Task<string> Sync()
    {
        var repo = Read("repo", "");
        var token = Secret("sync");
        if (repo == "" || token == "") return "Add your sync repository and token first.";
        try
        {
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("User-Agent", "Lumen");
            client.DefaultRequestHeaders.Add("Authorization", "Bearer " + token);
            var api = "https://api.github.com/repos/" + repo;
            var info = JsonNode.Parse(await client.GetStringAsync(api));
            if (!(bool)info["private"]) return "That repository is public. Make it private first.";
            var get = await client.GetAsync(api + "/contents/lumen-sync.json");
            string sha = null;
            var remote = new JsonObject();
            if (get.IsSuccessStatusCode)
            {
                var file = JsonNode.Parse(await get.Content.ReadAsStringAsync());
                sha = (string)file["sha"];
                remote = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(((string)file["content"]).Replace("\n", "")))).AsObject();
            }
            else if (get.StatusCode != System.Net.HttpStatusCode.NotFound) get.EnsureSuccessStatusCode();
            var basis = JsonNode.Parse(Read("basis", "{}")).AsObject();
            static List<string[]> Marks(JsonObject o) => o["bookmarks"]?.Deserialize<List<string[]>>() ?? new();
            var local = Bookmarks();
            var old = Marks(basis).Select(m => m[1]).ToHashSet();
            var here = local.Select(m => m[1]).ToHashSet();
            var merged = Marks(remote).Where(m => !old.Contains(m[1]) || here.Contains(m[1])).ToList();
            merged.AddRange(local.Where(m => !old.Contains(m[1]) && merged.All(x => x[1] != m[1])));
            string Pick(string name, string mine) =>
                remote[name] == null || (basis[name] != null && (string)basis[name] != mine) ? mine : (string)remote[name];
            var theme = Pick("theme", Themes.FirstOrDefault(t => t.Value == Read("theme", "#d9714f")).Key);
            var engine = Pick("engine", Read("engine", "Google"));
            var result = JsonSerializer.Serialize(new { bookmarks = merged, theme, engine });
            var put = await client.PutAsJsonAsync(api + "/contents/lumen-sync.json", new Dictionary<string, string>(
                new[] { KeyValuePair.Create("message", "Lumen sync"), KeyValuePair.Create("content", Convert.ToBase64String(Encoding.UTF8.GetBytes(result))) }
                .Concat(sha == null ? Array.Empty<KeyValuePair<string, string>>() : new[] { KeyValuePair.Create("sha", sha) })));
            put.EnsureSuccessStatusCode();
            Write("bookmarks", JsonSerializer.Serialize(merged));
            if (Themes.ContainsKey(theme)) Write("theme", Themes[theme]);
            Write("engine", engine);
            Write("basis", result);
            return "Synced.";
        }
        catch (Exception ex) { return "Sync failed: " + ex.Message; }
    }

    const string SettingsPage = """
        <meta charset="utf-8"><style>body{background:#18191c;color:#eee;font:14px Segoe UI;padding:8px 24px}
        section{background:#26282c;border-radius:16px;padding:8px 18px;margin:8px 0 18px}label{display:flex;justify-content:space-between;align-items:center;margin:10px 0;gap:12px}
        input,select,button{background:#383a40;color:#eee;border:0;border-radius:8px;padding:7px 12px}h3{margin:0;color:#aaa}</style>
        <h3>Appearance</h3><section id="look"></section><h3>Search and AI</h3><section id="ai"></section>
        <h3>Toolbar</h3><section id="bar"></section><h3>Sync</h3><section id="sync"></section><h3>Data</h3><section id="data"></section>
        <script>
        const send = (...a) => chrome.webview.postMessage(a.join('|'));
        const el = (tag, props = {}) => Object.assign(document.createElement(tag), props);
        const row = (to, text, ...items) => { const l = el('label'); l.append(el('span', {textContent: text}), ...items); document.getElementById(to).append(l); };
        function show(s) {
          const pick = (to, text, key, options) => { const c = el('select'); options.forEach(o => c.add(new Option(o))); c.value = s.values[key];
            c.onchange = () => send('set', key, c.value); row(to, text, c); };
          const secret = (to, text, key) => { const i = el('input', {type: 'password', placeholder: 'paste to change'}); i.onchange = () => send('secret', key, i.value); row(to, text, i); };
          const act = (to, text, cmd) => row(to, '', el('button', {textContent: text, onclick: () => send(cmd)}));
          pick('look', 'Theme', 'theme', s.themes); pick('look', 'Vertical tabs', 'vertical', ['off', 'on']);
          pick('ai', 'Search engine', 'engine', s.engines); pick('ai', 'AI provider', 'provider', ['claude', 'gemini']); pick('ai', 'Automatic overviews', 'auto', ['on', 'off']);
          secret('ai', 'Claude API key', 'claude'); secret('ai', 'Gemini API key', 'gemini');
          let tools = s.tools;
          const list = () => { const box = document.getElementById('bar'); box.replaceChildren();
            [...tools, ...s.all.filter(t => !tools.includes(t))].forEach(t => {
              const on = el('input', {type: 'checkbox', checked: tools.includes(t)});
              on.onchange = () => { tools = on.checked ? [...tools, t] : tools.filter(x => x !== t); send('set', 'tools', tools.join(',')); list(); };
              const up = el('button', {textContent: '↑', onclick: e => { e.preventDefault(); const i = tools.indexOf(t);
                if (i > 0) { tools.splice(i - 1, 2, t, tools[i - 1]); send('set', 'tools', tools.join(',')); list(); } }});
              row('bar', t, up, on); }); };
          list();
          const repo = el('input', {value: s.values.repo, placeholder: 'username/lumen-sync'}); repo.onchange = () => send('set', 'repo', repo.value.trim());
          row('sync', 'Private repository', repo); secret('sync', 'GitHub token', 'sync'); act('sync', 'Sync now', 'sync');
          act('data', 'Import bookmarks (.html)', 'import'); act('data', 'Clear history and browsing data', 'clear');
        }
        </script>
        """;
}
