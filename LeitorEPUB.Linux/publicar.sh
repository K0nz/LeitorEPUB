#!/usr/bin/env bash
# Gera o pacote Linux x64 autocontido (não precisa ter .NET instalado para usar).
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
OUT_DIR="${1:-$ROOT_DIR/dist/linux-x64}"

if ! command -v dotnet >/dev/null 2>&1; then
  echo "Erro: dotnet SDK não encontrado no PATH." >&2
  exit 1
fi

echo "Publicando LeitorEPUB para Linux x64 em: $OUT_DIR"
rm -rf "$OUT_DIR"

# --self-contained true: leva o runtime .NET 10 junto.
# PublishSingleFile: um único executável LeitorEPUB (as bibliotecas nativas são
# extraídas automaticamente em cache na primeira execução).
dotnet publish "$SCRIPT_DIR/LeitorEPUB.Linux.csproj" \
  -c Release \
  -r linux-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "$OUT_DIR" \
  --nologo \
  -v:minimal

cp "$SCRIPT_DIR/instalar.sh" "$OUT_DIR/instalar.sh"
cp "$SCRIPT_DIR/instalar-voz-neural.sh" "$OUT_DIR/instalar-voz-neural.sh"
chmod +x "$OUT_DIR/instalar.sh" "$OUT_DIR/instalar-voz-neural.sh" "$OUT_DIR/LeitorEPUB"

echo
echo "Pacote pronto em: $OUT_DIR"
echo "Para instalar no seu usuário: $OUT_DIR/instalar.sh"
echo "Para vozes neurais opcionais (Piper/Kokoro, sem sudo): $OUT_DIR/instalar-voz-neural.sh"
