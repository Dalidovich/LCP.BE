using LCP.BLL.DTOs;
using LCP.BLL.Interfaces;
using LCP.DAL.Configuration;
using LCP.Domain.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LCP.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public class VideosController : ControllerBase
{
    private readonly IVideoService _videoService;
    private readonly IThumbnailService _thumbnailService;
    private readonly IPreviewService _previewService;
    private readonly IMediaWarmupService _warmupService;
    private readonly ITagService _tagService;
    private readonly IProductionInfoService _productionInfoService;
    private readonly LibrarySettings _settings;
    private const string CacheControlValue = "private, max-age=0, must-revalidate";
    private const long HardUploadLimitBytes = 200L * 1024 * 1024 * 1024;

    public VideosController(
        IVideoService videoService,
        IThumbnailService thumbnailService,
        IPreviewService previewService,
        IMediaWarmupService warmupService,
        ITagService tagService,
        IProductionInfoService productionInfoService,
        IOptions<LibrarySettings> settings)
    {
        _settings = settings.Value;
        _videoService = videoService;
        _thumbnailService = thumbnailService;
        _previewService = previewService;
        _warmupService = warmupService;
        _tagService = tagService;
        _productionInfoService = productionInfoService;
    }

    [HttpGet]
    public async Task<ActionResult<List<VideoDto>>> GetAll([FromQuery] string? search = null)
    {
        return await _videoService.GetAllAsync(search);
    }

    [HttpGet("paged")]
    public async Task<ActionResult<PagedResult<VideoDto>>> GetPaged(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] List<string>? tags = null,
        [FromQuery] List<string>? productionInfo = null,
        [FromQuery] string? search = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;

        var unknownFilters = new List<string>();
        if (tags is { Count: > 0 })
            unknownFilters.AddRange(await _tagService.GetUnknownAsync(tags));
        if (productionInfo is { Count: > 0 })
            unknownFilters.AddRange(await _productionInfoService.GetUnknownAsync(productionInfo));

        if (unknownFilters.Count > 0)
            return BadRequest(new { error = "Unknown filter values", unknown = unknownFilters });

        var result = await _videoService.GetPagedAsync(page, pageSize, tags, productionInfo, search);
        _warmupService.QueueWarm(result.Items.Select(v => v.Id).ToList(), HttpContext.RequestAborted);
        return result;
    }

    [HttpGet("random")]
    public async Task<ActionResult<VideoDto>> GetRandom()
    {
        var video = await _videoService.GetRandomAsync();
        if (video is null) return NotFound();
        return video;
    }

    [HttpPost("new")]
    [RequestSizeLimit(HardUploadLimitBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = HardUploadLimitBytes)]
    public async Task<ActionResult<VideoDto>> Add(IFormFile file)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "No file provided" });

        if (file.Length > _settings.MaxUploadBytes)
            return BadRequest(new { error = "File exceeds the maximum allowed size" });

        var ext = Path.GetExtension(file.FileName);
        if (!VideoFileExtensions.Supported.Contains(ext))
            return BadRequest(new { error = "Unsupported file type" });

        await using var stream = file.OpenReadStream();
        var video = await _videoService.AddVideoFileAsync(file.FileName, stream);
        if (video is null) return BadRequest(new { error = "Failed to add video" });
        return CreatedAtAction(nameof(GetById), new { id = video.Id }, video);
    }

    [HttpGet("{id}")]
    public async Task<ActionResult<VideoDto>> GetById(string id)
    {
        var video = await _videoService.GetByIdAsync(id);
        if (video is null) return NotFound();
        return video;
    }

    [HttpPatch("{id}")]
    public async Task<ActionResult<VideoDto>> Update(string id, UpdateVideoRequest request)
    {
        if (request.Tags is { Count: > 0 } && !await _tagService.ExistsAllAsync(request.Tags))
            return BadRequest("One or more tags do not exist in the master list.");

        if (request.ProductionInfo is { Count: > 0 } && !await _productionInfoService.ExistsAllAsync(request.ProductionInfo))
            return BadRequest("One or more studios do not exist in the master list.");

        var video = await _videoService.UpdateAsync(id, request);
        if (video is null) return NotFound();
        return video;
    }

    [HttpPost("{id}/regenerate-slices")]
    public async Task<ActionResult> RegenerateSlices(string id)
    {
        var video = await _videoService.RegenerateSlicesAsync(id);
        if (video is null) return NotFound();
        return NoContent();
    }

    [HttpGet("{id}/similar")]
    public async Task<ActionResult<PagedResult<VideoDto>>> GetSimilar(
        string id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;

        var result = await _videoService.GetSimilarAsync(id, page, pageSize);
        return result;
    }

    [HttpGet("{id}/stream")]
    public async Task<IActionResult> Stream(string id)
    {
        var filePath = await _videoService.ResolveFilePathAsync(id);
        if (filePath is null) return NotFound();

        var fileInfo = new FileInfo(filePath);
        var contentType = GetContentType(fileInfo.Extension);

        return PhysicalFile(filePath, contentType, enableRangeProcessing: true);
    }

    [HttpGet("{id}/preview")]
    public async Task<IActionResult> Preview(string id, [FromQuery] PreviewResolution resolution = PreviewResolution.Preview144)
    {
        var identity = await _previewService.GetIdentityAsync(id, resolution);
        if (identity is null) return NotFound();

        if (IsNotModified(ApplyValidators(identity)))
            return StatusCode(StatusCodes.Status304NotModified);

        var result = await _previewService.GetPreviewAsync(id, resolution, HttpContext.RequestAborted);
        if (result is null) return NotFound();

        ApplyValidators(new MediaIdentity(result.Version, result.LastModified));
        Response.Headers.AcceptRanges = "bytes";

        return File(result.Data, "video/mp4", enableRangeProcessing: true);
    }

    [HttpGet("{id}/thumbnail")]
    public async Task<IActionResult> Thumbnail(string id, [FromQuery] double? t = null, [FromQuery] bool noCache = false)
    {
        if (noCache)
            _thumbnailService.InvalidateCache(id);

        var identity = await _thumbnailService.GetIdentityAsync(id, t);
        if (identity is null) return NotFound();

        if (!noCache && IsNotModified(ApplyValidators(identity)))
            return StatusCode(StatusCodes.Status304NotModified);

        var result = await _thumbnailService.GetThumbnailAsync(id, t, HttpContext.RequestAborted);
        if (result is null) return NotFound();

        ApplyValidators(new MediaIdentity(result.Version, result.LastModified));

        return File(result.Data, "image/jpeg");
    }

    private string ApplyValidators(MediaIdentity identity)
    {
        var etag = $"\"{identity.Version}\"";

        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = CacheControlValue;
        Response.Headers.LastModified = identity.LastModified.ToString("R");

        return etag;
    }

    private bool IsNotModified(string etag)
    {
        var ifNoneMatch = Request.Headers.IfNoneMatch;
        if (ifNoneMatch.Count == 0) return false;

        foreach (var header in ifNoneMatch)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;

            foreach (var candidate in header.Split(','))
            {
                var value = candidate.Trim();
                if (value == "*") return true;

                if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
                    value = value[2..].Trim();

                if (string.Equals(value, etag, StringComparison.Ordinal))
                    return true;
            }
        }

        return false;
    }

    private static string GetContentType(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".mp4" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".avi" => "video/x-msvideo",
            ".mov" => "video/quicktime",
            ".wmv" => "video/x-ms-wmv",
            ".flv" => "video/x-flv",
            ".webm" => "video/webm",
            ".m4v" => "video/mp4",
            ".ts" => "video/mp2t",
            _ => "application/octet-stream"
        };
    }
}
