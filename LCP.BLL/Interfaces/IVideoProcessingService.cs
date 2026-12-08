using LCP.BLL.DTOs;
using LCP.Domain.Entities;

namespace LCP.BLL.Interfaces;

public interface IVideoProcessingService
{
    double ProbeDuration(string videoPath);
    byte[]? ExtractFrame(string videoPath, double timecode, CancellationToken cancellationToken = default);
    byte[]? GeneratePreview(string videoPath, PreviewResolution resolution, List<PreviewSlice> slices, CancellationToken cancellationToken = default);
    byte[]? GenerateCompilation(IReadOnlyList<CompilationClip> clips, int width, int height);
}
