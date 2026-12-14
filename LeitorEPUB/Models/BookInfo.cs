using System.Collections.Generic;

namespace LeitorEPUB.Models;

public class Chapter
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string FilePath { get; set; } = "";
    public bool IsNote { get; set; }
    public int SpineIndex { get; set; }
    public List<ParagraphInfo> Paragraphs { get; set; } = new();
    public List<string> EndNotes { get; set; } = new();
    public int GlobalStart { get; set; }
    public int GlobalEnd { get; set; }
}

/// <summary>
/// Um parágrafo pronto para leitura e para a tela. Os links guardam a
/// posição exata no texto para que a nota possa ser lida no ponto certo,
/// sem interromper a frase.
/// </summary>
public class ParagraphInfo
{
    public string Text { get; set; } = "";
    public List<string> Anchors { get; set; } = new();
    public List<TextLink> Links { get; set; } = new();
}

public class TextLink
{
    public int Start { get; set; }
    public int Length { get; set; }
    public string Text { get; set; } = "";
    public string Href { get; set; } = "";
    public string TargetFile { get; set; } = "";
    public string TargetAnchor { get; set; } = "";
    public bool IsExternal { get; set; }
    public bool IsNote { get; set; }
    public bool IsNoteref { get; set; }
    public string? NoteText { get; set; }
    public int TargetGlobalIndex { get; set; } = -1;
    public int End => Start + Length;
}

/// <summary>
/// Trecho de fala. Uma nota entra como um trecho próprio, entre o texto
/// anterior e o posterior, para que a voz retome exatamente de onde parou.
/// <see cref="SourceStart"/> liga o trecho ao parágrafo na tela, para o
/// destaque acompanhar a palavra falada. Notas e trechos sem posição usam -1.
/// </summary>
public class SpeechSegment
{
    public string Text { get; set; } = "";
    public bool IsNote { get; set; }
    public int SourceStart { get; set; } = -1;
    public int SourceLength { get; set; }
}
