namespace PaGetto.Web.Localization;

/// <summary>
/// A language the web UI is translated into.
/// </summary>
/// <param name="Name">The culture name, e.g. <c>tr</c>.</param>
/// <param name="NativeName">The name of the language in itself, e.g. <c>Türkçe</c>.</param>
public record UiLanguage(string Name, string NativeName);
