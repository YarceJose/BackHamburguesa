using Application.Abstractions;
using Microsoft.AspNetCore.Mvc;

namespace Api.Security;

/// <summary>
/// Serves user-uploaded files with headers that stop browsers from treating them as active content.
/// Uploads are validated by signature, but a defense-in-depth response is still cheap.
/// </summary>
public static class SecureFiles
{
    public static IActionResult Inline(ControllerBase controller, StoredFile file, bool cacheable)
    {
        var headers = controller.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Content-Security-Policy"] = "default-src 'none'; sandbox";
        headers["X-Frame-Options"] = "SAMEORIGIN";
        if (!cacheable) headers.CacheControl = "no-store";
        return controller.File(file.Content, file.ContentType);
    }
}
