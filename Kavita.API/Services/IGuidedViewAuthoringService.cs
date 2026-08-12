using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kavita.Models.DTOs.Reader;

namespace Kavita.API.Services;

public interface IGuidedViewAuthoringService
{
    Task<GuidedViewAuthoringResult> SaveChapterOverridesAsync(GuidedViewSaveDto request, CancellationToken ct = default);
    Task<GuidedViewAuthoringResult> DeleteChapterOverridesAsync(int chapterId, CancellationToken ct = default);
    Task<GuidedViewAuthoringResult> ImportFileOverrideAsync(int mangaFileId, Stream fileStream, long fileLength, CancellationToken ct = default);
    Task<GuidedViewAuthoringResult> ExportFileOverrideAsync(int mangaFileId, CancellationToken ct = default);
}
