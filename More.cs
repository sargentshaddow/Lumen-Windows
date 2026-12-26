using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.WinForms;

partial class Browser
{
    Dictionary<string, string> names;
    readonly HashSet<string> asking = new();

    // Short tab names from Gemini, asked once per page and then remembered
    string TabName(WebView2 view, bool isPrivate)
    {
        var core = view.CoreWebView2;
        if (core == null) return "New tab";
        var title = core.DocumentTitle;
        if (isPrivate || !core.Source.StartsWith("http") || Read("key-gemini", "") == "") return title;
        names ??= JsonSerializer.Deserialize<Dictionary<string, string>>(Read("names", "{}"));
        var address = new Uri(core.Source).GetLeftPart(UriPartial.Path);
        if (address.EndsWith("/search")) return title;
        if (names.TryGetValue(address, out var name)) return name;
        if (title != "" && !view.Source.ToString().Contains(title) && asking.Add(address)) _ = AskName(address, title);
        return title;
    }

    async Task AskName(string address, string title)
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.1-flash-lite:generateContent");
            request.Headers.Add("x-goog-api-key", Secret("gemini"));
            var ask = "Give a short browser tab name (max 3 words) for this page: the thing itself, without the site or owner. " +
                      "For a GitHub repository give only the repository name. Reply with the name only.\nAddress: " + address + "\nTitle: " + title;
            request.Content = JsonContent.Create(new { contents = new[] { new { parts = new[] { new { text = ask } } } } });
            using var reply = await http.SendAsync(request);
            reply.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await reply.Content.ReadAsStringAsync());
            var name = json.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString().Trim();
            if (name.Length is 0 or > 40) return;
            names[address] = name;
            Write("names", JsonSerializer.Serialize(names));
            Draw();
        }
        catch (Exception) { asking.Remove(address); }
    }

    async Task InstallFromStore()
    {
        var parts = View?.Source;
        var id = parts?.Segments.LastOrDefault()?.Trim('/') ?? "";
        if (parts?.Host != "chromewebstore.google.com" || !Regex.IsMatch(id, "^[a-p]{32}$"))
        {
            MessageBox.Show("Open an extension's page in the Chrome Web Store first.");
            return;
        }
        try
        {
            var crx = await http.GetByteArrayAsync("https://clients2.google.com/service/update2/crx?response=redirect&prodversion=140.0&acceptformat=crx3&x=id%3D" + id + "%26uc");
            // Skip the .crx header to get to the zip inside
            var start = 12 + BitConverter.ToInt32(crx, 8);
            var folder = Path.Combine(Data, "extensions", id);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            using (var zip = new ZipArchive(new MemoryStream(crx, start, crx.Length - start))) zip.ExtractToDirectory(folder);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
            var root = manifest.RootElement;
            var wants = string.Join(", ", new[] { "permissions", "host_permissions" }
                .SelectMany(k => root.TryGetProperty(k, out var list) ? list.EnumerateArray().Select(x => x.ToString()) : Enumerable.Empty<string>()));
            if (root.TryGetProperty("content_scripts", out var scripts))
                wants += " | runs on: " + string.Join(", ", scripts.EnumerateArray().SelectMany(s => s.GetProperty("matches").EnumerateArray().Select(x => x.GetString())).Distinct());
            if (MessageBox.Show("This extension asks for:\n" + wants, "Allow this extension?", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            var added = await View.CoreWebView2.Profile.AddBrowserExtensionAsync(folder);
            if (root.TryGetProperty("action", out var action) && action.TryGetProperty("default_popup", out var popup))
                Write("popup-" + added.Id, popup.GetString().TrimStart('/'));
            MessageBox.Show("Installed " + added.Name + ". Reload the page to use it.");
        }
        catch (Exception ex) { MessageBox.Show("Couldn't install it: " + ex.Message); }
    }

    async Task Extensions()
    {
        var list = new ContextMenuStrip { BackColor = Surface, ForeColor = Ink, ShowImageMargin = false, RenderMode = ToolStripRenderMode.System };
        foreach (var x in await View.CoreWebView2.Profile.GetBrowserExtensionsAsync())
        {
            var item = new ToolStripMenuItem(x.Name + (x.IsEnabled ? "" : " (off)"));
            var popup = Read("popup-" + x.Id, "");
            if (popup != "") item.DropDownItems.Add("Open", null, (_, _) => Popup(x.Name, "chrome-extension://" + x.Id + "/" + popup));
            item.DropDownItems.Add(x.IsEnabled ? "Turn off" : "Turn on", null, async (_, _) => await x.EnableAsync(!x.IsEnabled));
            item.DropDownItems.Add("Remove", null, async (_, _) => await x.RemoveAsync());
            list.Items.Add(item);
        }
        if (list.Items.Count == 0) list.Items.Add("No extensions yet");
        list.Show(Cursor.Position);
    }

    void Popup(string title, string url)
    {
        var window = new Form { Text = title, Width = LogicalToDeviceUnits(420), Height = LogicalToDeviceUnits(640), StartPosition = FormStartPosition.CenterParent, Icon = Icon };
        var page = new WebView2 { Dock = DockStyle.Fill };
        window.Controls.Add(page);
        window.Load += async (_, _) => { await page.EnsureCoreWebView2Async(env); page.CoreWebView2.Navigate(url); };
        window.FormClosed += (_, _) => window.Dispose();
        window.Show(this);
    }
}
