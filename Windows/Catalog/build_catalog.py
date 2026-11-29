"""Build the offline English library catalogue from a TitleDB regional JSON file."""
import gzip
import html
import json
from pathlib import Path
import re
import sys

output = {}
for game in json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")).values():
    title = game.get("id") or ""
    if not re.fullmatch(r"[0-9a-fA-F]{16}", title):
        continue
    text = game.get("description") or game.get("intro") or ""
    text = " ".join(html.unescape(re.sub(r"<[^>]+>", " ", text)).split())
    if len(text) > 800:
        text = text[:798].rsplit(" ", 1)[0] + "…"
    icon = re.fullmatch(r"https://img-eshop\.cdn\.nintendo\.net/i/([0-9a-f]{64})\.jpg", game.get("iconUrl") or "")
    row = [game.get("name") or "", text, icon.group(1) if icon else ""]
    key = title.upper()
    if key not in output or tuple(map(bool,row[1:])) > tuple(map(bool,output[key][1:])):
        output[key] = row
data = json.dumps(output, ensure_ascii=False, separators=(",", ":"),sort_keys=True).encode()
Path(__file__).with_name("game-details.json.gz").write_bytes(gzip.compress(data, compresslevel=9, mtime=0))
print(len(output), "catalogue titles")
