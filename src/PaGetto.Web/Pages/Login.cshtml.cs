using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Authentication;
using PaGetto.Core.Authentication.Ldap;
using PaGetto.Core.Configuration;
using PaGetto.Core.Entities;
using PaGetto.Web.Localization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace PaGetto.Web.Pages;

public partial class LoginModel : PageModel
{
    private readonly IUserService _userService;
    private readonly ILdapAuthenticationService _ldapAuthentication;
    private readonly IOptionsSnapshot<NugetAuthenticationOptions> _authOptions;
    private readonly IStringLocalizer<UiText> _text;
    private readonly ILogger<LoginModel> _logger;

    public LoginModel(
        IUserService userService,
        ILdapAuthenticationService ldapAuthentication,
        IOptionsSnapshot<NugetAuthenticationOptions> authOptions,
        IStringLocalizer<UiText> text,
        ILogger<LoginModel> logger)
    {
        _userService = userService ?? throw new ArgumentNullException(nameof(userService));
        _ldapAuthentication = ldapAuthentication ?? throw new ArgumentNullException(nameof(ldapAuthentication));
        _authOptions = authOptions ?? throw new ArgumentNullException(nameof(authOptions));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    [BindProperty]
    [Required(ErrorMessage = "Username is required.")]
    [Display(Name = "Username")]
    public string Username { get; set; }

    [BindProperty]
    [Required(ErrorMessage = "Password is required.")]
    [Display(Name = "Password")]
    [DataType(DataType.Password)]
    public string Password { get; set; }

    [BindProperty(SupportsGet = true)]
    public string ReturnUrl { get; set; }

    public string ErrorMessage { get; set; }

    public bool IsSingleSignOnEnabled => _authOptions.Value.SingleSignOnProvider != null;

    public bool IsEntraSignOn => _authOptions.Value.SingleSignOnProvider == AuthProvider.Entra;

    public string SingleSignOnName => _authOptions.Value.SingleSignOnName;

    public bool IsLocalEnabled => _authOptions.Value.IsLocalEnabled;

    public bool IsLdapEnabled => _authOptions.Value.IsLdapEnabled;

    public string LdapName => _authOptions.Value.Ldap?.DisplayName ?? "LDAP";

    [FromQuery(Name = "error")]
    public string ExternalError { get; set; }

    public IActionResult OnGet()
    {
        if (_authOptions.Value.Mode == AuthenticationMode.Legacy)
        {
            return RedirectToPage("/Index");
        }

        if (User.Identity?.IsAuthenticated == true)
        {
            return RedirectToPage("/Index");
        }

        if (!string.IsNullOrEmpty(ExternalError))
        {
            ErrorMessage = ExternalError;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (_authOptions.Value.Mode == AuthenticationMode.Legacy)
        {
            return RedirectToPage("/Index");
        }

        if (!IsLocalEnabled)
        {
            return RedirectToPage("/Index");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var user = await _userService.FindByUsernameAsync(Username, cancellationToken);

        // A username of a local account is only checked locally; other names go to the directory.
        if (IsLdapEnabled && (user == null || user.AuthProvider == AuthProvider.Ldap))
        {
            return await SignInLdapUserAsync(cancellationToken);
        }

        if (user == null || user.AuthProvider != AuthProvider.Local)
        {
            ErrorMessage = _text["Invalid username or password."];
            LogUserNotFound(Username);
            return Page();
        }

        if (!user.IsEnabled)
        {
            ErrorMessage = _text["This account has been disabled."];
            LogUserDisabled(Username);
            return Page();
        }

        if (!user.CanLoginToUI)
        {
            ErrorMessage = _text["This account is not permitted to sign in to the web UI."];
            LogUiLoginNotPermitted(Username);
            return Page();
        }

        if (await _userService.IsLockedOutAsync(user))
        {
            var minutesRemaining = user.LockedUntilUtc.HasValue
                ? (int)Math.Ceiling((user.LockedUntilUtc.Value - DateTime.UtcNow).TotalMinutes)
                : _authOptions.Value.LockoutMinutes;

            ErrorMessage = _text["This account is locked due to too many failed attempts. Try again in {0} minute(s).", minutesRemaining];
            LogUserLockedOut(Username);
            return Page();
        }

        var passwordValid = await _userService.VerifyPasswordAsync(user, Password);
        if (!passwordValid)
        {
            await _userService.RecordFailedLoginAsync(user.Id, cancellationToken);
            ErrorMessage = _text["Invalid username or password."];
            LogInvalidPassword(Username);
            return Page();
        }

        await _userService.ResetFailedLoginCountAsync(user.Id, cancellationToken);

        return await SignInAsync(user);
    }

    private async Task<IActionResult> SignInLdapUserAsync(CancellationToken cancellationToken)
    {
        var user = await _ldapAuthentication.AuthenticateAsync(Username, Password, cancellationToken);
        if (user == null)
        {
            ErrorMessage = _text["Invalid username or password."];
            return Page();
        }

        if (!user.IsEnabled)
        {
            ErrorMessage = _text["This account has been disabled."];
            LogUserDisabled(user.Username);
            return Page();
        }

        if (!user.CanLoginToUI)
        {
            ErrorMessage = _text["This account is not permitted to sign in to the web UI."];
            LogUiLoginNotPermitted(user.Username);
            return Page();
        }

        return await SignInAsync(user);
    }

    private async Task<IActionResult> SignInAsync(User user)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new("DisplayName", user.DisplayName ?? user.Username),
            new("AuthProvider", user.AuthProvider.ToString()),
            new(Core.Authentication.AuthenticationConstants.IsAdminClaim, user.IsAdmin ? "true" : "false")
        };

        if (user.MustChangePassword)
        {
            claims.Add(new Claim(Core.Authentication.AuthenticationConstants.MustChangePasswordClaim, "true"));
        }

        var identity = new ClaimsIdentity(claims, Core.Authentication.AuthenticationConstants.CookieScheme);
        var principal = new ClaimsPrincipal(identity);

        await HttpContext.SignInAsync(
            Core.Authentication.AuthenticationConstants.CookieScheme,
            principal,
            new AuthenticationProperties
            {
                IsPersistent = false,
                RedirectUri = ReturnUrl
            });

        LogSignedIn(user.Username, user.AuthProvider);

        if (user.MustChangePassword)
        {
            return RedirectToPage("/Account/ChangePassword", new { ReturnUrl });
        }

        if (!string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl))
        {
            return LocalRedirect(ReturnUrl);
        }

        return RedirectToPage("/Index");
    }

    public IActionResult OnGetSingleSignOn()
    {
        if (!IsSingleSignOnEnabled)
        {
            return RedirectToPage("/Index");
        }

        var redirectUrl = !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl)
            ? ReturnUrl
            : Url.Page("/Index");

        return Challenge(
            new AuthenticationProperties { RedirectUri = redirectUrl },
            _authOptions.Value.SingleSignOnProvider switch
            {
                AuthProvider.Entra => Core.Authentication.AuthenticationConstants.EntraOidcScheme,
                AuthProvider.Saml => Core.Authentication.AuthenticationConstants.SamlScheme,
                _ => Core.Authentication.AuthenticationConstants.OidcScheme,
            });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed: user '{Username}' not found or not a local account")]
    private partial void LogUserNotFound(string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed: user '{Username}' is disabled")]
    private partial void LogUserDisabled(string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed: user '{Username}' does not have UI login permission")]
    private partial void LogUiLoginNotPermitted(string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed: user '{Username}' is locked out")]
    private partial void LogUserLockedOut(string username);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Login failed: invalid password for user '{Username}'")]
    private partial void LogInvalidPassword(string username);

    [LoggerMessage(Level = LogLevel.Information, Message = "User '{Username}' signed in successfully via {AuthProvider} account")]
    private partial void LogSignedIn(string username, AuthProvider authProvider);
}
