using Microsoft.AspNetCore.Mvc;

namespace PaGetto.Web.Extensions;

public static class CranUrlHelperExtensions
{
    /// <summary>
    /// The absolute URL of the CRAN repository of the current feed, which clients pass to
    /// <c>install.packages</c> as <c>repos</c>: <c>https://host/feeds/{slug}/cran</c>.
    /// </summary>
    public static string CranRepository(this IUrlHelper url)
    {
        var request = url.ActionContext.HttpContext.Request;
        return $"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}/cran";
    }
}
