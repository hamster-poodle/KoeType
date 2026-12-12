"""Extract menu labels from the same translations as the Windows desktop."""
import json
import sys
from pathlib import Path

root = Path(__file__).resolve().parents[1]
catalog = json.loads((root / "preview/press-key/locales.json").read_text("utf-8"))
dictionary = json.loads((root / "preview/mac/dictionary-locales.json").read_text("utf-8"))
extra_keys = ["tray.cancel", "tray.exit", "history.copy", "tray.stop", "tray.recording", "tray.transcribing"]
short = ["cancel", "exit", "copy", "stop", "record", "processing"]
fallback = {
    "en": ["Cancel", "Quit", "Copy from history", "Finish recording", "Record", "Transcribing"],
    "ja": ["取り消す", "終了", "履歴からコピー", "録音を確定", "録音", "認識中"],
}
result = {}
for locale, entry in catalog.items():
    strings = entry["strings"]
    desktop = {} if locale in fallback else \
        json.loads((root / f"src/Desktop/Locales/{locale}.json").read_text("utf-8"))["strings"]
    values = fallback.get(locale) or [desktop["desktop." + k] for k in extra_keys]
    watch = desktop.get("desktop.dictionary.watchWords") or dictionary[locale]["dictionary.watchWords"]
    result[locale] = dict(zip(short, values), dictionary=watch + "…", settings=strings["nav.settings"] + "…",
                          history=strings["nav.history"] + "…", key=strings["settings.key"] + "…")
Path(sys.argv[1]).write_text(json.dumps(result, ensure_ascii=False), encoding="utf-8")
