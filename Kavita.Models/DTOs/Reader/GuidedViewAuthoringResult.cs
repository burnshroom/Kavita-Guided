using System.Collections.Generic;
using Kavita.Models.Metadata.GuidedView;

namespace Kavita.Models.DTOs.Reader;

public class GuidedViewAuthoringResult
{
    public GuidedViewAuthoringStatus Status { get; set; }
    public string? ErrorCode { get; set; }
    public string? SafeMessage { get; set; }
    public GuidedViewExportDto? ExportPayload { get; set; }
    public List<string> Warnings { get; set; } = [];

    public static GuidedViewAuthoringResult Success() => new() { Status = GuidedViewAuthoringStatus.Success };
    public static GuidedViewAuthoringResult Success(GuidedViewExportDto payload) => new() { Status = GuidedViewAuthoringStatus.Success, ExportPayload = payload };
    public static GuidedViewAuthoringResult Success(IEnumerable<string> warnings) => new() { Status = GuidedViewAuthoringStatus.Success, Warnings = [.. warnings] };
    public static GuidedViewAuthoringResult NotFound(string code, string message) => new() { Status = GuidedViewAuthoringStatus.NotFound, ErrorCode = code, SafeMessage = message };
    public static GuidedViewAuthoringResult Invalid(string code, string message) => new() { Status = GuidedViewAuthoringStatus.Invalid, ErrorCode = code, SafeMessage = message };
    public static GuidedViewAuthoringResult TooLarge(string code, string message) => new() { Status = GuidedViewAuthoringStatus.TooLarge, ErrorCode = code, SafeMessage = message };
    public static GuidedViewAuthoringResult Conflict(string code, string message) => new() { Status = GuidedViewAuthoringStatus.Conflict, ErrorCode = code, SafeMessage = message };
    public static GuidedViewAuthoringResult PersistenceFailure(string code, string message) => new() { Status = GuidedViewAuthoringStatus.PersistenceFailure, ErrorCode = code, SafeMessage = message };
}

public class GuidedViewOperationDto
{
    public List<string> Warnings { get; set; } = [];
}

public class GuidedViewExportDto
{
    public byte[] FileBytes { get; set; } = null!;
    public string ContentType { get; set; } = null!;
    public string FileName { get; set; } = null!;
}

public class GuidedViewErrorResponse
{
    public string Code { get; set; } = null!;
    public string Message { get; set; } = null!;
}
