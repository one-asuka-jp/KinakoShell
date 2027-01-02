"""Static layout checks. WPF rendering must also be checked on Windows."""
from pathlib import Path
from xml.etree import ElementTree as ET
root = Path(__file__).resolve().parents[1]
key = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
app = ET.parse(root / "App.xaml")
resources = {node.get(key): node for node in app.iter() if node.get(key)}
for tone in ("Idle", "Pending", "Held", "Fixed", "Live"):
    color = resources["Access" + tone].get("Color")
    rgb = [int(color[i:i+2], 16)/255 for i in (1, 3, 5)]
    linear = [c/12.92 if c <= .04045 else ((c+.055)/1.055)**2.4 for c in rgb]
    luminance = sum(c*w for c,w in zip(linear, (.2126,.7152,.0722)))
    assert 1.05/(luminance+.05) >= 4.5, tone
main = ET.parse(root / "MainWindow.xaml")
nodes = {n.get("Name"): n for n in main.iter() if n.get("Name")}
for name in ("ShellChoice",
             "Local","SaveShell","Stop","ChatSlot","View","AccessLabel","LiveButton"):
    assert name in nodes, name
assert nodes["AccessBadge"].get("Click") == "OpenViewers"
assert not {"Target","Port","KeyFile","KeyLabel","ClearKey","Connect","SshPanel"}.intersection(nodes)
assert "ssh.exe" not in (root / "ConPtySession.cs").read_text().lower()
assert nodes["Stop"].get("Click") == "EndShell"
assert nodes["View"] is list(main.getroot()[0])[-1]
for file in root.glob("*.xaml"):
    code = "\n".join(p.read_text() for p in root.glob("*.cs") if "partial class "+file.stem in p.read_text())
    for elem in ET.parse(file).iter():
        for event in ("Click","KeyDown","Checked","Unchecked","SelectionChanged"):
            if event in elem.attrib:
                assert elem.get(event)+"(" in code, (file, event)
print("PASS layout references, handlers, terminal fill and status contrast")

palette = {n.get(key): n for n in ET.parse(root / "ControlColors.xaml").getroot()}
def light(name):
    node = palette[name]
    rgb = node.get("Color")
    if rgb:
        return light(rgb.removeprefix("{StaticResource ").removesuffix("}"))
    values = [int(node.text[i:i+2], 16)/255 for i in (1, 3, 5)]
    return sum((v/12.92 if v <= .04045 else ((v+.055)/1.055)**2.4)*weight
               for v,weight in zip(values, (.2126,.7152,.0722)))

def contrast(a, b):
    low, high = sorted((light(a), light(b)))
    return (high+.05)/(low+.05)

ratios = []
assert contrast("PaletteRedColor", "ButtonForeground") >= 4.5
for control in ["Button", "AccentButton", "TextControl", "ComboBox", "ToggleButton"]:
    states = ["", "PointerOver", "Focused" if control in ("TextControl","ComboBox") else "Pressed"]
    if control not in ("ToggleButton", "AccentButton"):
        states.append("Disabled")
    for state in states:
        bg = control + "Background" + state
        fg = control + "Foreground" + state
        if fg not in palette:
            fg = control + "Foreground"
        ratios.append(contrast(bg, fg))
        assert ratios[-1] >= 4.5, (bg,fg,ratios[-1])
        if control not in ("AccentButton",):
            assert contrast(bg, "InactiveLine" if state == "Disabled" else "Outline") >= 3, bg
for bg in ["ToggleButtonBackgroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonBackgroundCheckedPressed"]:
    assert contrast(bg,"ToggleButtonForegroundChecked") >= 4.5
print(f"PASS control color contrast, minimum {min(ratios):.2f}:1")

tabs = ET.parse(root / "MaskManager.xaml").find(".//{*}TabControl")
assert len(tabs.findall("{*}TabItem")) == 2
def brush_light(name):
    color = resources[name].get("Color")
    rgb = [int(color[i:i+2],16)/255 for i in (1,3,5)]
    return sum((v/12.92 if v <= .04045 else ((v+.055)/1.055)**2.4)*weight
               for v,weight in zip(rgb,(.2126,.7152,.0722)))

backgrounds = [tabs.find(".//{*}Border").get("Background")]
backgrounds.extend(n.get("Value") for n in tabs.findall(".//{*}Setter[@Property='Background']"))
assert len(backgrounds) == 3
ratios = [(brush_light("ShellText")+.05)/(brush_light(bg.split()[1][:-1])+.05) for bg in backgrounds]
assert min(ratios) >= 4.5
print(f"PASS mask tabs (normal, hover, selected), minimum {min(ratios):.2f}:1")

live = ET.parse(root / "LiveWindow.xaml")
assert live.find(".//{*}CheckBox[@Name='ExcludePrevious']").get("IsChecked") == "True"
print("PASS full live excludes previous screen by default")

pages = tabs.findall("{*}TabItem")
assert len(pages) == 2
controls = [{node.get("Name") for node in page.iter()} for page in pages]
assert {"Presets", "FieldOption", "IPv4Option", "IPv6Option"} <= controls[0]
assert {"Hidden", "Note", "Category", "ItemsList"} <= controls[1]
assert not {"Hidden", "Note", "Category"}.intersection(controls[0])
for page in pages:
    assert {"NewItem", "CloseManager"} <= {node.get("Click") for node in page.iter()}
print("PASS preset list has its own page without the registration form")

version = ET.parse(root / "KinakoShell.csproj").findtext(".//Version")
assert version and version == ET.parse(root / "receiver/Receiver.csproj").findtext(".//Version")
assert version in ET.parse(root / "MainWindow.xaml").getroot().attrib["Title"]
print("PASS Windows, title and Receiver version", version)

panels = (root / "LivePanels.cs").read_text(encoding="utf-8")
direct = panels.split("direct.Click +=", 1)[1].split("publish.Click +=", 1)[0]
assert direct.index("CanPublishDirect()") < direct.index("BeginEdit();") < direct.index("PublishFrozen();")
assert "publish.Click += (_,_) => PublishFrozen();" in panels
publish = panels.split("void PublishFrozen()", 1)[1].split("history = approved = value;", 1)[0]
assert publish.index("Masks.CheckExport") < publish.index("MessageBoxButton.YesNo") < publish.rindex("Masks.CheckExport")
assert "value != output.Text" in publish and "version != Version" in publish
print("PASS direct and edited snapshots share preflight and confirmation")

keys = ET.parse(root / "PublisherKeyWindow.xaml")
assert live.find(".//{*}Button[@Click='OpenPublisherKey']") is not None
assert live.find(".//{*}Button[@Click='RotateKey']") is None
assert keys.find(".//{*}Button[@Click='RotateKey']") is not None
assert keys.find(".//{*}TextBox[@Name='Fingerprint']").get("IsReadOnly") == "True"
assert live.find(".//{*}Expander[@Name='LogOptions']").get("IsExpanded") == "False"
assert live.find(".//{*}ScrollViewer//{*}Button[@Click='Accept']") is None
assert live.find(".//{*}DockPanel/{*}StackPanel/{*}Button[@Click='Accept']") is not None
print("PASS separate key dialog, collapsed log settings and fixed sharing actions")

import re
def ratio_hex(a,b):
    for key_name,value in (('ink',a),('fill',b)):
        palette[key_name] = ET.Element("Color")
        palette[key_name].text = value
    return contrast('ink','fill')

logs = live.find(".//{*}Expander[@Name='LogOptions']")
header = logs.find(".//{*}Border[@{http://schemas.microsoft.com/winfx/2006/xaml}Name='Bar']")
fills = [header.get("Background")] + [x.get("Value") for x in logs.findall(".//{*}Setter[@Property='Background']")]
inks = [logs.find(".//{*}Path").get("Stroke"), logs.find(".//{*}TextBlock").get("Foreground"), resources['ShellWarning'].get('Color')]
log_inks = [item.get("Color") for item in live.findall(".//{*}SolidColorBrush") if item.get(key,"").startswith("Log")]
assert len(set(log_inks)) == 3 and "#FFFFFF" in log_inks
inks.extend(log_inks)
assert len(fills) == 4
log_ratio = min(ratio_hex(ink,fill) for ink in inks for fill in fills)
source = (root/'ChatColors.cs').read_text()
def shades(field):
    row = next(line for line in source.splitlines() if f"string[] {field} =" in line)
    return re.findall(r'#[0-9A-F]{6}',row)
colors, paper = shades("Hex"), shades("LightHex")
assert len(set(colors)) == len(set(paper)) == 8
chat_ratio = min(ratio_hex(color,'#101C2A') for color in colors)
assert min(log_ratio,chat_ratio) >= 4.5
print(f"PASS log header {log_ratio:.2f}:1 and chat palette {chat_ratio:.2f}:1 minimum")

from math import dist
from itertools import combinations
def lab(c):
    r,g,b=[int(c[i:i+2],16)/255 for i in (1,3,5)]
    r,g,b=[v/12.92 if v<=0.04045 else ((v+0.055)/1.055)**2.4 for v in (r,g,b)]
    l=(.41222*r+.53633*g+.05145*b)**(1/3)
    m=(.2119*r+.6807*g+.1074*b)**(1/3)
    s=(.0883*r+.2817*g+.63*b)**(1/3)
    return (.21045*l+.79362*m-.00407*s,1.978*l-2.429*m+.451*s,.026*l+.783*m-.809*s)

for palette_values in (colors,paper):
    smallest = min(dist(lab(a),lab(b)) for a,b in combinations(palette_values,2))
    assert smallest >= .10
    print(f"PASS minimum OKLab separation {smallest:.3f}")

paper_ratio = min(ratio_hex(c,'#FFFFFF') for c in paper + ['#191970','#2F4F4F','#006400','#8B4513'])
assert paper_ratio >= 4.5
print(f"PASS white chat contrast {paper_ratio:.2f}:1 minimum")
