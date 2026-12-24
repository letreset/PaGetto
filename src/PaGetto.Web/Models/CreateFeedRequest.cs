using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;

namespace PaGetto.Web.Models;

public class CreateFeedRequest
{
    [BindRequired]
    public string Slug { get; set; }

    [BindRequired]
    public string Name { get; set; }

    public string Description { get; set; }

    /// <summary>
    /// The package ecosystem the feed serves: <c>"NuGet"</c>, <c>"Pub"</c>, <c>"Npm"</c>, <c>"Maven"</c>, <c>"PyPI"</c>, <c>"Cargo"</c>, <c>"Go"</c>, <c>"RubyGems"</c>, <c>"Hex"</c>, <c>"Composer"</c>, <c>"CocoaPods"</c>, <c>"Swift"</c>, <c>"Cran"</c>, <c>"Ivy"</c>, <c>"Vsix"</c> <c>"VsCode"</c>, <c>"Oci"</c>, <c>"Generic"</c>, <c>"Conan"</c>, <c>"Terraform"</c> or <c>"Conda"</c>, or the key of an extension's feed type. NuGet when omitted.
    /// </summary>
    [JsonConverter(typeof(FeedTypeJsonConverter))]
    public FeedType Type { get; set; }
}
