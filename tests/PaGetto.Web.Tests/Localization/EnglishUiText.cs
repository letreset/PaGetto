using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PaGetto.Web.Localization;
using Microsoft.Extensions.Localization;

namespace PaGetto.Web.Tests.Localization;

/// <summary>
/// The UI text in English, whatever the culture of the machine running the tests: the key,
/// formatted with the arguments.
/// </summary>
public class EnglishUiText : IStringLocalizer<UiText>
{
    public LocalizedString this[string name] => new(name, name);

    public LocalizedString this[string name, params object[] arguments] =>
        new(name, string.Format(CultureInfo.InvariantCulture, name, arguments));

    public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
    {
        return Enumerable.Empty<LocalizedString>();
    }
}
