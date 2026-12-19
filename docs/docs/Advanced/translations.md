# Translating the web UI

The [web UI](../web-ui.md) is in English, with a Turkish translation. A user picks the language in the language menu (the globe button in the top bar and on the sign-in page), which is remembered in the `PaGetto.Language` cookie for a year. Without a choice the UI follows the browser's `Accept-Language`, and falls back to English for a language it has no translation of.

Only the text is translated. Dates and numbers look the same in every language (`2026-09-05`, `1.2k`, `2.43 MB`), and package names, commands and configuration snippets stay as they are.

## How it works

The text of the pages, their page models and their scripts is looked up in the `UiText` resources of `src/PaGetto.Web/Localization`. The key of a text is its English wording, so English needs no resource file, and a text without a translation shows in English.

| Where | How the text is written |
|---|---|
| Razor pages (`.cshtml`) | `@T["Sign in"]`, with values `@T["Sign in with {0}", name]`. A sentence with inline markup keeps it in the key: `@T["Run <code>{0}</code> first.", command]`. Where C# needs a string: `T.GetString("Feeds").Value` |
| Page models (`.cshtml.cs`) | `_text["Feed not found."]` from an injected `IStringLocalizer<UiText>` |
| Validation attributes | `[Required(ErrorMessage = "Username is required.")]` and `[Display(Name = "Username")]` are translated as they are |
| Scripts (`wwwroot/js`) | `pagetto.t('Copied')`, with values `pagetto.t('Uploaded {0}.', name)`. The layout publishes these texts in `window.pagettoText`, so a new one is also added there |

A key is always one string literal: the tests find the texts in the source by these patterns.

## Add a language

1. Add the language to `UiLanguages.All` in `src/PaGetto.Web/Localization/UiLanguages.cs`, with its culture name and its name in the language itself, e.g. `new("de", "Deutsch")`.
2. Copy `UiText.tr.resx` to `UiText.{culture}.resx` (e.g. `UiText.de.resx`) in the same folder, and replace each `<value>` with the translation of its `name`, the English text.
3. Run the tests: `dotnet test tests/PaGetto.Web.Tests --filter UiTextFacts`.

## Rules for translations

- Keep every placeholder (`{0}`, `{1}`, ...) and every HTML tag of the English text, with the same attributes. The values are inserted where the placeholders are, in any order.
- Don't translate product and tool names (NuGet, npm, Docker, ...), file names, commands, or anything inside `<code>` that a user would type or paste.
- Use the same word for the same thing throughout, e.g. for *feed*, *package* and *token*.

## Tests

`UiTextFacts` in `tests/PaGetto.Web.Tests` checks every translation against the source:

- every text the source uses has a translation (`TranslatesEveryText`),
- every translation is still used, so a changed English text doesn't leave its old translation behind (`TranslatesOnlyUsedTexts`),
- each translation keeps the placeholders and tags of its English text (`KeepsPlaceholdersAndMarkup`),
- every text a script uses is published by the layout (`GivesTheScriptsTheirText`).

So when you add or change English text, add or change its translations too. To see a page in another language, pick it in the language menu, or send `Accept-Language` from your browser.
