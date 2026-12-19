using System;
using System.Collections.Generic;
using PaGetto.Core.Entities;
using PaGetto.Web.Localization;
using Microsoft.AspNetCore.Mvc.Localization;

namespace PaGetto.Web.Helper;

/// <summary>
/// What the web UI says a personal access token may do.
/// </summary>
public static class TokenAccessText
{
    /// <summary>
    /// E.g. "Read only", "Read and publish" or "Read, publish and delete", followed by the feed
    /// the token is limited to.
    /// </summary>
    /// <param name="token">The token.</param>
    /// <param name="feedNames">The names of the feeds by id.</param>
    /// <param name="text">The text of the UI.</param>
    public static string Describe(PersonalAccessToken token, IReadOnlyDictionary<Guid, string> feedNames, IHtmlLocalizer<UiText> text)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(feedNames);
        ArgumentNullException.ThrowIfNull(text);

        var access = (token.CanPush, token.CanDelete) switch
        {
            (true, true) => text.GetString("Read, publish and delete").Value,
            (true, false) => text.GetString("Read and publish").Value,
            (false, true) => text.GetString("Read and delete").Value,
            _ => text.GetString("Read only").Value,
        };

        if (token.FeedId is not { } feedId)
        {
            return text.GetString("{0} · all feeds", access).Value;
        }

        return feedNames.TryGetValue(feedId, out var name)
            ? $"{access} · {name}"
            : text.GetString("{0} · a deleted feed", access).Value;
    }
}
