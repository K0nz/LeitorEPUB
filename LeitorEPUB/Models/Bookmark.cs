using System;

namespace LeitorEPUB.Models;

public class Bookmark
{
    public int GlobalIndex { get; set; }
    public string ChapterTitle { get; set; } = string.Empty;
    public string Preview { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}
