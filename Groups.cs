using System.Text.Json;
using Microsoft.Web.WebView2.WinForms;

partial class Browser
{
    readonly Dictionary<WebView2, string> groups = new();
    readonly HashSet<WebView2> pinned = new(), sleeping = new();
    readonly HashSet<string> folded = new();
    readonly Stack<string> closed = new();

    string Group(WebView2 view) => groups.GetValueOrDefault(view, "");

    // Pinned tabs first, then each group's tabs kept together
    void Arrange()
    {
        var order = tabs.Select((t, i) => (t, i)).OrderBy(x => pinned.Contains(x.t.View) ? -1 :
            Group(x.t.View) == "" ? x.i : tabs.FindIndex(o => Group(o.View) == Group(x.t.View) && !pinned.Contains(o.View))).Select(x => x.t).ToList();
        tabs.Clear();
        tabs.AddRange(order);
        Draw();
    }

    void MoveTab(string arg)
    {
        var p = arg.Split(',').Select(int.Parse).ToArray();
        var moved = tabs[p[0]];
        var target = tabs[p[1]].View;
        tabs.RemoveAt(p[0]);
        tabs.Insert(p[1], moved);
        groups[moved.View] = Group(target);
        Arrange();
    }

    void TabMenu(int i)
    {
        var (view, isPrivate) = tabs[i];
        var list = new ContextMenuStrip { BackColor = Surface, ForeColor = Ink, ShowImageMargin = false, RenderMode = ToolStripRenderMode.System };
        void Item(string text, Action act) => list.Items.Add(text, null, (_, _) => act());
        void Join(string name) { groups[view] = name; pinned.Remove(view); Arrange(); }
        Item("Add to new group", () => { var name = Ask("Group name"); if (name != "") Join(name); });
        foreach (var name in groups.Values.Where(g => g != "").Distinct().ToList()) Item("Move to " + name, () => Join(name));
        if (Group(view) != "") Item("Remove from group", () => Join(""));
        Item(pinned.Contains(view) ? "Unpin" : "Pin", () => { if (!pinned.Remove(view)) pinned.Add(view); Arrange(); });
        Item("Duplicate", async () => await NewTab(view.Source.ToString(), isPrivate));
        Item(view.CoreWebView2.IsMuted ? "Unmute" : "Mute", () => { view.CoreWebView2.IsMuted = !view.CoreWebView2.IsMuted; Draw(); });
        Item("Close other tabs", () => { Select_(view); foreach (var t in tabs.Where(t => t.View != view && !pinned.Contains(t.View)).ToList()) Remove(t.View); });
        Item("Close", () => Remove(view));
        list.Show(Cursor.Position);
    }

    string Ask(string title)
    {
        using var box = new Form { Text = title, Width = LogicalToDeviceUnits(340), Height = LogicalToDeviceUnits(140), StartPosition = FormStartPosition.CenterParent };
        var input = new TextBox { Dock = DockStyle.Top };
        var ok = new Button { Text = "OK", Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(36), DialogResult = DialogResult.OK };
        box.Controls.Add(input); box.Controls.Add(ok); box.AcceptButton = ok;
        return box.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : "";
    }

    void Forget(WebView2 view, bool isPrivate)
    {
        if (!isPrivate && view.Source != null && view.Source.ToString().StartsWith("http")) closed.Push(view.Source.ToString());
        groups.Remove(view);
        pinned.Remove(view);
    }

    async Task Reopen() { if (closed.Count > 0) await NewTab(closed.Pop()); }

    // Open tabs, groups and pins come back next time (never private ones)
    void SaveSession() => Write("session", JsonSerializer.Serialize(tabs.Where(t => !t.Private && t.View.Source != null && t.View.Source.ToString().StartsWith("http"))
        .Select(t => new[] { t.View.Source.ToString(), Group(t.View), pinned.Contains(t.View) ? "pin" : "" })));

    async Task Restore(string start)
    {
        foreach (var saved in JsonSerializer.Deserialize<List<string[]>>(Read("session", "[]")))
        {
            var view = await NewTab(saved[0]);
            groups[view] = saved[1];
            if (saved[2] == "pin") pinned.Add(view);
        }
        if (start != null || tabs.Count == 0) await NewTab(start);
        Arrange();
    }
}
