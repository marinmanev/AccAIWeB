#!/usr/bin/env python3
"""Rewrites the baseline list in NomenclatureBaseline.cs from the dataset files in src/AccAI.Core/Nomenclatures/Data.

Run only after the import output and the original files were reviewed (docs/NOMENCLATURES.md). Usage:
    python3 -I tools/nomenclatures/update_baseline.py
"""
import hashlib, pathlib, re, sys

root = pathlib.Path(__file__).resolve().parents[2]
data = root / "src/AccAI.Core/Nomenclatures/Data"
cs = root / "src/AccAI.Core/Nomenclatures/NomenclatureBaseline.cs"
lines = []
for f in sorted(data.glob("*.json")):
    sha = hashlib.sha256(f.read_bytes()).hexdigest()
    # Resource names follow the default MSBuild rule: <RootNamespace>.<folder path with dots>.<file name>.
    lines.append(f'        ["AccAI.Core.Nomenclatures.Data.{f.name}"] = "{sha}",')
text = cs.read_text(encoding="utf-8")
new, n = re.subn(r"(// BASELINE-START\n).*?(\s*// BASELINE-END)", lambda m: m.group(1) + "\n".join(lines) + m.group(2), text, flags=re.S)
if n != 1:
    sys.exit("Markers not found")
cs.write_text(new, encoding="utf-8")
print("\n".join(lines))
