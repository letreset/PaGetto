using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using PaGetto.Tests.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;
using Xunit.Abstractions;

namespace PaGetto.Tests;

/// <summary>
/// The language of the web UI: from the language cookie, then the browser's Accept-Language.
/// </summary>
public class WebUiLanguageTests : IDisposable
{
    private readonly PaGettoApplication _app;
    private readonly HttpClient _client;

    public WebUiLanguageTests(ITestOutputHelper output)
    {
        _app = new PaGettoApplication(output, null, dict => dict["Authentication:Mode"] = "Local");
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
        });
    }

    [Fact]
    public async Task ShowsEnglishByDefault()
    {
        var page = await GetLoginPageAsync(acceptLanguage: null);

        Assert.Contains("<html lang=\"en\">", page);
        Assert.Contains("Sign in to PaGetto", page);
    }

    [Theory]
    [InlineData("tr")]
    [InlineData("tr-TR,tr;q=0.9,en;q=0.8")]
    public async Task FollowsTheBrowserLanguage(string acceptLanguage)
    {
        var page = await GetLoginPageAsync(acceptLanguage);

        Assert.Contains("<html lang=\"tr\">", page);
        Assert.Contains("oturum açın", page);
        Assert.DoesNotContain("Sign in to PaGetto", page);
    }

    [Fact]
    public async Task ShowsEnglishForALanguageWithoutTranslation()
    {
        var page = await GetLoginPageAsync("de-DE");

        Assert.Contains("Sign in to PaGetto", page);
    }

    [Fact]
    public async Task TranslatesValidationMessages()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = AntiforgeryToken(await GetLoginPageAsync("tr")),
            }),
        };
        request.Headers.Add("Accept-Language", "tr");

        using var response = await _client.SendAsync(request);
        var page = await response.Content.ReadAsStringAsync();

        Assert.Contains("Kullanıcı adı gerekli.", page);
    }

    [Fact]
    public async Task RemembersTheChosenLanguage()
    {
        using var response = await ChooseLanguageAsync("tr", "/Login?ReturnUrl=%2F");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Login?ReturnUrl=%2F", response.Headers.Location?.OriginalString);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("PaGetto.Language=", StringComparison.Ordinal) && cookie.Contains("path=/", StringComparison.Ordinal));

        // The cookie wins over the browser's language.
        var page = await GetLoginPageAsync("en-US");
        Assert.Contains("<html lang=\"tr\">", page);
    }

    [Fact]
    public async Task IgnoresAnUnknownLanguage()
    {
        using var response = await ChooseLanguageAsync("xx", "/Login");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie") && string.Join(";", response.Headers.GetValues("Set-Cookie")).Contains("PaGetto.Language", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReturnsOnlyToLocalPages()
    {
        using var response = await ChooseLanguageAsync("tr", "https://example.com/");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location?.OriginalString);
    }

    public void Dispose()
    {
        _client.Dispose();
        _app.Dispose();
    }

    private async Task<string> GetLoginPageAsync(string acceptLanguage)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/Login");
        if (acceptLanguage != null)
        {
            request.Headers.Add("Accept-Language", acceptLanguage);
        }

        using var response = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> ChooseLanguageAsync(string language, string returnUrl)
    {
        var token = AntiforgeryToken(await GetLoginPageAsync(null));

        return await _client.PostAsync("/Language", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["language"] = language,
            ["returnUrl"] = returnUrl,
            ["__RequestVerificationToken"] = token,
        }));
    }

    private static string AntiforgeryToken(string page)
    {
        return Regex.Match(page, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
    }
}
