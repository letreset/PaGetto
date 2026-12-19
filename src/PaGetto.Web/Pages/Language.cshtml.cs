using System;
using PaGetto.Web.Localization;
using PaGetto.Web.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace PaGetto.Web.Pages;

/// <summary>
/// Remembers the language chosen in the language menu in a cookie, then returns to the page.
/// </summary>
public class LanguageModel : PageModel
{
    public IActionResult OnGet()
    {
        return NotFound();
    }

    public IActionResult OnPost(string language, string returnUrl)
    {
        if (UiLanguages.Find(language) is { } found)
        {
            Response.Cookies.Append(
                UiLanguages.CookieName,
                CookieRequestCultureProvider.MakeCookieValue(new RequestCulture(found.Name)),
                new CookieOptions
                {
                    // The root, not the feed in the PathBase, so the language is the same on every feed.
                    Path = "/",
                    Expires = DateTimeOffset.UtcNow.AddYears(1),
                    HttpOnly = true,
                    Secure = Request.IsHttps,
                    IsEssential = true,
                    SameSite = SameSiteMode.Lax,
                });
        }

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
        {
            return LocalRedirect(returnUrl);
        }

        return LocalRedirect(FeedResolutionMiddleware.GetRootPathBase(HttpContext) + "/");
    }
}
