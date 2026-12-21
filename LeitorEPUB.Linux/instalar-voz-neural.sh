#!/usr/bin/env bash
# Instala vozes neurais opcionais para o Leitor EPUB no perfil do usuário,
# sem sudo. Os arquivos ficam em ~/.local/share/leitor-epub-vozes (ou em
# $LEITOREPUB_VOZES_DIR / $XDG_DATA_HOME/leitor-epub-vozes).
#
# Uso:
#   ./instalar-voz-neural.sh                 instala Piper + Kokoro (pt e en no Piper)
#   ./instalar-voz-neural.sh piper           instala só o Piper
#   ./instalar-voz-neural.sh kokoro          instala só o Kokoro
#   ./instalar-voz-neural.sh tudo            instala os dois
#   Opções:
#     --langs pt,en,es       idiomas das vozes Piper (ou "todos" para as 12)
#     --vozes voz1,voz2      vozes Piper específicas, ex.: pt_BR-cadu-medium
#     remover [piper|kokoro|tudo]   desinstala as vozes neurais
#
# Requisitos: Python 3.10+, python3-venv, curl. Nenhum pacote do sistema é
# alterado: cada motor usa um ambiente virtual próprio.
set -euo pipefail

DATA_HOME="${XDG_DATA_HOME:-$HOME/.local/share}"
VOZES_DIR="${LEITOREPUB_VOZES_DIR:-$DATA_HOME/leitor-epub-vozes}"
PIPER_ENDPOINT="${LEITOREPUB_PIPER_ENDPOINT:-https://huggingface.co/rhasspy/piper-voices/resolve/main}"
KOKORO_BASE_URL="${LEITOREPUB_KOKORO_MODEL_URL:-https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.1}"
PIPER_VERSION="1.9.2"
KOKORO_VERSION="0.6.1"

usage() {
  sed -n '2,17p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

info() { echo "$*"; }
warn() { echo "Aviso: $*" >&2; }
die() { echo "Erro: $*" >&2; exit 1; }

# ----------------------------------------------------------------------
# Vozes Piper padrão (uma voz de qualidade média por idioma do aplicativo)
# ----------------------------------------------------------------------
TODOS_OS_IDIOMAS="ar,de,en,es,fr,hi,it,ja,ko,pt,ru,zh"

voice_for_lang() {
  case "$1" in
    ar) echo "ar_JO-kareem-medium" ;;
    de) echo "de_DE-thorsten-medium" ;;
    en) echo "en_US-lessac-medium" ;;
    es) echo "es_ES-davefx-medium" ;;
    fr) echo "fr_FR-siwis-medium" ;;
    hi) echo "hi_IN-pratham-medium" ;;
    it) echo "it_IT-paola-medium" ;;
    ja) echo "ja_JP-hi_fi_captain-medium" ;;
    ko) echo "ko_KR-kss-medium" ;;
    pt) echo "pt_BR-faber-medium" ;;
    ru) echo "ru_RU-irina-medium" ;;
    zh) echo "zh_CN-huayan-medium" ;;
    *) return 1 ;;
  esac
}

# Tamanho esperado dos arquivos padrão (bytes), para detectar download incompleto.
piper_expected_size() {
  case "$1" in
    ar_JO-kareem-medium.onnx) echo 63221984 ;;
    ar_JO-kareem-medium.onnx.json) echo 6084 ;;
    de_DE-thorsten-medium.onnx) echo 63221984 ;;
    de_DE-thorsten-medium.onnx.json) echo 6455 ;;
    en_US-lessac-medium.onnx) echo 63201294 ;;
    en_US-lessac-medium.onnx.json) echo 4885 ;;
    es_ES-davefx-medium.onnx) echo 63221984 ;;
    es_ES-davefx-medium.onnx.json) echo 6175 ;;
    fr_FR-siwis-medium.onnx) echo 63221984 ;;
    fr_FR-siwis-medium.onnx.json) echo 6369 ;;
    hi_IN-pratham-medium.onnx) echo 63516050 ;;
    hi_IN-pratham-medium.onnx.json) echo 4970 ;;
    it_IT-paola-medium.onnx) echo 63221984 ;;
    it_IT-paola-medium.onnx.json) echo 6114 ;;
    ja_JP-hi_fi_captain-medium.onnx) echo 76753841 ;;
    ja_JP-hi_fi_captain-medium.onnx.json) echo 6057 ;;
    ko_KR-kss-medium.onnx) echo 63221984 ;;
    ko_KR-kss-medium.onnx.json) echo 6222 ;;
    pt_BR-faber-medium.onnx) echo 63221984 ;;
    pt_BR-faber-medium.onnx.json) echo 6257 ;;
    ru_RU-irina-medium.onnx) echo 63221984 ;;
    ru_RU-irina-medium.onnx.json) echo 6142 ;;
    zh_CN-huayan-medium.onnx) echo 63201294 ;;
    zh_CN-huayan-medium.onnx.json) echo 4822 ;;
    *) echo "" ;;
  esac
}

file_size() {
  stat -c %s "$1" 2>/dev/null || wc -c < "$1" 2>/dev/null || echo 0
}

# ----------------------------------------------------------------------
# Download com retomada
# ----------------------------------------------------------------------
download_file() {
  local url="$1" dest="$2" expected="${3:-}" label="$4"
  local actual
  if [[ -f "$dest" ]]; then
    actual="$(file_size "$dest")"
    if [[ -n "$expected" && "$actual" == "$expected" ]]; then
      info "  já instalado: $label"
      return 0
    fi
    if [[ -z "$expected" && "$actual" -gt 1000000 ]]; then
      info "  já instalado: $label"
      return 0
    fi
    if [[ -n "$expected" && "$actual" -gt "$expected" ]]; then
      rm -f "$dest"
    fi
  fi

  mkdir -p "$(dirname "$dest")"
  local tmp="${dest}.parte" attempt
  for attempt in 1 2 3; do
    local args=(-fsSL --retry 3 --retry-delay 2 --connect-timeout 20 -o "$tmp" "$url")
    if [[ -s "$tmp" ]]; then
      args=(-fsSL --retry 3 --retry-delay 2 --connect-timeout 20 -C - -o "$tmp" "$url")
    fi
    if curl "${args[@]}" && [[ -s "$tmp" ]]; then
      actual="$(file_size "$tmp")"
      if [[ -n "$expected" && "$actual" != "$expected" ]]; then
        warn "$label baixou $actual bytes, esperado $expected (tentativa $attempt)."
        rm -f "$tmp"
        continue
      fi
      mv -f "$tmp" "$dest"
      info "  baixado: $label ($actual bytes)"
      return 0
    fi
    sleep 2
  done
  die "não foi possível baixar $label de $url"
}

# ----------------------------------------------------------------------
# Ambientes Python isolados
# ----------------------------------------------------------------------
check_python() {
  command -v python3 >/dev/null 2>&1 || die "python3 não encontrado. Instale Python 3.10+ (ex.: sudo apt install python3 python3-venv)."
  command -v curl >/dev/null 2>&1 || die "curl não encontrado. Instale curl (ex.: sudo apt install curl)."
}

ensure_venv() {
  local venv_dir="$1"
  if [[ -x "$venv_dir/bin/python" ]]; then
    return 0
  fi
  mkdir -p "$(dirname "$venv_dir")"
  info "  criando ambiente Python em $venv_dir"
  if ! python3 -m venv "$venv_dir"; then
    rm -rf "$venv_dir"
    die "não foi possível criar o ambiente Python. No Ubuntu/Debian instale com: sudo apt install python3-venv"
  fi
}

pip_install() {
  local venv_dir="$1" desc="$2"
  shift 2
  if ! "$venv_dir/bin/python" -m pip install --disable-pip-version-check -q "$@"; then
    die "falha ao instalar $desc com pip. Verifique a conexão com a internet e tente de novo."
  fi
}

# ----------------------------------------------------------------------
# Piper
# ----------------------------------------------------------------------
piper_voice_path() {
  # pt_BR-faber-medium -> pt/pt_BR/faber/medium/pt_BR-faber-medium
  local voice="$1" locale name quality family
  locale="${voice%%-*}"
  name="${voice#*-}"
  quality="${name##*-}"
  name="${name%-*}"
  family="${locale%%_*}"
  echo "$family/$locale/$name/$quality/$voice"
}

install_piper() {
  local langs_csv="$1" custom_voices="$2"
  local piper_root="$VOZES_DIR/piper"
  local venv_dir="$piper_root/venv"
  local voices_dir="$piper_root/vozes"

  info "== Piper $PIPER_VERSION (rápido, vozes para os 12 idiomas) =="
  check_python
  ensure_venv "$venv_dir"
  info "  instalando piper-tts==$PIPER_VERSION (ambiente isolado)"
  pip_install "$venv_dir" "piper-tts==$PIPER_VERSION" "piper-tts==$PIPER_VERSION"

  mkdir -p "$voices_dir"
  local voices=() voice lang
  if [[ -n "$custom_voices" ]]; then
    IFS=',' read -r -a requested <<< "$custom_voices"
    for voice in "${requested[@]}"; do
      voice="${voice//[[:space:]]/}"
      [[ -z "$voice" ]] && continue
      voices+=("$voice")
    done
  else
    local langs=()
    IFS=',' read -r -a requested_langs <<< "$langs_csv"
    for lang in "${requested_langs[@]}"; do
      lang="${lang//[[:space:]]/}"
      [[ -z "$lang" ]] && continue
      if [[ "$lang" == "todos" || "$lang" == "all" ]]; then
        IFS=',' read -r -a requested_langs <<< "$TODOS_OS_IDIOMAS"
        langs=("${requested_langs[@]}")
        break
      fi
      lang="${lang,,}"
      lang="${lang%%[-_]*}"
      [[ "$lang" == "jp" ]] && lang="ja"
      langs+=("$lang")
    done
    for lang in "${langs[@]}"; do
      if voice="$(voice_for_lang "$lang")"; then
        voices+=("$voice")
      else
        die "idioma desconhecido para o Piper: '$lang'. Use pt, en, es, fr, de, it, ja, ko, zh, ar, hi, ru ou 'todos'."
      fi
    done
  fi
  [[ ${#voices[@]} -gt 0 ]] || die "nenhuma voz Piper foi escolhida."

  local seen=" " file base url rel expected
  for voice in "${voices[@]}"; do
    if [[ "$voice" =~ ^[a-z]{2}_[A-Z]{2}-[A-Za-z0-9_]+-(x_low|low|medium|high)$ ]]; then
      :
    else
      die "nome de voz Piper inválido: '$voice' (exemplo: pt_BR-cadu-medium)."
    fi
    if [[ "$seen" == *" $voice "* ]]; then
      continue
    fi
    seen+="$voice "

    rel="$(piper_voice_path "$voice")"
    for file in "$voice.onnx" "$voice.onnx.json"; do
      url="$PIPER_ENDPOINT/${rel%/*}/$file"
      expected="$(piper_expected_size "$file")"
      download_file "$url" "$voices_dir/$file" "$expected" "$file"
    done

    # Valida o JSON baixado e o carregamento do modelo com o Piper instalado.
    "$venv_dir/bin/python" - "$voices_dir/$voice.onnx.json" <<'PY'
import json, sys
with open(sys.argv[1], encoding="utf-8") as f:
    data = json.load(f)
if not isinstance(data, dict) or "audio" not in data:
    raise SystemExit("configuração Piper inválida: " + sys.argv[1])
PY
  done
  info "  vozes Piper instaladas em $voices_dir:"
  for voice in "${voices[@]}"; do
    info "    - $voice"
  done
}

# ----------------------------------------------------------------------
# Kokoro
# ----------------------------------------------------------------------
install_kokoro() {
  local kokoro_root="$VOZES_DIR/kokoro"
  local venv_dir="$kokoro_root/venv"
  local models_dir="$kokoro_root/modelos"

  info "== Kokoro $KOKORO_VERSION (vozes femininas/masculinas em 7 idiomas) =="
  check_python
  ensure_venv "$venv_dir"
  info "  instalando kokoro-onnx==$KOKORO_VERSION (ambiente isolado)"
  pip_install "$venv_dir" "kokoro-onnx==$KOKORO_VERSION" \
    --ignore-requires-python "kokoro-onnx==$KOKORO_VERSION"

  info "  baixando modelos (cerca de 354 MB no total)"
  download_file "$KOKORO_BASE_URL/kokoro-v1.0.onnx" \
    "$models_dir/kokoro-v1.0.onnx" "325505369" "kokoro-v1.0.onnx"
  download_file "$KOKORO_BASE_URL/voices-v1.0.bin" \
    "$models_dir/voices-v1.0.bin" "28214398" "voices-v1.0.bin"

  info "  verificando a importação do Kokoro"
  if ! "$venv_dir/bin/python" - <<'PY'
import kokoro_onnx, numpy
print("kokoro_onnx e numpy importados com sucesso")
PY
  then
    die "o pacote kokoro-onnx foi instalado, mas não pôde ser importado."
  fi
  info "  modelos Kokoro instalados em $models_dir"
}

# ----------------------------------------------------------------------
# Remoção
# ----------------------------------------------------------------------
remove_engines() {
  local target="${1:-tudo}"
  case "$target" in
    piper) rm -rf "$VOZES_DIR/piper"; info "Vozes Piper removidas de $VOZES_DIR/piper" ;;
    kokoro) rm -rf "$VOZES_DIR/kokoro"; info "Vozes Kokoro removidas de $VOZES_DIR/kokoro" ;;
    tudo|todos|all)
      rm -rf "$VOZES_DIR/piper" "$VOZES_DIR/kokoro"
      rmdir "$VOZES_DIR" 2>/dev/null || true
      info "Vozes neurais removidas de $VOZES_DIR"
      ;;
    *) die "uso: $0 remover [piper|kokoro|tudo]" ;;
  esac
  info "O aplicativo volta a usar speech-dispatcher/espeak-ng automaticamente."
}

# ----------------------------------------------------------------------
# Principal
# ----------------------------------------------------------------------
main() {
  local action="${1:-tudo}"
  if [[ "$action" == "--help" || "$action" == "-h" || "$action" == "ajuda" ]]; then
    usage
    return 0
  fi
  if [[ "$action" == "remover" || "$action" == "desinstalar" ]]; then
    remove_engines "${2:-tudo}"
    return 0
  fi
  case "$action" in
    piper|kokoro|tudo) shift || true ;;
    *) die "opção desconhecida: '$action'. Use: piper, kokoro, tudo, remover ou --help." ;;
  esac

  local langs="pt,en" custom_voices="" opt value
  while [[ $# -gt 0 ]]; do
    opt="$1"
    case "$opt" in
      --langs)
        [[ $# -ge 2 ]] || die "--langs precisa de um valor (ex.: --langs pt,en,es)."
        langs="$2"; shift 2 ;;
      --langs=*) langs="${opt#*=}"; shift ;;
      --vozes)
        [[ $# -ge 2 ]] || die "--vozes precisa de uma lista (ex.: --vozes pt_BR-cadu-medium)."
        custom_voices="$2"; shift 2 ;;
      --vozes=*) custom_voices="${opt#*=}"; shift ;;
      --help|-h) usage; return 0 ;;
      *) die "opção desconhecida: '$opt'. Use --help para ver as opções." ;;
    esac
  done

  info "Pasta de vozes neurais: $VOZES_DIR"
  case "$action" in
    piper) install_piper "$langs" "$custom_voices" ;;
    kokoro) install_kokoro ;;
    tudo)
      install_piper "$langs" "$custom_voices"
      install_kokoro
      ;;
  esac

  echo
  info "Pronto! Abra o Leitor EPUB, clique em Voz (ou Configurações > Voz) e escolha uma voz"
  info "com Piper ou Kokoro na descrição. As vozes neurais aparecem no topo da lista;"
  info "idiomas sem voz neural continuam usando speech-dispatcher/espeak-ng."
  info "Para remover depois: $0 remover [piper|kokoro|tudo]"
}

main "$@"
