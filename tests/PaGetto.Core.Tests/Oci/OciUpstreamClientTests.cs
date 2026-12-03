using System;
using PaGetto.Core.Oci;
using Xunit;

namespace PaGetto.Core.Tests.Oci;

public class OciUpstreamClientTests
{
    public class GetLocation
    {
        [Theory]
        // Docker Hub's official images are below library/, and its registry has its own host.
        [InlineData("https://registry-1.docker.io", "alpine", "https://registry-1.docker.io", "library/alpine")]
        [InlineData("https://docker.io", "alpine", "https://registry-1.docker.io", "library/alpine")]
        [InlineData("https://index.docker.io/v2/", "bitnami/redis", "https://registry-1.docker.io", "bitnami/redis")]
        // A path of the mirror's URL goes before the name.
        [InlineData("https://ghcr.io/my-org", "app", "https://ghcr.io", "my-org/app")]
        [InlineData("https://ghcr.io", "my-org/app", "https://ghcr.io", "my-org/app")]
        [InlineData("http://localhost:5000/images/", "team/app", "http://localhost:5000", "images/team/app")]
        public void MapsTheRepositoryToTheMirror(string source, string repository, string baseUrl, string name)
        {
            var location = OciUpstreamClient.GetLocation(new Uri(source), repository);

            Assert.Equal(baseUrl, location.BaseUrl);
            Assert.Equal(name, location.Name);
        }
    }
}
