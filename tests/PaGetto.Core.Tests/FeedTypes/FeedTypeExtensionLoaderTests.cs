using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using PaGetto.Core.FeedTypes;
using Xunit;

namespace PaGetto.Core.Tests.FeedTypes;

/// <summary>
/// The folders the loader refuses. PaGetto.Tests loads the sample extension.
/// </summary>
public class FeedTypeExtensionLoaderTests
{
    public class Load : FactsBase
    {
        [Fact]
        public void LoadsNothingFromAnEmptyFolder()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "lost+found"));
            Directory.CreateDirectory(Path.Combine(_folder, "..data"));

            Assert.Empty(FeedTypeExtensionLoader.Load(_folder));
        }

        [Fact]
        public void RefusesAFolderWithoutItsAssembly()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Empty"));

            Assert.Contains("has no Empty.dll", LoadError(), StringComparison.Ordinal);
        }

        [Fact]
        public void RefusesAFileThatIsNoAssembly()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Broken"));
            File.WriteAllText(Path.Combine(_folder, "Broken", "Broken.dll"), "not an assembly");

            Assert.Contains("Broken.dll' can't be loaded", LoadError(), StringComparison.Ordinal);
        }

        [Fact]
        public void RefusesAnAssemblyWithoutTheAttribute()
        {
            WriteAssembly("NoAttribute", contractVersion: null);

            Assert.Contains("It has no [assembly: PaGettoExtensionAttribute]", LoadError(), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(PaGettoExtensionAttribute.CurrentContractVersion + 1)]
        public void RefusesAnUnsupportedContractVersion(int contractVersion)
        {
            WriteAssembly("OtherContract" + contractVersion, contractVersion);

            Assert.Contains($"It was built for version {contractVersion} of the extension contract", LoadError(), StringComparison.Ordinal);
        }

        [Fact]
        public void RefusesAnAssemblyWithoutAFeedType()
        {
            WriteAssembly("NoFeedType", PaGettoExtensionAttribute.CurrentContractVersion);

            Assert.Contains("no public class that derives from FeedTypeExtension", LoadError(), StringComparison.Ordinal);
        }
    }

    public class FactsBase
    {
        protected readonly string _folder = Directory.CreateTempSubdirectory("PaGettoExtensions").FullName;

        protected string LoadError()
        {
            return Assert.Throws<FeedTypeExtensionException>(() => FeedTypeExtensionLoader.Load(_folder)).Message;
        }

        protected void WriteAssembly(string name, int? contractVersion)
        {
            var assembly = new PersistedAssemblyBuilder(new AssemblyName(name), typeof(object).Assembly);
            assembly.DefineDynamicModule(name);
            if (contractVersion is { } version)
            {
                var constructor = typeof(PaGettoExtensionAttribute).GetConstructor([typeof(int)]);
                assembly.SetCustomAttribute(new CustomAttributeBuilder(constructor!, [version]));
            }

            Directory.CreateDirectory(Path.Combine(_folder, name));
            assembly.Save(Path.Combine(_folder, name, name + ".dll"));
        }
    }
}
