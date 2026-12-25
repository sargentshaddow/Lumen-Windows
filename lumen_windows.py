"""Lumen for Windows. Needs PyQt6 and PyQt6-WebEngine 6.10 or newer."""
import base64, ctypes, html, json, os, re, sys, tempfile, threading, urllib.request, zipfile
from ctypes import wintypes
from pathlib import Path
from urllib.parse import parse_qs, quote_plus, urlparse

from PyQt6.QtCore import QSettings, QStandardPaths, Qt, QUrl, pyqtSignal
from PyQt6.QtGui import QAction, QDesktopServices, QKeySequence
from PyQt6.QtWebEngineCore import (QWebEnginePage, QWebEngineProfile, QWebEngineScript,
                                   QWebEngineUrlRequestInterceptor)
from PyQt6.QtWebEngineWidgets import QWebEngineView
from PyQt6.QtWidgets import *

THEMES = {"Clay": "#d9714f", "Ocean": "#1e6fd9", "Forest": "#2e8b57", "Grape": "#7b4fd6", "Rose": "#e0527e",
          "Sunset": "#f07b2c", "Midnight": "#5661b3", "Gold": "#c99a14", "Teal": "#139c9c", "Crimson": "#c42b3a"}
ENGINES = {"Google": "https://www.google.com/search?udm=14&q=", "DuckDuckGo": "https://duckduckgo.com/?q=",
           "Bing": "https://www.bing.com/search?q=", "Brave": "https://search.brave.com/search?q=",
           "Ecosia": "https://www.ecosia.org/search?q="}
HOSTS = {urlparse(u).netloc for u in ENGINES.values()} | {"www.google.com.au"}
ADS = ("doubleclick.net", "googlesyndication.com", "adnxs.com", "taboola.com", "outbrain.com")
TOOLS = {"back": "←", "forward": "→", "reload": "⟳", "home": "⌂", "share": "⤴ Share",
         "downloads": "⬇", "overview": "✳ Overview"}
HOME = "https://lumen.home/"


class Blob(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("data", ctypes.POINTER(ctypes.c_char))]


def crypt(data, encrypt):
    """Windows DPAPI: only your Windows account can decrypt the result."""
    buf = ctypes.create_string_buffer(data, len(data))
    source, out = Blob(len(data), buf), Blob()
    fn = ctypes.windll.crypt32.CryptProtectData if encrypt else ctypes.windll.crypt32.CryptUnprotectData
    if not fn(ctypes.byref(source), None, None, None, None, 0, ctypes.byref(out)):
        return b""
    result = ctypes.string_at(out.data, out.size)
    ctypes.windll.kernel32.LocalFree(out.data)
    return result


class AdBlock(QWebEngineUrlRequestInterceptor):
    def interceptRequest(self, info):
        host = info.requestUrl().host()
        if any(host == a or host.endswith("." + a) for a in ADS):
            info.block(True)


class Tab(QWebEngineView):
    def __init__(self, browser, profile):
        super().__init__()
        self.browser, self.prof = browser, profile
        self.setPage(QWebEnginePage(profile, self))

    def createWindow(self, _):
        return self.browser.new_tab(None, self.prof)


class Browser(QMainWindow):
    answered = pyqtSignal(object, str, str)

    def __init__(self):
        super().__init__()
        self.resize(1280, 820)
        self.store = QSettings("Lumen", "Lumen")
        self.profile = QWebEngineProfile("Lumen", self)
        self.private = QWebEngineProfile(self)
        self.blocker = AdBlock(self)
        for p in (self.profile, self.private):
            p.setUrlRequestInterceptor(self.blocker)
            p.setHttpUserAgent(re.sub(r"QtWebEngine/\S+ ", "", p.httpUserAgent()))
            p.downloadRequested.connect(self.download)
        self.extensions = self.profile.extensionManager()
        self.extensions.installFinished.connect(
            lambda x: self.note(x.error() or f"Installed {x.name()}. Reload the page."))
        self.answered.connect(self.draw)

        self.tabs = QTabWidget(documentMode=True, tabsClosable=True, movable=True)
        self.tabs.tabCloseRequested.connect(self.close_tab)
        self.tabs.currentChanged.connect(self.refresh)
        self.side = QListWidget(maximumWidth=230)
        self.side.itemClicked.connect(lambda i: self.tabs.setCurrentIndex(self.side.row(i)))
        self.tabs.tabBar().tabMoved.connect(lambda *_: self.sync())
        body = QWidget()
        row = QHBoxLayout(body)
        row.setContentsMargins(0, 0, 0, 0)
        row.addWidget(self.side)
        row.addWidget(self.tabs, 1)
        self.setCentralWidget(body)
        self.bar = QToolBar(movable=False)
        self.addToolBar(self.bar)
        self.address = QLineEdit(placeholderText="Search or type a web address")
        self.address.returnPressed.connect(lambda: self.go(self.address.text()))

        for keys, slot in (("Ctrl+T", self.new_tab), ("Ctrl+Shift+N", lambda: self.new_tab(HOME, self.private)),
                           ("Ctrl+W", lambda: self.close_tab(self.tabs.currentIndex())), ("Ctrl+D", self.bookmark),
                           ("Ctrl+L", lambda: (self.address.setFocus(), self.address.selectAll())),
                           ("Ctrl+R", lambda: self.view().reload()), ("Alt+Left", lambda: self.view().back()),
                           ("Alt+Right", lambda: self.view().forward())):
            a = QAction(self)
            a.setShortcut(QKeySequence(keys))
            a.triggered.connect(lambda _=False, s=slot: s())
            self.addAction(a)
        self.build()
        self.new_tab()

    def get(self, key, default):
        return json.loads(self.store.value(key, json.dumps(default)))

    def put(self, key, value):
        self.store.setValue(key, json.dumps(value))

    def note(self, text):
        self.statusBar().showMessage(text, 8000)

    # Toolbar, menu and theme
    def build(self):
        self.bar.clear()
        order = self.get("tools", ["back", "forward", "reload", "home", "overview"])
        for name in [t for t in order if t in ("back", "forward", "reload", "home")]:
            self.button(TOOLS[name], lambda n=name: self.run(n))
        # clear() deletes widgets, so the address box is re-wrapped each time
        holder = QWidget()
        box = QHBoxLayout(holder)
        box.setContentsMargins(6, 0, 6, 0)
        self.address.setParent(holder)
        box.addWidget(self.address)
        self.bar.addWidget(holder)
        self.button("☆", self.bookmark)
        for name in [t for t in order if t in ("share", "downloads", "overview")]:
            self.button(TOOLS[name], lambda n=name: self.run(n))
        self.button("+", self.new_tab)
        menu = QMenu(self)
        for text, slot in (("New private tab", lambda: self.new_tab(HOME, self.private)),
                           ("Bookmarks", lambda: self.pick("bookmarks")), ("History", lambda: self.pick("history")),
                           ("Downloads", lambda: self.run("downloads")), ("Find on page", self.find),
                           ("Chrome Web Store", lambda: self.go("https://chromewebstore.google.com/")),
                           ("Install this extension", self.from_store), ("Install extension file", self.from_file),
                           ("Remove extension", self.remove_extension), ("Settings", self.settings)):
            menu.addAction(text).triggered.connect(lambda _=False, s=slot: s())
        more = QToolButton(text="⋮", popupMode=QToolButton.ToolButtonPopupMode.InstantPopup)
        more.setMenu(menu)
        self.bar.addWidget(more)
        self.side.setVisible(self.get("vertical", False))
        self.tabs.tabBar().setVisible(not self.get("vertical", False))
        self.style_me()

    def button(self, text, slot):
        b = QToolButton(text=text)
        b.clicked.connect(lambda _=False: slot())
        self.bar.addWidget(b)

    def style_me(self):
        accent = THEMES[self.get("theme", "Clay")]
        private = self.view() and self.view().prof is self.private
        dark = private or self.get("dark", True)
        bg, field, fg = ("#2a174d", "#3d2670", "white") if private else (
            ("#202124", "#303134", "#e8eaed") if dark else ("#f1f3f4", "white", "#202124"))
        self.setStyleSheet(
            f"QWidget{{background:{bg};color:{fg};font-size:14px}}"
            f"QLineEdit{{background:{field};border-radius:16px;padding:7px 14px}}"
            f"QToolButton{{border:0;border-radius:15px;padding:6px 10px}}QToolButton:hover{{background:{field}}}"
            f"QTabBar::tab{{padding:8px 14px;border-radius:8px}}QTabBar::tab:selected{{background:{field};border-bottom:2px solid {accent}}}"
            f"QListWidget::item{{padding:9px;border-radius:8px}}QListWidget::item:selected{{background:{accent};color:white}}"
            f"QPushButton{{background:{accent};color:white;border:0;border-radius:6px;padding:7px 14px}}")
        self.setWindowTitle("Lumen - PRIVATE" if private else "Lumen")

    def run(self, name):
        if name == "home":
            self.home(self.view())
        elif name == "share":
            QApplication.clipboard().setText(self.view().url().toString())
            self.note("Link copied")
        elif name == "downloads":
            folder = QStandardPaths.writableLocation(QStandardPaths.StandardLocation.DownloadLocation)
            names = self.get("downloads", [])
            choice, ok = QInputDialog.getItem(self, "Downloads", "Open:", names or ["(none yet)"], 0, False)
            if ok and names:
                QDesktopServices.openUrl(QUrl.fromLocalFile(os.path.join(folder, choice)))
        elif name == "overview":
            self.overview()
        else:
            getattr(self.view(), name)()

    # Tabs and pages
    def view(self):
        return self.tabs.currentWidget()

    def new_tab(self, url=HOME, profile=None):
        tab = Tab(self, profile or self.profile)
        tab.titleChanged.connect(lambda *_: self.sync())
        tab.urlChanged.connect(lambda _, t=tab: t is self.view() and self.refresh())
        tab.loadFinished.connect(lambda ok, t=tab: self.loaded(t, ok))
        self.tabs.setCurrentIndex(self.tabs.addTab(tab, "New tab"))
        if url == HOME:
            self.home(tab)
        elif url:
            tab.load(QUrl(url))
        self.sync()
        return tab

    def close_tab(self, index):
        if self.tabs.count() == 1:
            return self.close()
        tab = self.tabs.widget(index)
        self.tabs.removeTab(index)
        tab.deleteLater()
        self.sync()

    def sync(self):
        self.side.clear()
        for i in range(self.tabs.count()):
            tab = self.tabs.widget(i)
            title = ("🕶 " if tab.prof is self.private else "") + (tab.title() or "New tab")[:26]
            self.tabs.setTabText(i, title)
            self.side.addItem(title)
        self.side.setCurrentRow(self.tabs.currentIndex())

    def refresh(self, *_):
        if self.view():
            url = self.view().url().toString()
            self.address.setText("" if url == HOME else url)
            self.address.setCursorPosition(0)
            self.side.setCurrentRow(self.tabs.currentIndex())
            self.style_me()

    def home(self, tab):
        def links(title, pages):
            items = "".join(f'<a href="{html.escape(u)}">{html.escape(t[:24] or u[:24])}</a>' for t, u in pages)
            return f"<h3>{title}</h3><div>{items}</div>" if items else ""
        accent, private = THEMES[self.get("theme", "Clay")], tab.prof is self.private
        if private:
            content = "<p>History and cookies aren't kept. Websites and your network can still see you.</p>"
        else:
            visits = sorted(self.get("history", []), key=lambda p: -self.get("visits", {}).get(p[1], 0))
            content = links("Bookmarks", self.get("bookmarks", [])[:12])
            if self.get("frequent", True):
                content += links("Often visited", visits[:8])
        tab.setHtml(f"""<title>{'Private tab' if private else 'New tab'}</title><style>
            body{{font-family:Segoe UI;text-align:center;padding-top:12vh;background:{'#160b2b' if private else accent + '22'};
            color:{'white' if private or self.get('dark', True) else '#202124'};color-scheme:dark light}}
            html{{background:{'#202124' if self.get('dark', True) else 'white'}}}h1{{font-size:52px;color:{accent}}}
            a{{display:inline-block;margin:8px;padding:16px 22px;border-radius:14px;background:{accent};color:white;text-decoration:none}}
            </style><h1>✳ {'Private' if private else 'Lumen'}</h1>{content}""", QUrl(HOME))

    def go(self, text):
        text = text.strip()
        if not text:
            return
        if "://" in text:
            url = text
        elif "." in text and " " not in text:
            url = "https://" + text
        else:
            url = ENGINES[self.get("engine", "Google")] + quote_plus(text)
        self.view().load(QUrl(url))

    def loaded(self, tab, ok):
        url = tab.url().toString()
        if not ok or url == HOME:
            return
        if tab.prof is self.profile:
            page = [tab.title(), url]
            self.put("history", [page] + [p for p in self.get("history", []) if p[1] != url][:199])
            visits = self.get("visits", {})
            visits[url] = visits.get(url, 0) + 1
            self.put("visits", visits)
            if self.get("auto", False):
                self.overview(tab)

    # Bookmarks, history, downloads, find
    def bookmark(self):
        url = self.view().url().toString()
        if url != HOME:
            marks = [p for p in self.get("bookmarks", []) if p[1] != url]
            self.put("bookmarks", marks + [[self.view().title(), url]])
            self.note("Bookmarked")

    def pick(self, key):
        pages = self.get(key, [])
        labels = [f"{t[:60]}  —  {u[:60]}" for t, u in pages]
        choice, ok = QInputDialog.getItem(self, key.title(), "Open:", labels, 0, False)
        if ok and choice:
            self.go(pages[labels.index(choice)][1])

    def download(self, item):
        item.accept()
        self.put("downloads", [item.downloadFileName()] + self.get("downloads", [])[:49])
        self.note(f"Downloading {item.downloadFileName()}")

    def find(self):
        text, ok = QInputDialog.getText(self, "Find on page", "Find:")
        if ok:
            self.view().findText(text)

    # Extensions
    def install(self, data, name):
        if data[:4] == b"Cr24":
            data = data[12 + int.from_bytes(data[8:12], "little"):]
        path = Path(tempfile.gettempdir()) / f"{name}.zip"
        path.write_bytes(data)
        try:
            m = json.loads(zipfile.ZipFile(path).read("manifest.json").decode("utf-8-sig"))
        except (KeyError, ValueError, zipfile.BadZipFile):
            return self.note("That isn't a readable extension.")
        sites = [s for c in m.get("content_scripts", []) for s in c.get("matches", [])]
        wants = ", ".join(map(str, m.get("permissions", []) + m.get("host_permissions", []) + sites)) or "nothing"
        if QMessageBox.question(self, "Allow this extension?", f"It asks for: {wants}") == QMessageBox.StandardButton.Yes:
            self.extensions.installExtension(str(path))

    def from_file(self):
        name, _ = QFileDialog.getOpenFileName(self, "Extension", "", "Extensions (*.crx *.zip)")
        if name:
            self.install(Path(name).read_bytes(), Path(name).stem)

    def from_store(self):
        url = urlparse(self.view().url().toString())
        ext = url.path.rstrip("/").split("/")[-1]
        if url.netloc != "chromewebstore.google.com" or not re.fullmatch("[a-p]{32}", ext):
            return self.note("Open an extension's store page first.")
        link = ("https://clients2.google.com/service/update2/crx?response=redirect"
                f"&prodversion=140.0&acceptformat=crx3&x=id%3D{ext}%26uc")
        try:
            with urllib.request.urlopen(link, timeout=30) as reply:
                self.install(reply.read(), ext)
        except OSError as error:
            self.note(f"Download failed: {error}")

    def remove_extension(self):
        found = self.extensions.extensions()
        choice, ok = QInputDialog.getItem(self, "Remove extension", "Extension:", [x.name() for x in found], 0, False)
        for x in found:
            if ok and x.name() == choice:
                self.extensions.uninstallExtension(x)

    # AI overview
    def key(self, provider):
        saved = self.store.value("key" + provider, "")
        return crypt(base64.b64decode(saved), False).decode() if saved else ""

    def overview(self, tab=None):
        tab = tab or self.view()
        url = urlparse(tab.url().toString())
        query = parse_qs(url.query).get("q", [""])[0]
        if url.netloc not in HOSTS or not query:
            return
        provider = self.get("provider", "Claude")
        key = self.key(provider)
        if not key:
            return self.note(f"Add your {provider} key in Settings.")
        self.draw(tab, tab.url().toString(), "Thinking…")
        threading.Thread(target=self.fetch, args=(tab, tab.url().toString(), query, provider, key), daemon=True).start()

    def fetch(self, tab, url, query, provider, key):
        ask = "Give a search overview in under 100 words, plain text. Say if unsure. Query: " + query
        if provider == "Claude":
            link = "https://api.anthropic.com/v1/messages"
            body = {"model": "claude-haiku-5-5", "max_tokens": 1000, "messages": [{"role": "user", "content": ask}]}
            headers = {"x-api-key": key, "anthropic-version": "2023-06-01"}
        else:
            link = "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent"
            body = {"contents": [{"parts": [{"text": ask}]}]}
            headers = {"x-goog-api-key": key}
        headers["content-type"] = "application/json"
        try:
            with urllib.request.urlopen(urllib.request.Request(link, json.dumps(body).encode(), headers), timeout=60) as r:
                data = json.load(r)
            parts = data["content"] if provider == "Claude" else data["candidates"][0]["content"]["parts"]
            text = "".join(p.get("text", "") for p in parts)
        except (OSError, ValueError, KeyError, IndexError):
            text = "Couldn't get an overview. Check your key, limit and connection."
        self.answered.emit(tab, url, text)

    def draw(self, tab, url, text):
        try:
            if tab.url().toString() != url:
                return
        except RuntimeError:  # the tab was closed
            return
        accent = THEMES[self.get("theme", "Clay")]
        title = "✳ " + self.get("provider", "Claude") + " overview\n"
        js = f"""var c = document.getElementById('lumen');
            if (!c) {{ c = document.createElement('div'); c.id = 'lumen';
              (document.getElementById('rcnt') || document.querySelector('main') || document.body).prepend(c); }}
            c.style.cssText = 'margin:16px;padding:16px;max-width:700px;border-radius:16px;white-space:pre-wrap;border:2px solid {accent}';
            c.textContent = {json.dumps(title + text)};"""
        tab.page().runJavaScript(js, QWebEngineScript.ScriptWorldId.ApplicationWorld.value)

    def settings(self):
        box = QDialog(self)
        box.setWindowTitle("Settings")
        form = QFormLayout(box)

        def combo(label, key, values, default):
            c = QComboBox()
            c.addItems(values)
            c.setCurrentText(self.get(key, default))
            form.addRow(label, c)
            return key, c.currentText

        def check(label, key, default):
            c = QCheckBox(checked=self.get(key, default))
            form.addRow(label, c)
            return key, c.isChecked

        fields = [combo("Theme", "theme", list(THEMES), "Clay"), check("Dark mode", "dark", True),
                  combo("Search engine", "engine", list(ENGINES), "Google"), check("Vertical tabs", "vertical", False),
                  check("Often visited on home", "frequent", True),
                  combo("AI provider", "provider", ["Claude", "Gemini"], "Claude"),
                  check("Automatic overviews", "auto", False)]
        keys = {}
        for p in ("Claude", "Gemini"):
            keys[p] = QLineEdit(echoMode=QLineEdit.EchoMode.Password, placeholderText="leave blank to keep")
            form.addRow(f"{p} API key", keys[p])
        tools = QListWidget()
        tools.setDragDropMode(QAbstractItemView.DragDropMode.InternalMove)
        order = self.get("tools", ["back", "forward", "reload", "home", "overview"])
        for name in order + [t for t in TOOLS if t not in order]:
            item = QListWidgetItem(name, tools)
            item.setCheckState(Qt.CheckState.Checked if name in order else Qt.CheckState.Unchecked)
        form.addRow("Toolbar (drag to reorder)", tools)

        def load_marks():
            name, _ = QFileDialog.getOpenFileName(box, "Bookmarks", "", "Bookmarks (*.html)")
            if name:
                found = re.findall(r'(?i)<a\s[^>]*href="(https?:[^"]+)"[^>]*>([^<]*)', Path(name).read_text("utf-8", "ignore"))
                marks = self.get("bookmarks", [])
                have = {p[1] for p in marks}
                new = [[html.unescape(t), html.unescape(u)] for u, t in found if html.unescape(u) not in have]
                self.put("bookmarks", marks + new)
                self.note(f"Imported {len(new)} bookmarks")

        def clear():
            for key in ("history", "visits"):
                self.put(key, [] if key == "history" else {})
            self.profile.cookieStore().deleteAllCookies()
            self.profile.clearHttpCache()

        for label, slot in (("Import bookmarks", load_marks), ("Clear history, cookies and cache", clear), ("Save", box.accept)):
            b = QPushButton(label)
            b.clicked.connect(lambda _=False, s=slot: s())
            form.addRow(b)
        if box.exec():
            for key, value in fields:
                self.put(key, value())
            for p, edit in keys.items():
                if edit.text().strip():
                    self.store.setValue("key" + p, base64.b64encode(crypt(edit.text().strip().encode(), True)).decode())
            self.put("tools", [tools.item(i).text() for i in range(tools.count())
                               if tools.item(i).checkState() == Qt.CheckState.Checked])
            self.build()


if __name__ == "__main__":
    app = QApplication(sys.argv)
    window = Browser()
    window.show()
    sys.exit(app.exec())
