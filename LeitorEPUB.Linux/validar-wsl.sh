#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
out=$(mktemp -d)
echo "Resultados em $out"
dotnet --version
status=0
dotnet test tests/LeitorEPUB.Linux.Tests/LeitorEPUB.Linux.Tests.csproj -c Release --artifacts-path "$out/build" --logger "trx;LogFileName=linux.trx" --results-directory "$out" || status=1
dotnet publish LeitorEPUB.Linux.csproj -c Release -r linux-x64 --self-contained false --artifacts-path "$out/build" -o "$out/pub"
files=(Resources/Languages/*.json)
for f in "${files[@]}"; do cmp "$f" "$out/pub/$f"; done
echo "${#files[@]} traduções Linux idênticas às publicadas"
test "${#files[@]}" -eq 12
python3 - "$out/linux.trx" "$out/pub" <<'PY'
import json
from pathlib import Path
import sys, xml.etree.ElementTree as ET
def keys(value, prefix=''):
    if isinstance(value, dict):
        for name, child in value.items():
            yield from keys(child, prefix + name + '_')
    else:
        yield prefix[:-1]

languages = Path('Resources/Languages')
for source in sorted((Path('../LeitorEPUB') / languages).glob('*.json')):
    published = Path(sys.argv[2]) / languages / source.name
    original, linux = (set(keys(json.loads(f.read_text(encoding='utf-8-sig'))))
                       for f in (source, published))
    if original - linux:
        sys.exit(f'{source.name}: chaves ausentes {sorted(original - linux)}')
    print(f'{source.name}: {len(original)} chaves do Windows presentes')
counts = ET.parse(sys.argv[1]).find('.//{*}Counters').attrib
print(counts)
if int(counts['total']) < 240 or counts['passed'] != counts['total']:
    sys.exit('Esperados pelo menos 240 testes, todos aprovados')
PY
if [[ $status == 0 && ${1:-} == --abrir ]]; then
    exec dotnet "$out/pub/LeitorEPUB.dll"
fi
exit "$status"
