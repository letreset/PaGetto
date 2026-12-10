using System.Collections.Generic;
using System.Text.Json.Nodes;
using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanPackageInfoTests
{
    private const string Info = """
        [settings]
        arch=x86_64
        build_type=Release
        os=Linux

        [options]
        fPIC=True
        shared=False

        [requires]
        zlib/1.3.Z

        [conf]
        tools.info.package_id:confs=[]
        """;

    public class Parse
    {
        [Fact]
        public void ReadsTheSettingsOptionsAndRequirements()
        {
            var info = ConanPackageInfo.Parse(Info);

            Assert.Equal(
                [KeyValuePair.Create("arch", "x86_64"), KeyValuePair.Create("build_type", "Release"), KeyValuePair.Create("os", "Linux")],
                info.Settings);
            Assert.Equal([KeyValuePair.Create("fPIC", "True"), KeyValuePair.Create("shared", "False")], info.Options);
            Assert.Equal(["zlib/1.3.Z"], info.Requires);
        }
    }

    public class ToSearchEntry
    {
        [Fact]
        public void HasTheContentAndWhatItSays()
        {
            var entry = ConanPackageInfo.ToSearchEntry(Info);

            Assert.Equal(Info, entry["content"]!.GetValue<string>());
            Assert.Equal("Linux", entry["settings"]!["os"]!.GetValue<string>());
            Assert.Equal("True", entry["options"]!["fPIC"]!.GetValue<string>());
            Assert.Equal("zlib/1.3.Z", Assert.Single(Assert.IsType<JsonArray>(entry["requires"]))!.GetValue<string>());
        }
    }
}
