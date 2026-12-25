"""Lumen for Windows.
Install:  py -m pip install "PyQt6>=6.10" "PyQt6-WebEngine>=6.10"
Run:      py lumen_windows.py
"""
import json
import sys
import tempfile
import threading
import urllib.request
from pathlib import Path
from urllib.parse import parse_qs, quote_plus, urlparse

from PyQt6.QtCore import QSettings, QUrl, pyqtSignal
from PyQt6.QtGui import QAction, QKeySequence
from PyQt6.QtWebEngineCore import (QWebEnginePage, QWebEngineProfile,
                                   QWebEngineUrlRequestInterceptor)
from PyQt6.QtWebEngineWidgets import QWebEngineView
from PyQt6.QtWidgets import (QApplication, QFileDialog, QHBoxLayout, QInputDialog,
                             QLabel, QLineEdit, QMainWindow, QMenu, QPushButton,
                             QTabWidget, QToolBar, QToolButton, QVBoxLayout, QWidget)

# udm=14 is Google's plain "Web" results, without the AI Overview
SEARCH = "https://www.google.com/search?udm=14&q="
HOME = "https://www.google.com"
ADS = ("doubleclick.net", "googlesyndication.com", "adnxs.com", "taboola.com", "outbrain.com")


class AdBlock(QWebEngineUrlRequestInterceptor):
    def interceptRequest(self, info):
        host = info.requestUrl().host()
        if any(host == ad or host.endswith("." + ad) for ad in ADS):
            info.block(True)


class Tab(QWebEngineView):
    def __init__(self, browser, profile):
        super().__init__()
        self.browser, self.prof = browser, profile
        self.setPage(QWebEnginePage(profile, self))

    def createWindow(self, _type):
        return self.browser.new_tab(None, self.prof)


class Browser(QMainWindow):
    answered = pyqtSignal(str, str)

    def __init__(self):
        super().__init__()
        self.resize(1200, 800)
        self.store = QSettings("Lumen", "Lumen")
        self.profile = QWebEngineProfile("Lumen", self)   # saved between runs
        self.private = QWebEngineProfile(self)            # forgotten on close
        self.blocker = AdBlock(self)
        for p in (self.profile, self.private):
            p.setUrlRequestInterceptor(self.blocker)
            p.downloadRequested.connect(lambda item: item.accept())
        self.extensions = self.profile.extensionManager()
        self.extensions.installFinished.connect(self.installed)

        self.tabs = QTabWidget(documentMode=True, tabsClosable=True, movable=True)
        self.tabs.tabCloseRequested.connect(self.close_tab)
        self.tabs.currentChanged.connect(self.refresh)

        # Claude overview panel, shown on search results
        self.card = QWidget()
        row = QHBoxLayout(self.card)
        self.answer = QLabel(wordWrap=True)
        self.ask_button = QPushButton("Claude overview")
        self.ask_button.clicked.connect(self.ask)
        row.addWidget(self.ask_button)
        row.addWidget(self.answer, 1)
        self.answered.connect(self.show_answer)

        body = QWidget()
        layout = QVBoxLayout(body)
        layout.setContentsMargins(0, 0, 0, 0)
        layout.addWidget(self.card)
        layout.addWidget(self.tabs, 1)
        self.setCentralWidget(body)

        bar = QToolBar(movable=False)
        self.addToolBar(bar)
        self.act(bar, "◀", "Alt+Left", lambda: self.view().back())
        self.act(bar, "▶", "Alt+Right", lambda: self.view().forward())
        self.act(bar, "⟳", "Ctrl+R", lambda: self.view().reload())
        self.address = QLineEdit(placeholderText="Search Google or type an address")
        self.address.returnPressed.connect(lambda: self.go(self.address.text()))
        bar.addWidget(self.address)
        self.act(bar, "+", "Ctrl+T", lambda: self.new_tab())

        menu = QMenu(self)
        self.act(menu, "New private tab", "Ctrl+Shift+N", lambda: self.new_tab(HOME, self.private))
        self.act(menu, "Close tab", "Ctrl+W", lambda: self.close_tab(self.tabs.currentIndex()))
        self.act(menu, "Add bookmark", "Ctrl+D", self.bookmark)
        self.act(menu, "Find on page", "Ctrl+F", self.find)
        self.marks = menu.addMenu("Bookmarks")
        self.past = menu.addMenu("History")
        self.marks.aboutToShow.connect(lambda: self.fill(self.marks, "bookmarks"))
        self.past.aboutToShow.connect(lambda: self.fill(self.past, "history"))
        menu.addSeparator()
        self.act(menu, "Chrome Web Store", "", lambda: self.go("https://chromewebstore.google.com"))
        self.act(menu, "Install this extension", "", self.install_from_store)
        self.act(menu, "Install extension file…", "", self.install_file)
        self.act(menu, "Claude API key…", "", self.set_key)
        button = QToolButton(text="⋯")
        button.setMenu(menu)
        button.setPopupMode(QToolButton.ToolButtonPopupMode.InstantPopup)
        bar.addWidget(button)
        self.addActions(menu.actions())

        self.new_tab()

    def act(self, where, text, keys, slot):
        action = QAction(text, self)
        if keys:
            action.setShortcut(QKeySequence(keys))
        action.triggered.connect(lambda _=False: slot())
        where.addAction(action)

    # Tabs and navigation
    def view(self):
        return self.tabs.currentWidget()

    def new_tab(self, url=HOME, profile=None):
        tab = Tab(self, profile or self.profile)
        self.tabs.setCurrentIndex(self.tabs.addTab(tab, "New tab"))
        tab.titleChanged.connect(lambda title, t=tab: self.tabs.setTabText(
            self.tabs.indexOf(t), ("🕶 " if t.prof is self.private else "") + title[:25]))
        tab.urlChanged.connect(lambda _u, t=tab: t is self.view() and self.refresh())
        tab.loadFinished.connect(lambda ok, t=tab: self.remember(t, ok))
        if url:
            tab.load(QUrl(url))
        return tab

    def close_tab(self, index):
        if self.tabs.count() == 1:
            self.close()
            return
        tab = self.tabs.widget(index)
        self.tabs.removeTab(index)
        tab.deleteLater()

    def go(self, text):
        text = text.strip()
        if not text:
            return
        if "://" in text:
            url = text
        elif "." in text and " " not in text:
            url = "https://" + text
        else:
            url = SEARCH + quote_plus(text)
        self.view().load(QUrl(url))

    def query(self):
        url = urlparse(self.view().url().toString())
        if "google." in url.netloc and url.path == "/search":
            return parse_qs(url.query).get("q", [""])[0]
        return ""

    def refresh(self, *_):
        if not self.view():
            return
        self.address.setText(self.view().url().toString())
        self.address.setCursorPosition(0)
        self.card.setVisible(bool(self.query()))
        self.answer.clear()

    def find(self):
        text, ok = QInputDialog.getText(self, "Find on page", "Find:")
        if ok:
            self.view().findText(text)

    # Bookmarks and history
    def saved(self, key):
        return json.loads(self.store.value(key, "[]"))

    def remember(self, tab, ok):
        if ok and tab.prof is self.profile:
            page = [tab.title(), tab.url().toString()]
            old = [p for p in self.saved("history") if p[1] != page[1]]
            self.store.setValue("history", json.dumps([page] + old[:99]))

    def bookmark(self):
        page = [self.view().title(), self.view().url().toString()]
        self.store.setValue("bookmarks", json.dumps(self.saved("bookmarks") + [page]))

    def fill(self, menu, key):
        menu.clear()
        for title, url in self.saved(key)[:30]:
            menu.addAction(title[:60] or url, lambda u=url: self.go(u))

    # Extensions
    def install(self, data, name):
        if data[:4] == b"Cr24":  # strip the .crx header to leave a zip
            data = data[12 + int.from_bytes(data[8:12], "little"):]
        path = Path(tempfile.gettempdir()) / f"{name}.zip"
        path.write_bytes(data)
        self.extensions.installExtension(str(path))

    def install_file(self):
        name, _ = QFileDialog.getOpenFileName(self, "Extension", "", "Extensions (*.crx *.zip)")
        if name:
            self.install(Path(name).read_bytes(), Path(name).stem)

    def install_from_store(self):
        url = urlparse(self.view().url().toString())
        ext_id = url.path.rstrip("/").split("/")[-1]
        if url.netloc != "chromewebstore.google.com" or len(ext_id) != 32:
            self.statusBar().showMessage("Open an extension's store page first.", 5000)
            return
        link = ("https://clients2.google.com/service/update2/crx?response=redirect"
                f"&prodversion=140.0&acceptformat=crx3&x=id%3D{ext_id}%26uc")
        try:
            with urllib.request.urlopen(link, timeout=30) as reply:
                self.install(reply.read(), ext_id)
        except OSError as error:
            self.statusBar().showMessage(f"Download failed: {error}", 8000)

    def installed(self, info):
        message = info.error() or f"Installed {info.name()}. Reload the page."
        self.statusBar().showMessage(message, 8000)

    # Claude
    def set_key(self):
        key, ok = QInputDialog.getText(self, "Claude API key", "Key:", QLineEdit.EchoMode.Password)
        if ok:
            self.store.setValue("key", key.strip())

    def ask(self):
        query, key = self.query(), self.store.value("key", "")
        if not key:
            self.answer.setText("Add your API key from the ⋯ menu first.")
            return
        self.answer.setText("Thinking…")
        threading.Thread(target=self.fetch, args=(query, key), daemon=True).start()

    def fetch(self, query, key):
        body = {"model": "claude-haiku-5-5", "max_tokens": 1000,
                "system": "Give a search overview in under 100 words. Say when you're "
                          "unsure or the facts may have changed.",
                "messages": [{"role": "user", "content": query}]}
        request = urllib.request.Request(
            "https://api.anthropic.com/v1/messages", json.dumps(body).encode(),
            {"x-api-key": key, "anthropic-version": "2023-06-01",
             "content-type": "application/json"})
        try:
            with urllib.request.urlopen(request, timeout=60) as reply:
                blocks = json.load(reply)["content"]
            text = "".join(b.get("text", "") for b in blocks)
        except (OSError, ValueError, KeyError):
            text = "Couldn't get an overview. Check your key, credit and connection."
        self.answered.emit(query, text)

    def show_answer(self, query, text):
        if query == self.query():
            self.answer.setText(text)


if __name__ == "__main__":
    app = QApplication(sys.argv)
    window = Browser()
    window.show()
    sys.exit(app.exec())
