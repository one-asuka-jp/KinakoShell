"""Package the framework-dependent 0.5 Preview 10 Windows and 0.5 Preview 10 Receiver builds. See PACKAGING.md."""
import hashlib
import xml.etree.ElementTree as ET
import sys
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED

root = Path(__file__).resolve().parents[1]
version = ET.parse(root / "KinakoShell.csproj").findtext(".//Version")
if not version or ET.parse(root / "receiver/Receiver.csproj").findtext(".//Version") != version:
    sys.exit("Windows and Receiver versions must match")
if len(sys.argv) != 5:
    sys.exit("Usage: python tools/package.py WIN_DIR RECEIVER_DIR VIEWER_DIR NEW_OUTPUT_DIR")
win, recv, secure, out = map(Path, sys.argv[1:])


def files(base, names):
    result = {}
    for name in names.split():
        content = (base / name).read_bytes()
        if not content:
            raise ValueError(f"Empty file: {name}")
        result[name] = content
    return result


def package(name, entries):
    path = out / name
    with ZipFile(path, "x", ZIP_DEFLATED) as archive:
        for item, data in entries.items():
            archive.writestr(item, data)
    with ZipFile(path) as archive:
        if archive.namelist() != list(entries) or archive.testzip():
            raise ValueError(name)
        for item, data in entries.items():
            if archive.read(item) != data:
                raise ValueError(item)
    print(name, len(entries), "OK")
    return path.read_bytes()


viewer = files(root, "LICENSE E2EE.md CHANGELOG.md ARCHITECTURE.md viewer.py AI-SETUP.md AI-PROMPT.md SECURITY.md AUTH.md CHAT.md")
receiver = {**viewer, **files(root, "RECEIVER-SETUP.md LIVE.md MASKS.md setup_serve.py PORTS.md"),
            **files(recv, "Receiver.dll Receiver.deps.json Receiver.runtimeconfig.json ja/Receiver.resources.dll")}
windows = files(win, """
KinakoShell.exe KinakoShell.dll KinakoShell.deps.json KinakoShell.runtimeconfig.json ja/KinakoShell.resources.dll
Wpf.Ui.Abstractions.dll Wpf.Ui.dll Microsoft.Web.WebView2.Core.dll
Microsoft.Web.WebView2.WinForms.dll Microsoft.Web.WebView2.Wpf.dll
WebView2Loader.dll runtimes/win-x64/native/WebView2Loader.dll
""")
windows.update(files(root, """
LICENSE WPF-UI-LICENSE.md WPF-UI-ThirdPartyNotices.txt
licenses/WebView2-LICENSE.txt licenses/WebView2-NOTICE.txt
web/xterm-LICENSE.txt web/addon-fit-LICENSE.txt web/index.html
web/xterm.js web/xterm.css web/addon-fit.js web/terminal.js web/live.js
docs/images/session-chat.png docs/images/live-monitor.png docs/images/mask-manager.png
README.md GUIDE.md QUICK.md MASKS.md AI.md LIVE.md RECEIVER-SETUP.md PACKAGING.md setup_serve.py PORTS.md
"""))
windows.update(viewer)
out.mkdir(parents=True, exist_ok=False)
secureViewer = files(secure, "E2EE.dll E2EE.runtimeconfig.json E2EE.deps.json ja/E2EE.resources.dll")
secureViewer.update(files(root,"LICENSE E2EE.md"))
for launcher in ("viewer.cmd", "viewer-temporary.cmd", "viewer-ai.cmd"):
    secureViewer[launcher] = (root / "prototype" / launcher).read_text().replace("\n","\r\n").encode("ascii")
windows["Viewer/KinakoE2Viewer.zip"] = package("KinakoE2Viewer.zip",secureViewer)
windows["Ubuntu/KinakoReceiver.zip"] = package("KinakoReceiver.zip", receiver)
windows["Viewer/KinakoViewer.zip"] = package("KinakoViewer.zip", viewer)
package(f"KinakoShell-{version}-win-x64.zip", windows)
with (out / "SHA256SUMS.txt").open("x", encoding="ascii", newline="\n") as manifest:
    for path in sorted(out.glob("*.zip")):
        print(hashlib.sha256(path.read_bytes()).hexdigest(), path.name, sep="  ", file=manifest)
