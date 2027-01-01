"""Check UI references, culture parity and formatting placeholders."""
from pathlib import Path
import re
import xml.etree.ElementTree as ET
from string import Formatter

root = Path(__file__).resolve().parents[1]
def resources(name):
    values = {}
    for node in ET.parse(root / 'Resources' / name).findall('data'):
        key = node.attrib['name']
        value = node.findtext('value')
        assert value and key not in values, key
        values[key] = sorted((field, fmt) for _,field,fmt,_ in Formatter().parse(value) if field is not None)
    return values

en = resources('Strings.resx')
assert en == resources('Strings.ja.resx')
used = set()
for path in [*root.glob('*.cs'), *root.glob('*.xaml')]:
    for key in re.findall(r'(?:Ui\.Get\("|\{loc:Text )(\w+)', path.read_text()):
        assert key in en, (path, key)
        used.add(key)
assert used == set(en), set(en) - used
print(f'PASS {len(en)} UI resources, Japanese and English')
