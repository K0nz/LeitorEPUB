#!/usr/bin/env bash
# Instala o Leitor EPUB no perfil do usuário (~/.local), sem sudo:
#   - copia o aplicativo publicado para ~/.local/share/leitor-epub
#   - cria o comando "leitor-epub" em ~/.local/bin
#   - instala ícone, atalho no menu e associação com os formatos de livro associáveis
#
# Uso:
#   ./instalar.sh              instala (ou atualiza)
#   ./instalar.sh --uninstall  remove a instalação do usuário
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
MIMES=(
  "application/epub+zip"
  "application/x-mobipocket-ebook"
  "application/vnd.amazon.mobi8-ebook"
  "text/markdown"
)
LEGACY_HTML_MIMES=(
  "text/html"
  "application/xhtml+xml"
)
MIME_TYPE_LINE=""
for mime in "${MIMES[@]}"; do
  MIME_TYPE_LINE+="$mime;"
done
DESKTOP_ID="leitor-epub.desktop"

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
CONFIG_HOME="${XDG_CONFIG_HOME:-$HOME/.config}"
BIN_DIR="${XDG_BIN_HOME:-$HOME/.local/bin}"

APP_DIR="$DATA_HOME/leitor-epub"
LAUNCHER="$BIN_DIR/leitor-epub"
APPS_DIR="$DATA_HOME/applications"
DESKTOP_FILE="$APPS_DIR/$DESKTOP_ID"
ICON_DIR="$DATA_HOME/icons/hicolor/256x256/apps"
ICON_FILE="$ICON_DIR/leitor-epub.png"
MIMEAPPS="$CONFIG_HOME/mimeapps.list"

# Escapa um valor para uso entre aspas duplas no Exec de um .desktop (e no shell).
quote_value() {
  printf '"%s"' "$(printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' -e 's/`/\\`/g' -e 's/\$/\\$/g')"
}

run_if_available() {
  local cmd="$1"
  shift
  if command -v "$cmd" >/dev/null 2>&1; then
    "$cmd" "$@" >/dev/null 2>&1 || true
  fi
}

read -r -d '' UPDATE_MIMEAPPS_AWK <<'AWK' || true
BEGIN { in_def = 0; wrote = 0; seen = 0 }
function emit_missing() {
  if (!wrote) { print mime "=" entry; wrote = 1 }
}
/^[[:space:]]*\[/ {
  if (in_def) emit_missing()
  line = $0
  gsub(/^[[:space:]]+|[[:space:]]+$/, "", line)
  in_def = (line == "[Default Applications]")
  if (in_def) seen = 1
  print
  next
}
in_def && index($0, mime "=") == 1 {
  if (!wrote) { print mime "=" entry; wrote = 1 }
  next
}
{ print }
END {
  if (!wrote) {
    if (!seen) { print ""; print "[Default Applications]" }
    print mime "=" entry
  }
}
AWK

read -r -d '' STRIP_MIMEAPPS_AWK <<'AWK' || true
BEGIN { in_def = 0 }
/^[[:space:]]*\[/ {
  line = $0
  gsub(/^[[:space:]]+|[[:space:]]+$/, "", line)
  in_def = (line == "[Default Applications]")
  print
  next
}
in_def && index($0, mime "=") == 1 {
  value = substr($0, length(mime) + 2)
  n = split(value, parts, ";")
  out = ""
  for (i = 1; i <= n; i++) {
    p = parts[i]
    gsub(/^[[:space:]]+|[[:space:]]+$/, "", p)
    if (p == "" || p == target) continue
    out = out p ";"
  }
  if (out == "") next
  print mime "=" out
  next
}
{ print }
AWK

update_mimeapps() {
  mkdir -p "$CONFIG_HOME"
  local mime tmp
  for mime in "${MIMES[@]}"; do
    tmp="$(mktemp)"
    if [[ -f "$MIMEAPPS" ]]; then
      awk -v mime="$mime" -v entry="$DESKTOP_ID;" "$UPDATE_MIMEAPPS_AWK" "$MIMEAPPS" > "$tmp"
    else
      awk -v mime="$mime" -v entry="$DESKTOP_ID;" "$UPDATE_MIMEAPPS_AWK" /dev/null > "$tmp"
    fi
    mv "$tmp" "$MIMEAPPS"
  done
  chmod 644 "$MIMEAPPS"
}

remove_from_mimeapps() {
  [[ -f "$MIMEAPPS" ]] || return 0
  local mime tmp
  for mime in "${MIMES[@]}" "${LEGACY_HTML_MIMES[@]}"; do
    tmp="$(mktemp)"
    awk -v mime="$mime" -v target="$DESKTOP_ID" "$STRIP_MIMEAPPS_AWK" "$MIMEAPPS" > "$tmp"
    mv "$tmp" "$MIMEAPPS"
  done
  chmod 644 "$MIMEAPPS"
  rm -f "$MIMEAPPS.new"
}

# Remove somente associações de HTML deixadas pela versão 1.8.0, sem mexer
# nos demais aplicativos nem nos padrões de .txt e de outros tipos.
cleanup_legacy_html_mimeapps() {
  [[ -f "$MIMEAPPS" ]] || return 0
  local mime tmp
  for mime in "${LEGACY_HTML_MIMES[@]}"; do
    tmp="$(mktemp)"
    awk -v mime="$mime" -v target="$DESKTOP_ID" "$STRIP_MIMEAPPS_AWK" "$MIMEAPPS" > "$tmp"
    mv "$tmp" "$MIMEAPPS"
  done
  chmod 644 "$MIMEAPPS"
  rm -f "$MIMEAPPS.new"
}

uninstall() {
  rm -rf "$APP_DIR"
  rm -f "$LAUNCHER" "$DESKTOP_FILE" "$ICON_FILE"
  remove_from_mimeapps
  rm -f "$MIMEAPPS.new"
  run_if_available update-desktop-database "$APPS_DIR"
  run_if_available gtk-update-icon-cache -q -t -f "$DATA_HOME/icons/hicolor"
  echo "Leitor EPUB removido do perfil do usuário."
  echo "Preferências e progresso de leitura foram mantidos em $DATA_HOME/LeitorEPUB."
}

if [[ "${1:-}" == "--uninstall" || "${1:-}" == "remover" ]]; then
  uninstall
  exit 0
fi

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" || "${1:-}" == "ajuda" ]]; then
  sed -n '2,9p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
  exit 0
fi

find_app_source() {
  if [[ -n "${LEITOREPUB_APP_DIR:-}" && -x "${LEITOREPUB_APP_DIR}/LeitorEPUB" ]]; then
    printf '%s\n' "$LEITOREPUB_APP_DIR"
    return 0
  fi
  if [[ -x "$SCRIPT_DIR/LeitorEPUB" ]]; then
    printf '%s\n' "$SCRIPT_DIR"
    return 0
  fi
  if [[ -x "$SCRIPT_DIR/dist/linux-x64/LeitorEPUB" ]]; then
    printf '%s\n' "$SCRIPT_DIR/dist/linux-x64"
    return 0
  fi
  if [[ -x "$SCRIPT_DIR/../dist/linux-x64/LeitorEPUB" ]]; then
    printf '%s\n' "$SCRIPT_DIR/../dist/linux-x64"
    return 0
  fi
  return 1
}

if ! APP_SOURCE="$(find_app_source)"; then
  echo "Erro: executável LeitorEPUB não encontrado." >&2
  echo "Gere o pacote primeiro com ./publicar.sh ou execute este script de dentro de dist/linux-x64." >&2
  exit 1
fi

echo "Instalando Leitor EPUB a partir de: $APP_SOURCE"

SRC_REAL="$(realpath "$APP_SOURCE" 2>/dev/null || printf '%s' "$APP_SOURCE")"
DST_REAL="$(realpath -m "$APP_DIR" 2>/dev/null || printf '%s' "$APP_DIR")"
if [[ "$SRC_REAL" != "$DST_REAL" ]]; then
  rm -rf "$APP_DIR"
  mkdir -p "$APP_DIR"
  cp -a "$APP_SOURCE/." "$APP_DIR/"
fi

mkdir -p "$BIN_DIR" "$APPS_DIR" "$ICON_DIR"

# Comando de terminal: leitor-epub [arquivo]
{
  echo '#!/usr/bin/env sh'
  printf 'exec %s "$@"\n' "$(quote_value "$APP_DIR/LeitorEPUB")"
} > "$LAUNCHER"
chmod 755 "$LAUNCHER"

# Ícone do menu/atalho.
ICON_SOURCE=""
for candidate in \
  "$APP_DIR/Assets/leitor-mark-256.png" \
  "$APP_DIR/leitor-mark-256.png" \
  "$APP_DIR/../LeitorEPUB/Resources/Brand/leitor-mark-256.png" \
  "$SCRIPT_DIR/../LeitorEPUB/Resources/Brand/leitor-mark-256.png"
do
  if [[ -f "$candidate" ]]; then
    ICON_SOURCE="$candidate"
    break
  fi
done
if [[ -n "$ICON_SOURCE" ]]; then
  cp "$ICON_SOURCE" "$ICON_FILE"
fi

# Entrada no menu de aplicativos, com %U para receber arquivos dos formatos associáveis.
EXEC_LAUNCHER="$(quote_value "$LAUNCHER")"
cat > "$DESKTOP_FILE" <<EOF
[Desktop Entry]
Type=Application
Version=1.0
Name=Leitor EPUB
Comment=Leitor de livros em voz alta
Exec=$EXEC_LAUNCHER %U
Icon=leitor-epub
Terminal=false
Categories=Office;Viewer;
MimeType=$MIME_TYPE_LINE
StartupNotify=true
StartupWMClass=LeitorEPUB
EOF
chmod 644 "$DESKTOP_FILE"

# Associação dos formatos de livro como padrão do usuário. HTML e .txt mantêm
# o aplicativo padrão do sistema.
if command -v xdg-mime >/dev/null 2>&1; then
  for mime in "${MIMES[@]}"; do
    xdg-mime default "$DESKTOP_ID" "$mime" >/dev/null 2>&1 || true
  done
fi
update_mimeapps
cleanup_legacy_html_mimeapps
rm -f "$MIMEAPPS.new"

run_if_available update-desktop-database "$APPS_DIR"
run_if_available gtk-update-icon-cache -q -t -f "$DATA_HOME/icons/hicolor"

echo
echo "Leitor EPUB instalado com sucesso!"
echo "  Aplicativo: $APP_DIR/LeitorEPUB"
echo "  Comando:    $LAUNCHER"
echo "  Atalho:     $DESKTOP_FILE"
echo "  Associação: $DESKTOP_ID ($MIME_TYPE_LINE)"
echo
echo "Abra um livro com: leitor-epub /caminho/do/livro.epub"
case ":$PATH:" in
  *":$BIN_DIR:"*) ;;
  *)
    echo "Dica: adicione $BIN_DIR ao PATH para usar o comando leitor-epub (ex.: export PATH=\"\$HOME/.local/bin:\$PATH\")."
    ;;
esac
echo "Para voz, use as vozes neurais opcionais (sem sudo): $APP_DIR/instalar-voz-neural.sh"
echo "Ou instale speech-dispatcher/espeak-ng como alternativa (ex.: sudo apt install speech-dispatcher espeak-ng)."
echo "Para desinstalar: $0 --uninstall"
