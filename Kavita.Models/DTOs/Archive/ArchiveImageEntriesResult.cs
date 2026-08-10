using System.Collections.Generic;

namespace Kavita.Models.DTOs.Archive;

public class ArchiveImageEntriesResult
{
    public List<string> Entries { get; set; } = [];
    public string? Error { get; set; }
}
