using System;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using System.Text.Unicode;
using PaGetto.Core;
using PaGetto.Core.Extensions;
using PaGetto.Core.FeedTypes;
using PaGetto.Web.Audit;
using PaGetto.Web.Authentication;
using PaGetto.Web.Controllers;
using PaGetto.Web.Helper;
using PaGetto.Web.Hex;
using PaGetto.Web.Localization;
using PaGetto.Web.Terraform;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.WebEncoders;

namespace PaGetto.Web.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPaGettoWebApplication(
        this IServiceCollection services,
        Action<PaGettoApplication> configureAction)
    {
        services
            .AddRouting(options => options.LowercaseUrls = true)
            .AddControllers()
            .AddApplicationPart(typeof(PackageContentController).Assembly)
            .AddJsonOptions(options =>
            {
                options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            });

        // The UI's text comes from UiText; validation messages and display names of the page models too.
        services.AddLocalization();
        services.Configure<RequestLocalizationOptions>(UiLanguages.Configure);
        // Writes the letters of every language as they are, rather than as character references (e.g. &#x131; for ı).
        services.Configure<WebEncoderOptions>(options => options.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));
        services
            .AddRazorPages()
            .AddViewLocalization()
            .AddDataAnnotationsLocalization(options =>
                options.DataAnnotationLocalizerProvider = (_, factory) => factory.Create(typeof(UiText)));

        services.AddHttpContextAccessor();
        services.AddTransient<IUrlGenerator, PaGettoUrlGenerator>();
        services.AddSingleton<WebAuditLog>();
        services.AddSingleton<HexRegistryKeyStore>();
        services.AddSingleton<OciTokenService>();
        services.AddSingleton<TerraformDownloadTokens>();
        services.AddScoped<FeedChangeAuthorizer>();
        services.AddScoped<PromotionAuthorizer>();

        services.AddSingleton(ApplicationVersionHelper.GetVersion());

        var app = services.AddPaGettoApplication(configureAction);

        return services;
    }

    /// <summary>
    /// Loads the extensions of a folder (see <see cref="FeedTypeExtensionLoader"/>), and adds their
    /// services, controllers and Razor views.
    /// </summary>
    /// <exception cref="FeedTypeExtensionException">An extension can't be loaded.</exception>
    public static IServiceCollection AddPaGettoExtensions(this IServiceCollection services, string folder)
    {
        var mvc = services.AddControllers();
        foreach (var extension in FeedTypeExtensionLoader.Load(folder))
        {
            mvc.AddApplicationPart(extension.Assembly);
            extension.FeedType.ConfigureServices(services);
            services.AddSingleton(extension);
        }

        return services;
    }
}
