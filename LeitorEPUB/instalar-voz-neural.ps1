<#
Instala vozes neurais opcionais (Kokoro e Piper) para o Leitor EPUB no
perfil do usuário, sem privilégios de administrador. Os arquivos ficam em
%LOCALAPPDATA%\LeitorEPUB\vozes (ou em $env:LEITOREPUB_VOZES_DIR / -VozesDir).

Uso:
  .\instalar-voz-neural.ps1                       instala Piper (pt e en) + Kokoro
  .\instalar-voz-neural.ps1 kokoro                instala só o Kokoro (~354 MB)
  .\instalar-voz-neural.ps1 piper                 instala só o Piper (vozes pt e en)
  .\instalar-voz-neural.ps1 tudo                  instala Piper + Kokoro
  .\instalar-voz-neural.ps1 piper -Lang pt,en,es  escolhe os idiomas Piper (ou "todos")
  .\instalar-voz-neural.ps1 piper -Vozes pt_BR-cadu-medium,pt_BR-faber-medium
  .\instalar-voz-neural.ps1 remover kokoro        remove só o Kokoro
  .\instalar-voz-neural.ps1 remover piper         remove só o Piper
  .\instalar-voz-neural.ps1 remover tudo          remove as vozes neurais

Requisitos: Windows 10/11, Python 3.10 a 3.13 e internet. Nenhum pacote do
sistema é alterado: cada motor usa um ambiente virtual Python próprio.
#>
param(
    [Parameter(Position = 0)]
    [string]$Acao = 'tudo',

    [Parameter(Position = 1)]
    [string]$Alvo = '',

    [string]$VozesDir = '',

    [string]$Lang = 'pt,en',

    [string]$Vozes = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$PiperEndpoint = 'https://huggingface.co/rhasspy/piper-voices/resolve/main'
$KokoroBaseUrl = 'https://github.com/thewh1teagle/kokoro-onnx/releases/download/model-files-v1.1'
$PiperVersion = '1.9.2'
$KokoroVersion = '0.6.1'
$TodosOsIdiomas = 'ar,de,en,es,fr,hi,it,ja,ko,pt,ru,zh'

function Write-Info([string]$Message) { Write-Host $Message }
function Write-Warn([string]$Message) { Write-Host "Aviso: $Message" -ForegroundColor Yellow }

function Get-VozesRoot {
    if (-not [string]::IsNullOrWhiteSpace($VozesDir)) {
        return $VozesDir
    }
    if (-not [string]::IsNullOrWhiteSpace($env:LEITOREPUB_VOZES_DIR)) {
        return $env:LEITOREPUB_VOZES_DIR
    }
    $localAppData = $env:LOCALAPPDATA
    if ([string]::IsNullOrWhiteSpace($localAppData)) {
        $localAppData = [Environment]::GetFolderPath('LocalApplicationData')
    }
    return (Join-Path (Join-Path $localAppData 'LeitorEPUB') 'vozes')
}

function Find-Python {
    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:LEITOREPUB_PYTHON)) {
        $candidates += ,@($env:LEITOREPUB_PYTHON)
    }

    $py = Get-Command 'py.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($py) {
        foreach ($versionArg in @('-3.13', '-3.12', '-3.11', '-3.10', '-3')) {
            $candidates += ,@($py.Source, $versionArg)
        }
    }

    foreach ($name in @('python.exe', 'python3.exe')) {
        $cmd = Get-Command $name -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($cmd) {
            $candidates += ,@($cmd.Source)
        }
    }

    foreach ($candidate in $candidates) {
        try {
            $exe = $candidate[0]
            $prefix = @()
            if ($candidate.Count -gt 1) {
                $prefix = $candidate[1..($candidate.Count - 1)]
            }
            $args = @() + $prefix + @(
                '-c',
                'import sys; print(sys.executable); print(sys.version_info[0]*100+sys.version_info[1])'
            )
            $output = & $exe @args 2>$null
            if ($LASTEXITCODE -eq 0 -and $output -and $output.Count -ge 2) {
                $resolved = "$($output[0])".Trim()
                $version = [int]("$($output[1])".Trim())
                if ($version -ge 310 -and $version -lt 314 -and (Test-Path -LiteralPath $resolved)) {
                    return $resolved
                }
            }
        }
        catch { }
    }

    throw 'Python 3.10 a 3.13 não foi encontrado. Instale em https://www.python.org/downloads/ ou defina a variável LEITOREPUB_PYTHON com o caminho do python.exe.'
}

function Ensure-Venv([string]$VenvDir) {
    $venvPython = Join-Path (Join-Path $VenvDir 'Scripts') 'python.exe'
    if (Test-Path -LiteralPath $venvPython) {
        return $venvPython
    }

    Write-Info "  criando ambiente Python em $VenvDir"
    $parent = Split-Path -Parent $VenvDir
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        New-Item -ItemType Directory -Force -Path $parent | Out-Null
    }

    $python = Find-Python
    & $python -m venv $VenvDir
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $venvPython)) {
        if (Test-Path -LiteralPath $VenvDir) {
            Remove-Item -LiteralPath $VenvDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        throw "não foi possível criar o ambiente Python em $VenvDir"
    }
    return $venvPython
}

function Install-Pip([string]$VenvPython, [string]$Description, [string[]]$PipArgs) {
    & $VenvPython -m pip install --disable-pip-version-check --quiet @PipArgs
    if ($LASTEXITCODE -ne 0) {
        throw "falha ao instalar $Description com pip. Verifique a conexão com a internet e tente de novo."
    }
}

function Get-RemoteFile {
    param(
        [string]$Url,
        [string]$Dest,
        [long]$Expected,
        [string]$Label
    )

    if (Test-Path -LiteralPath $Dest) {
        $actual = (Get-Item -LiteralPath $Dest).Length
        if (($Expected -gt 0 -and $actual -eq $Expected) -or
            ($Expected -eq 0 -and $actual -gt 1000)) {
            Write-Info "  já instalado: $Label"
            return
        }
        if ($Expected -gt 0 -and $actual -gt $Expected) {
            Remove-Item -LiteralPath $Dest -Force
        }
    }

    $dir = Split-Path -Parent $Dest
    if (-not [string]::IsNullOrWhiteSpace($dir)) {
        New-Item -ItemType Directory -Force -Path $dir | Out-Null
    }

    $tmp = "$Dest.parte"
    $curl = Get-Command 'curl.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try {
            if ($curl) {
                $curlArgs = @('-fsSL', '--retry', '3', '--retry-delay', '2', '--connect-timeout', '20')
                if ((Test-Path -LiteralPath $tmp) -and ((Get-Item -LiteralPath $tmp).Length -gt 0)) {
                    $curlArgs += @('-C', '-')
                }
                $curlArgs += @('-o', $tmp, $Url)
                & $curl.Source @curlArgs
            }
            else {
                Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $tmp -TimeoutSec 600
            }
        }
        catch { }

        if ((Test-Path -LiteralPath $tmp) -and ((Get-Item -LiteralPath $tmp).Length -gt 0)) {
            $actual = (Get-Item -LiteralPath $tmp).Length
            if ($Expected -gt 0 -and $actual -ne $Expected) {
                Write-Warn "$Label baixou $actual bytes, esperado $Expected (tentativa $attempt)."
                Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
            }
            else {
                Move-Item -LiteralPath $tmp -Destination $Dest -Force
                Write-Info "  baixado: $Label ($actual bytes)"
                return
            }
        }

        Start-Sleep -Seconds 2
    }

    throw "não foi possível baixar $Label de $Url"
}

function Get-PiperVoiceForLanguage([string]$Code) {
    switch ($Code) {
        'ar' { return 'ar_JO-kareem-medium' }
        'de' { return 'de_DE-thorsten-medium' }
        'en' { return 'en_US-lessac-medium' }
        'es' { return 'es_ES-davefx-medium' }
        'fr' { return 'fr_FR-siwis-medium' }
        'hi' { return 'hi_IN-pratham-medium' }
        'it' { return 'it_IT-paola-medium' }
        'ja' { return 'ja_JP-hi_fi_captain-medium' }
        'jp' { return 'ja_JP-hi_fi_captain-medium' }
        'ko' { return 'ko_KR-kss-medium' }
        'pt' { return 'pt_BR-faber-medium' }
        'ru' { return 'ru_RU-irina-medium' }
        'zh' { return 'zh_CN-huayan-medium' }
        default { return '' }
    }
}

function Get-PiperExpectedSize([string]$Voice) {
    switch ($Voice) {
        'ar_JO-kareem-medium' { return 63221984 }
        'de_DE-thorsten-medium' { return 63221984 }
        'en_US-lessac-medium' { return 63201294 }
        'es_ES-davefx-medium' { return 63221984 }
        'fr_FR-siwis-medium' { return 63221984 }
        'hi_IN-pratham-medium' { return 63516050 }
        'it_IT-paola-medium' { return 63221984 }
        'ja_JP-hi_fi_captain-medium' { return 76753841 }
        'ko_KR-kss-medium' { return 63221984 }
        'pt_BR-faber-medium' { return 63221984 }
        'ru_RU-irina-medium' { return 63221984 }
        'zh_CN-huayan-medium' { return 63201294 }
        default { return 0 }
    }
}

function Install-Piper([string]$Root, [string]$LangsCsv, [string]$CustomVoices) {
    $piperRoot = Join-Path $Root 'piper'
    $venvDir = Join-Path $piperRoot 'venv'
    $voicesDir = Join-Path $piperRoot 'vozes'

    Write-Info "== Piper $PiperVersion (rápido, vozes para os 12 idiomas) =="
    $venvPython = Ensure-Venv $venvDir
    Write-Info "  instalando piper-tts==$PiperVersion (ambiente isolado)"
    Install-Pip $venvPython "piper-tts==$PiperVersion" @("piper-tts==$PiperVersion")

    New-Item -ItemType Directory -Force -Path $voicesDir | Out-Null

    $selectedVoices = @()
    if (-not [string]::IsNullOrWhiteSpace($CustomVoices)) {
        foreach ($voice in ($CustomVoices -split ',')) {
            $trimmed = $voice.Trim()
            if ($trimmed) { $selectedVoices += $trimmed }
        }
    }
    else {
        $languages = @()
        $langTokens = @()
        foreach ($lang in ($LangsCsv -split ',')) {
            $token = $lang.Trim().ToLowerInvariant()
            if (-not $token) { continue }
            if ($token -eq 'todos' -or $token -eq 'all') {
                $langTokens = @($TodosOsIdiomas -split ',')
                break
            }
            if ($token -match '[-_]') {
                $token = ($token -split '[-_]')[0]
            }
            $langTokens += $token
        }
        foreach ($lang in $langTokens) {
            $voice = Get-PiperVoiceForLanguage $lang
            if (-not $voice) {
                throw "idioma desconhecido para o Piper: '$lang'. Use pt, en, es, fr, de, it, ja, ko, zh, ar, hi, ru ou 'todos'."
            }
            $languages += $voice
        }
        $selectedVoices = $languages
    }

    if ($selectedVoices.Count -eq 0) {
        throw 'nenhuma voz Piper foi escolhida.'
    }

    $seen = @{}
    foreach ($voice in $selectedVoices) {
        if ($voice -notmatch '^[a-z]{2}_[A-Z]{2}-[A-Za-z0-9_]+-(x_low|low|medium|high)$') {
            throw "nome de voz Piper inválido: '$voice' (exemplo: pt_BR-cadu-medium)."
        }
        if ($seen.ContainsKey($voice)) { continue }
        $seen[$voice] = $true

        $dash = $voice.IndexOf('-')
        $locale = $voice.Substring(0, $dash)
        $rest = $voice.Substring($dash + 1)
        $lastDash = $rest.LastIndexOf('-')
        $name = $rest.Substring(0, $lastDash)
        $quality = $rest.Substring($lastDash + 1)
        $family = ($locale -split '_')[0]
        $relative = "$family/$locale/$name/$quality/$voice"
        $urlBase = "$PiperEndpoint/$relative"
        $expected = Get-PiperExpectedSize $voice

        Get-RemoteFile -Url "$urlBase.onnx" -Dest (Join-Path $voicesDir "$voice.onnx") -Expected $expected -Label "$voice.onnx"
        Get-RemoteFile -Url "$urlBase.onnx.json" -Dest (Join-Path $voicesDir "$voice.onnx.json") -Expected 0 -Label "$voice.onnx.json"

        & $venvPython -c "import json,sys; d=json.load(open(sys.argv[1],encoding='utf-8')); assert isinstance(d,dict) and 'audio' in d" (Join-Path $voicesDir "$voice.onnx.json")
        if ($LASTEXITCODE -ne 0) {
            throw "configuração Piper inválida: $voice.onnx.json"
        }
    }

    Write-Info "  verificando a importação do Piper"
    & $venvPython -c "import piper_tts; print('piper_tts importado com sucesso')"
    if ($LASTEXITCODE -ne 0) {
        throw 'o pacote piper-tts foi instalado, mas não pôde ser importado.'
    }

    Write-Info "  vozes Piper instaladas em ${voicesDir}:"
    foreach ($voice in $selectedVoices) {
        Write-Info "    - $voice"
    }
}

function Install-Kokoro([string]$Root) {
    $kokoroRoot = Join-Path $Root 'kokoro'
    $venvDir = Join-Path $kokoroRoot 'venv'
    $modelsDir = Join-Path $kokoroRoot 'modelos'

    Write-Info "== Kokoro $KokoroVersion (vozes femininas/masculinas em 7 idiomas) =="
    $venvPython = Ensure-Venv $venvDir
    Write-Info "  instalando kokoro-onnx==$KokoroVersion (ambiente isolado)"
    Install-Pip $venvPython "kokoro-onnx==$KokoroVersion" @("kokoro-onnx==$KokoroVersion")

    Write-Info '  baixando modelos (cerca de 354 MB no total)'
    Get-RemoteFile -Url "$KokoroBaseUrl/kokoro-v1.0.onnx" -Dest (Join-Path $modelsDir 'kokoro-v1.0.onnx') -Expected 325505369 -Label 'kokoro-v1.0.onnx'
    Get-RemoteFile -Url "$KokoroBaseUrl/voices-v1.0.bin" -Dest (Join-Path $modelsDir 'voices-v1.0.bin') -Expected 28214398 -Label 'voices-v1.0.bin'

    Write-Info '  verificando a importação do Kokoro'
    & $venvPython -c "import kokoro_onnx, numpy; print('kokoro_onnx e numpy importados com sucesso')"
    if ($LASTEXITCODE -ne 0) {
        throw 'o pacote kokoro-onnx foi instalado, mas não pôde ser importado.'
    }
    Write-Info "  modelos Kokoro instalados em $modelsDir"
}

function Remove-Engines([string]$Root, [string]$Target) {
    $target = $Target.ToLowerInvariant()
    switch ($target) {
        'piper' {
            $path = Join-Path $Root 'piper'
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
            Write-Info "Vozes Piper removidas de $path"
        }
        'kokoro' {
            $path = Join-Path $Root 'kokoro'
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
            Write-Info "Vozes Kokoro removidas de $path"
        }
        'tudo' {
            foreach ($engine in @('piper', 'kokoro')) {
                $path = Join-Path $Root $engine
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
            }
            if ((Test-Path -LiteralPath $Root) -and -not (Get-ChildItem -LiteralPath $Root -Force)) {
                Remove-Item -LiteralPath $Root -Force -ErrorAction SilentlyContinue
            }
            Write-Info "Vozes neurais removidas de $Root"
        }
        '' {
            foreach ($engine in @('piper', 'kokoro')) {
                $path = Join-Path $Root $engine
                if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
            }
            if ((Test-Path -LiteralPath $Root) -and -not (Get-ChildItem -LiteralPath $Root -Force)) {
                Remove-Item -LiteralPath $Root -Force -ErrorAction SilentlyContinue
            }
            Write-Info "Vozes neurais removidas de $Root"
        }
        default {
            throw 'uso: .\instalar-voz-neural.ps1 remover [piper|kokoro|tudo]'
        }
    }
    Write-Info 'O aplicativo volta a usar as vozes SAPI do Windows automaticamente.'
}

try {
    $action = $Acao.ToLowerInvariant()
    $root = Get-VozesRoot

    if ($action -eq 'ajuda' -or $action -eq 'help' -or $action -eq '-h' -or $action -eq '--help') {
        Get-Help $PSCommandPath -Detailed
        exit 0
    }

    if ($action -eq 'remover' -or $action -eq 'desinstalar') {
        Remove-Engines -Root $root -Target $Alvo
        exit 0
    }

    if ($action -eq 'piper') {
        Install-Piper -Root $root -LangsCsv $Lang -CustomVoices $Vozes
    }
    elseif ($action -eq 'kokoro') {
        Install-Kokoro -Root $root
    }
    elseif ($action -eq 'tudo' -or $action -eq 'todos' -or $action -eq 'all') {
        Install-Piper -Root $root -LangsCsv $Lang -CustomVoices $Vozes
        Install-Kokoro -Root $root
    }
    else {
        throw "ação desconhecida: '$Acao'. Use kokoro, piper, tudo, remover ou ajuda."
    }

    Write-Info ''
    Write-Info "Vozes neurais instaladas em $root"
    Write-Info 'Abra o Leitor EPUB e escolha a voz em Configurações > Voz.'
}
catch {
    Write-Host "Erro: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
