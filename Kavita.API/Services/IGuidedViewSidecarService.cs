using System.Threading;
using System.Threading.Tasks;
using Kavita.Models.Entities;
using Kavita.Models.Metadata.GuidedView;

namespace Kavita.API.Services;

public interface IGuidedViewSidecarService
{
    string GetSidecarPath(string archivePath);
    Task<GuidedViewParseResult> ReadSidecarAsync(MangaFile file, CancellationToken ct = default);
    Task<string?> WriteSidecarAsync(MangaFile file, byte[] manifestBytes, CancellationToken ct = default);
    Task<string?> DeleteSidecarAsync(MangaFile file, CancellationToken ct = default);
}
