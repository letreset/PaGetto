using System;
using System.Collections.Generic;
using System.Text.Json;
using PaGetto.Core.Artifacts;
using PaGetto.Core.Cran;
using PaGetto.Core.Entities;
using PaGetto.Core.FeedTypes;
using Xunit;

namespace PaGetto.Core.Tests.FeedTypes;

public class FeedTypeRegistryTests
{
    public class Register : FactsBase
    {
        [Fact]
        public void AddsTheFeedType()
        {
            var extension = new TestFeedType(2001, "RegistryAdds");

            FeedTypeRegistry.Register(extension);

            Assert.Same(extension, FeedTypeRegistry.FindOrNull(extension.Type));
            Assert.True(FeedTypeRegistry.IsKnown(extension.Type));
            Assert.Contains(extension.Type, FeedTypeRegistry.All);
            Assert.Same(extension.VersionComparer, ArtifactVersionOrder.GetComparer(extension.Type));
        }

        [Fact]
        public void ReplacesTheSameFeedType()
        {
            FeedTypeRegistry.Register(new TestFeedType(2002, "RegistrySame"));
            var second = new TestFeedType(2002, "RegistrySame");

            FeedTypeRegistry.Register(second);

            Assert.Same(second, FeedTypeRegistry.FindOrNull(second.Type));
        }

        [Theory]
        [InlineData(999, "Reserved")]
        [InlineData((int)FeedType.Cran, "Cran")]
        [InlineData(2003, null)]
        [InlineData(2003, "")]
        [InlineData(2003, "1abc")]
        [InlineData(2003, "a b")]
        [InlineData(2003, "abc\n")]
        [InlineData(2003, "npm")]
        public void RefusesAnInvalidFeedType(int type, string key)
        {
            Assert.Throws<FeedTypeExtensionException>(() => FeedTypeRegistry.Register(new TestFeedType(type, key)));
        }

        [Fact]
        public void RefusesATakenValueOrKey()
        {
            FeedTypeRegistry.Register(new TestFeedType(2004, "RegistryTaken"));

            Assert.Throws<FeedTypeExtensionException>(() => FeedTypeRegistry.Register(new TestFeedType(2004, "RegistryOther")));
            Assert.Throws<FeedTypeExtensionException>(() => FeedTypeRegistry.Register(new TestFeedType(2005, "registrytaken")));
        }
    }

    public class GetKey : FactsBase
    {
        [Fact]
        public void KeepsTheNamesOfTheEnum()
        {
            // Clients of the API and existing bundles have these names.
            foreach (var type in Enum.GetValues<FeedType>())
            {
                Assert.Equal(type.ToString(), FeedTypeRegistry.GetKey(type));
                Assert.True(FeedTypeRegistry.TryParse(type.ToString().ToUpperInvariant(), out var parsed));
                Assert.Equal(type, parsed);
            }
        }
    }

    public class Json : FactsBase
    {
        [Fact]
        public void WritesAndReadsTheKey()
        {
            FeedTypeRegistry.Register(new TestFeedType(2006, "RegistryJson"));

            Assert.Equal("\"RegistryJson\"", JsonSerializer.Serialize((FeedType)2006, _json));
            Assert.Equal((FeedType)2006, JsonSerializer.Deserialize<FeedType>("\"registryjson\"", _json));
            Assert.Equal(FeedType.Npm, JsonSerializer.Deserialize<FeedType>("2", _json));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<FeedType>("\"Missing\"", _json));
        }
    }

    public class MissingExtension : FactsBase
    {
        [Fact]
        public void CanStillBeListed()
        {
            const FeedType missing = (FeedType)2999;

            Assert.False(FeedTypeRegistry.IsKnown(missing));
            Assert.Equal("b", ArtifactVersionOrder.GetLatest(missing, [Version("a"), Version("b")]).Version);
            Assert.Equal("name", ArtifactNames.GetStoredName(missing, "Name"));
        }

        private static ArtifactVersion Version(string version)
        {
            return new ArtifactVersion { Version = version, Listed = true };
        }
    }

    public class FactsBase
    {
        protected readonly JsonSerializerOptions _json = new() { Converters = { new FeedTypeJsonConverter() } };
    }

    private sealed class TestFeedType : FeedTypeExtension
    {
        public TestFeedType(int type, string key)
        {
            Type = (FeedType)type;
            Key = key;
        }

        public override FeedType Type { get; }

        public override string Key { get; }

        public override string DisplayName => "Test";

        public override IComparer<string> VersionComparer => CranVersion.StringComparer;

        public override string GetClientUrl(string feedUrl)
        {
            return feedUrl;
        }

        public override FeedTypePackage ReadPackage(string manifestJson)
        {
            return new FeedTypePackage();
        }

        public override IReadOnlyList<FeedTypeInstallCommand> GetInstallCommands(string feedUrl, string name, string version)
        {
            return [new FeedTypeInstallCommand("test", [name])];
        }
    }
}
