using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MyBlog.Services;

namespace MyBlog.Controllers;

// Runs before antiforgery reads the form. Count the encoded body, including extra
// fields, for both length-delimited and chunked requests.
public sealed class OllamaChatBodyLimitFilter(OllamaChatServiceSettings settings) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (!settings.IsUsable) { context.Result = new NotFoundResult(); return; }
        if (http.User.Identity?.IsAuthenticated != true) { context.Result = new UnauthorizedResult(); return; }
        if (!http.User.IsInRole("Admin")) { context.Result = new StatusCodeResult(403); return; }

        var request = http.Request;
        if (request.ContentLength > settings.MaxRequestBodyBytes)
        {
            context.Result = new StatusCodeResult(413);
            return;
        }

        request.EnableBuffering();
        var buffer = new byte[4096];
        long length = 0;
        int read;
        while ((read = await request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            length += read;
            if (length > settings.MaxRequestBodyBytes)
            {
                context.Result = new StatusCodeResult(413);
                return;
            }
        }
        request.Body.Position = 0;
    }
}
