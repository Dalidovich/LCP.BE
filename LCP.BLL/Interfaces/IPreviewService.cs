using LCP.BLL.DTOs;

namespace LCP.BLL.Interfaces;

public interface IPreviewService
{
    Task<MediaIdentity?> GetIdentityAsync(string videoId, PreviewResolution resolution);
    Task<PreviewResult?> GetPreviewAsync(string videoId, PreviewResolution resolution, CancellationToken cancellationToken = default);
    void InvalidateCache(string videoId);
    void ClearAllCache();
}
