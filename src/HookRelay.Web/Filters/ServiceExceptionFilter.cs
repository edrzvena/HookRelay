using HookRelay.Core.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace HookRelay.Web.Filters;

/// <summary>
/// NotFoundException becomes the 404 page; any other BusinessException becomes a flash error and a redirect back
/// (actions that want to show the message inline catch it themselves).
/// </summary>
public sealed class ServiceExceptionFilter(ITempDataDictionaryFactory tempDataFactory) : IExceptionFilter
{
    public const string ErrorKey = "Error";

    public void OnException(ExceptionContext context)
    {
        switch (context.Exception)
        {
            case NotFoundException:
                context.Result = new ViewResult
                {
                    ViewName = "NotFound",
                    StatusCode = StatusCodes.Status404NotFound,
                    ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), context.ModelState),
                    TempData = tempDataFactory.GetTempData(context.HttpContext)
                };
                context.ExceptionHandled = true;
                break;
            case BusinessException ex:
                tempDataFactory.GetTempData(context.HttpContext)[ErrorKey] = ex.Message;
                context.Result = new LocalRedirectResult(BackTarget(context.HttpContext.Request));
                context.ExceptionHandled = true;
                break;
        }
    }

    /// <summary>The referring page when it is on this host, otherwise the dashboard home.</summary>
    private static string BackTarget(HttpRequest request)
    {
        if (Uri.TryCreate(request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
            && string.Equals(referer.Authority, request.Host.ToString(), StringComparison.OrdinalIgnoreCase))
            return referer.PathAndQuery;
        return "/";
    }
}
