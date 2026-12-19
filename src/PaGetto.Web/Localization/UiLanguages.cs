using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Localization;

namespace PaGetto.Web.Localization;

/// <summary>
/// The languages of the web UI. The language comes from the cookie the language menu sets, then
/// from the browser's <c>Accept-Language</c>, and is English otherwise.
/// </summary>
public static class UiLanguages
{
    public const string CookieName = "PaGetto.Language";

    public static readonly UiLanguage Default = new("en", "English");

    /// <summary>
    /// Every language of the UI. A new translation adds its <c>UiText.{name}.resx</c> and a line here.
    /// </summary>
    public static readonly IReadOnlyList<UiLanguage> All =
    [
        Default,
        new("tr", "Türkçe"),
    ];

    public static UiLanguage Find(string name)
    {
        return All.FirstOrDefault(language => string.Equals(language.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public static void Configure(RequestLocalizationOptions options)
    {
        // Only the text follows the language. Dates and numbers keep the culture of the server, which
        // the pages don't depend on anyway: a cookie or header can't select another one.
        var culture = CultureInfo.CurrentCulture;
        options.DefaultRequestCulture = new RequestCulture(culture, new CultureInfo(Default.Name));
        options.SupportedCultures = [culture];
        options.SupportedUICultures = All.Select(language => new CultureInfo(language.Name)).ToList();
        options.RequestCultureProviders =
        [
            new CookieRequestCultureProvider { CookieName = CookieName },
            new AcceptLanguageHeaderRequestCultureProvider(),
        ];
    }
}
