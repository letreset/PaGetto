using System;
using Microsoft.AspNetCore.Mvc;

namespace PaGetto.Web.Extensions;

public static class TerraformUrlHelperExtensions
{
    /// <summary>
    /// The absolute URL of the Terraform services of the current feed: <c>https://host/feeds/{slug}/terraform</c>.
    /// </summary>
    public static string TerraformApi(this IUrlHelper url)
    {
        var request = url.ActionContext.HttpContext.Request;
        return $"{request.Scheme}://{request.Host.ToUriComponent()}{request.PathBase.ToUriComponent()}/terraform";
    }

    /// <summary>
    /// The absolute URL of a file of a version, with a download token (see <c>TerraformDownloadTokens</c>).
    /// </summary>
    public static string TerraformFile(this IUrlHelper url, string token, string fileName)
    {
        return $"{url.TerraformApi()}/files/{Uri.EscapeDataString(token)}/{Uri.EscapeDataString(fileName)}";
    }
}
