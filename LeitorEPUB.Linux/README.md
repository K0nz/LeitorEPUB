# Leitor EPUB para Linux

Versão para Linux do Leitor EPUB, feita em Avalonia 11 sobre .NET 10. Reaproveita
o núcleo da versão Windows (modelos, leitura de EPUB, MOBI/AZW3 sem DRM, HTML e
Markdown, busca, progresso, marcadores, notas, coordenação da leitura em voz alta
e preferências) e troca apenas a interface e a integração com o sistema
operacional.

A versão Windows (WPF) continua intacta em `../LeitorEPUB`.

## Recursos

- Abre EPUB 2 e EPUB 3, MOBI (MOBI 6/PalmDOC) e AZW3 (KF8) sem DRM, HTML
  (`.html`, `.htm`, `.xhtml`, `.xht`) e Markdown (`.md`, `.markdown`), com
  capítulos, parágrafos, notas, links e índice. Livros MOBI/AZW3 protegidos por
  DRM são recusados com uma mensagem específica.
- Leitura em voz alta com destaque da frase e rolagem automática.
- Vozes neurais opcionais **Piper** e **Kokoro** (mais naturais), com escolha de
  voz por livro. Se elas não estiverem instaladas, usa `speech-dispatcher`
  (SSIP) e, como alternativa, `espeak-ng` pela linha de comando.
- Velocidade, voz por livro, pausa entre parágrafos, temporizador para pausar,
  tipografia com prévia e temas claro, escuro e do sistema.
- Busca no livro, marcadores, progresso salvo por livro e retomada da posição.
- 12 idiomas de interface, incluindo português, com textos específicos do Linux.
- Arrastar e soltar `.epub`, `.mobi`, `.azw3`, `.azw`, `.prc`, `.html`, `.htm`,
  `.xhtml`, `.xht`, `.md` e `.markdown`, abrir por linha de comando e instância
  única: um segundo lançamento com um arquivo entrega o caminho à janela já
  aberta.
- Associação com arquivos de livro `.epub`, `.mobi`, `.azw3`, `.azw`, `.prc`,
  `.md` e `.markdown` por entrada `.desktop` e `xdg-mime`, instalada no perfil
  do usuário, sem administrador. HTML (`.html`, `.htm`, `.xhtml`, `.xht`) e
  `.txt` não são associados e mantêm o aplicativo padrão do sistema; HTML
  continua abrindo pelo menu, por arrastar e soltar e pela linha de comando.

Preferências, progresso e marcadores ficam em `~/.local/share/LeitorEPUB`,
separados dos dados da versão Windows.

## Requisitos

- Linux x64 com sessão gráfica (X11 ou Wayland via XWayland/X11).
- Para compilar: .NET SDK 10.
- Para leitura em voz alta com vozes neurais (recomendado): Python 3.10+,
  `python3-venv` e `curl` para rodar `instalar-voz-neural.sh`, além de um
  reprodutor de áudio (`paplay`, `pw-play`, `aplay` ou `ffplay`).
- Alternativa sem Python: `speech-dispatcher` e `espeak-ng` (por exemplo,
  `sudo apt install speech-dispatcher espeak-ng`). Sem eles o aplicativo abre e
  permite ler normalmente, mas o áudio fica indisponível.
- Recomendados para a associação: `xdg-utils` e `desktop-file-utils`.

O pacote publicado é autocontido: quem só vai usar o aplicativo não precisa
instalar o .NET.

## Vozes neurais opcionais (Piper e Kokoro)

O aplicativo não baixa modelos sozinho: as vozes ficam em
`~/.local/share/leitor-epub-vozes` (ou em `$LEITOREPUB_VOZES_DIR`), instaladas
no perfil do usuário **sem sudo** pelo script `instalar-voz-neural.sh`.

```bash
./instalar-voz-neural.sh                  # Piper (pt e en) + Kokoro: cerca de 700 MB
./instalar-voz-neural.sh piper            # só Piper, com vozes pt e en
./instalar-voz-neural.sh piper --langs pt,en,es,fr,de,it,ja,zh,ko,ru,ar,hi
./instalar-voz-neural.sh piper --langs todos   # uma voz Piper em cada um dos 12 idiomas
./instalar-voz-neural.sh piper --vozes pt_BR-cadu-medium,pt_BR-jeff-medium
./instalar-voz-neural.sh kokoro           # só Kokoro: modelos de 354 MB
./instalar-voz-neural.sh remover tudo     # desinstala as vozes neurais
```

Cada motor usa um ambiente Python isolado em `leitor-epub-vozes/piper/venv` e
`leitor-epub-vozes/kokoro/venv`, com `piper-tts 1.9.2` ou `kokoro-onnx 0.6.1`.
O script aceita download interrompido e retoma de onde parou.

Qual escolher?

- **Piper**: muito rápido (cerca de 10x mais rápido que o tempo real neste
  computador), ocupa menos memória por voz e tem vozes de qualidade média nos
  12 idiomas do aplicativo. As vozes brasileiras atuais (Cadu, Faber, Jeff) são
  masculinas.
- **Kokoro**: costuma soar mais natural e tem vozes femininas e masculinas,
  incluindo **Dora** em pt-BR. Cobre 7 idiomas (pt-BR, en-US, en-GB, es, fr, hi,
  it, ja) e é mais pesado: o modelo tem 325 MB, a primeira frase demora alguns
  segundos para carregar e a síntese fica perto do tempo real. O backend dele
  não sintetiza chinês, por isso as vozes Kokoro de `zh` ficam de fora.

O aplicativo pode usar os dois ao mesmo tempo: se ambos estiverem instalados,
as vozes Kokoro aparecem primeiro na lista (Dora é a padrão em pt-BR) e as
Piper em seguida; em alemão, coreano, russo e chinês ele escolhe
automaticamente uma voz Piper. A troca é feita em **Configurações > Voz** (ou no
ícone de voz), e a escolha fica salva por livro. Se um idioma não tiver voz
neural, ou se as vozes neurais forem removidas, o aplicativo continua usando
`speech-dispatcher`/`espeak-ng`.

Os scripts dos workers Python ficam em `Resources/Neural/` e são copiados na
publicação. Para apontar para outra pasta de modelos ou scripts, use
`LEITOREPUB_VOZES_DIR` e `LEITOREPUB_NEURAL_SCRIPTS`; para escolher um
reprodutor específico, `LEITOREPUB_AUDIO_PLAYER` (por exemplo,
`LEITOREPUB_AUDIO_PLAYER="paplay"`).

## Compilar e testar

```bash
dotnet build LeitorEPUB.Linux/LeitorEPUB.Linux.csproj
dotnet test LeitorEPUB.Linux/tests/LeitorEPUB.Linux.Tests/LeitorEPUB.Linux.Tests.csproj
```

Para rodar sem instalar:

```bash
dotnet run --project LeitorEPUB.Linux/LeitorEPUB.Linux.csproj -- /caminho/do/livro.epub
```

O script `validar-wsl.sh` compila em Release, roda a suíte de testes, publica uma
cópia de validação e confere se as 12 traduções Linux foram parar na saída:

```bash
./LeitorEPUB.Linux/validar-wsl.sh
```

## Gerar o pacote e instalar

```bash
./LeitorEPUB.Linux/publicar.sh            # gera dist/linux-x64/LeitorEPUB (arquivo único)
./dist/linux-x64/instalar.sh              # instala em ~/.local, sem sudo
```

O `instalar.sh` copia o aplicativo para `~/.local/share/leitor-epub`, cria o
comando `leitor-epub` em `~/.local/bin`, instala o ícone e o atalho
`leitor-epub.desktop` e registra o aplicativo como padrão para os tipos MIME de
EPUB, MOBI/AZW3 e Markdown. Os padrões de HTML e `.txt` não são alterados;
HTML continua abrindo pelo menu, por arrastar e soltar e pela linha de comando.
Para remover:

```bash
~/.local/share/leitor-epub/instalar.sh --uninstall
```

As preferências e o progresso de leitura são mantidos na desinstalação.

## Estrutura

```text
LeitorEPUB.Linux/
  App.axaml, App.axaml.cs       recursos visuais, tema e instância única
  Program.cs                    entrada Avalonia
  MainWindow*.cs                janela e partials (livro, leitura, voz, diálogos...)
  Services/TtsService.cs        leitura em voz alta (neural + SSIP + espeak-ng)
  Services/NeuralVoices.cs      catálogo Kokoro/Piper e descoberta das instalações
  Services/NeuralTtsClient.cs   worker Python persistente + reprodução/pausa
  Services/SpeechTextSplitter.cs divisão do texto em frases para vozes neurais
  Services/SsipClient.cs        cliente do protocolo SSIP
  Resources/Neural/             workers Python (piper_worker.py, kokoro_worker.py)
  Helpers/                      atalhos, associação de arquivos, instância única
  Views/                        diálogos Avalonia
  Resources/Languages/          textos específicos do Linux (12 idiomas)
  tests/LeitorEPUB.Linux.Tests/ testes do projeto Linux
  publicar.sh, instalar.sh      empacotamento e instalação
  instalar-voz-neural.sh        instalação opcional das vozes Piper/Kokoro
  validar-wsl.sh                validação completa de build, testes e publicação
```

Os arquivos compartilhados são incluídos por link no `.csproj`, sem cópia: o
núcleo continua tendo uma única fonte em `../LeitorEPUB`, incluindo o leitor de
MOBI/AZW3 (`Services/MobiBookLoader.cs`). O parser de MOBI/AZW3 foi adaptado em
parte do projeto Filee (MIT); veja `../THIRD-PARTY-NOTICES.md`.

## Limitações conhecidas

- Livros MOBI e AZW3 protegidos por DRM não são abertos; o aplicativo mostra
  uma mensagem específica em vez de tratá-los como arquivo corrompido. KFX e
  Topaz também não são suportados, e PDF não faz parte do aplicativo.
- O núcleo compartilhado de EPUB carrega os documentos presentes no spine
  (`ReadingOrder`), como na versão Windows. Notas guardadas em documentos que
  existem apenas no manifesto, fora do spine, não são resolvidas; notas em
  documentos do spine funcionam normalmente.
- A saída de áudio depende do servidor de som da sessão e da configuração do
  `speech-dispatcher`/`espeak-ng`. As vozes neurais precisam de um reprodutor
  (`paplay`, `pw-play`, `aplay` ou `ffplay`) e de Python 3.10+ com `venv`.
- O Kokoro 0.6.1 não sintetiza chinês pelo backend espeak; para `zh` (e para
  `de`, `ko` e `ru`) as vozes disponíveis são as do Piper. A primeira síntese
  de cada motor carrega o modelo (alguns segundos, sobretudo no Kokoro) e a
  velocidade percebida varia conforme a CPU.
- O fluxo gráfico foi validado em WSL com Ubuntu 26.04 e WSLg; outras distros e
  ambientes de janela não foram testados individualmente. A qualidade das
  vozes não foi avaliada por escuta humana; a validação conferiu catálogo,
  síntese real, duração dos WAVs e reprodução.
