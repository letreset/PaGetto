using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using PaGetto.Core.Conda;
using Xunit;

namespace PaGetto.Core.Tests.Conda;

public class CondaRepodataTests
{
    public class Write
    {
        [Fact]
        public void PutsEachFileInTheSectionOfItsFormat()
        {
            var index = Parse(CondaRepodata.Write("noarch",
            [
                Record("noarch", "hello-1.0-0.conda"),
                Record("noarch", "hello-1.0-0.tar.bz2"),
                Record("linux-64", "other-1.0-0.conda"),
            ]));

            Assert.Equal("noarch", index["info"]!["subdir"]!.GetValue<string>());
            Assert.Equal(["hello-1.0-0.conda"], index["packages.conda"]!.AsObject().Select(p => p.Key));
            Assert.Equal(["hello-1.0-0.tar.bz2"], index["packages"]!.AsObject().Select(p => p.Key));
            Assert.Equal("hello", index["packages.conda"]!["hello-1.0-0.conda"]!["name"]!.GetValue<string>());
            Assert.Equal(1, index["repodata_version"]!.GetValue<int>());
        }
    }

    public class Merge
    {
        [Fact]
        public void TheFeedsEntriesHideTheMirrorsAndTheFirstMirrorWins()
        {
            var feed = CondaRepodata.Write("noarch", [Record("noarch", "hello-1.0-0.conda", "feed")]);
            var first = Upstream(("hello-1.0-0.conda", "first"), ("shared-1.0-0.conda", "first"), ("old-1.0-0.tar.bz2", "first"));
            var second = Upstream(("shared-1.0-0.conda", "second"), ("extra-2.0-0.conda", "second"));

            var index = MergeToJson(feed, [first, second], _ => true);

            var conda = index["packages.conda"]!.AsObject();
            Assert.Equal(["hello-1.0-0.conda", "shared-1.0-0.conda", "extra-2.0-0.conda"], conda.Select(p => p.Key));
            Assert.Equal("feed", conda["hello-1.0-0.conda"]!["source"]!.GetValue<string>());
            Assert.Equal("first", conda["shared-1.0-0.conda"]!["source"]!.GetValue<string>());
            Assert.Equal("second", conda["extra-2.0-0.conda"]!["source"]!.GetValue<string>());
            Assert.Equal(["old-1.0-0.tar.bz2"], index["packages"]!.AsObject().Select(p => p.Key));
        }

        [Fact]
        public void LeavesOutTheMirrorsEntriesItIsToldTo()
        {
            var feed = CondaRepodata.Write("noarch", []);
            var mirror = Upstream(("private-1.0-0.conda", "mirror"), ("public-1.0-0.conda", "mirror"));

            var index = MergeToJson(feed, [mirror], fileName => !fileName.StartsWith("private-", StringComparison.Ordinal));

            Assert.Equal(["public-1.0-0.conda"], index["packages.conda"]!.AsObject().Select(p => p.Key));
        }

        [Fact]
        public void CopiesLargeIndexesAcrossBufferBoundaries()
        {
            // Several MiB, with values of every JSON type and escaped text, so tokens straddle the reader's buffer.
            var entries = Enumerable.Range(0, 20000)
                .Select(i => ($"pkg{i}-1.0-h{i}_0.conda", new JsonObject
                {
                    ["name"] = $"pkg{i}",
                    ["depends"] = new JsonArray("python >=3.8", $"dep{i} \"quoted\" \\ é"),
                    ["build_number"] = i,
                    ["noarch"] = null,
                    ["timestamp"] = 1577836800000L + i,
                    ["track_features"] = i % 2 == 0,
                    ["size"] = 1.5e3,
                    ["padding"] = new string('x', i % 500),
                }))
                .ToList();
            var mirror = Encoding.UTF8.GetBytes(new JsonObject
            {
                ["info"] = new JsonObject { ["subdir"] = "noarch" },
                ["packages"] = new JsonObject(),
                ["packages.conda"] = new JsonObject(entries.Select(e => KeyValuePair.Create(e.Item1, (JsonNode)e.Item2))),
                ["removed"] = new JsonArray(),
                ["repodata_version"] = 1,
            }.ToJsonString());
            Assert.True(mirror.Length > 4 * 1024 * 1024);

            var index = MergeToJson(CondaRepodata.Write("noarch", []), [mirror], _ => true);

            var conda = index["packages.conda"]!.AsObject();
            Assert.Equal(entries.Count, conda.Count);
            foreach (var (fileName, entry) in entries)
            {
                Assert.True(JsonNode.DeepEquals(entry, conda[fileName]), fileName);
            }
        }
    }

    public class FindEntryOrNull
    {
        [Fact]
        public void FindsAnEntryByItsKey()
        {
            var mirror = Upstream(("hello-1.0-0.conda", "mirror"), ("other-1.0-0.conda", "mirror"));

            var entry = CondaRepodata.FindEntryOrNull(new MemoryStream(mirror), "other-1.0-0.conda");

            Assert.Equal("other", entry!["name"]!.GetValue<string>());
        }

        [Fact]
        public void SkipsTheSameNameAsAValue()
        {
            // conda-forge lists removed files by name; that is not an entry.
            var index = Encoding.UTF8.GetBytes("""
                {"removed": ["hello-1.0-0.conda"],
                 "packages.conda": {
                   "hello-1.0-0.conda" :  {"name": "hello", "version": "1.0"}}}
                """);

            var entry = CondaRepodata.FindEntryOrNull(new MemoryStream(index), "hello-1.0-0.conda");

            Assert.Equal("1.0", entry!["version"]!.GetValue<string>());
        }

        [Fact]
        public void FindsAKeyThatStraddlesTheBuffer()
        {
            // The reader's buffer is 1 MiB: the key starts just before its end.
            var padding = new string(' ', (1024 * 1024) - 20);
            var index = Encoding.UTF8.GetBytes("{\"packages.conda\": {" + padding + "\"late-1.0-0.conda\": {\"name\": \"late\"}}}");

            var entry = CondaRepodata.FindEntryOrNull(new MemoryStream(index), "late-1.0-0.conda");

            Assert.Equal("late", entry!["name"]!.GetValue<string>());
            Assert.Null(CondaRepodata.FindEntryOrNull(new MemoryStream(index), "missing-1.0-0.conda"));
        }
    }

    private static CondaPackageRecord Record(string subdir, string fileName, string source = "feed")
    {
        return new CondaPackageRecord
        {
            Subdir = subdir,
            FileName = fileName,
            Entry = new JsonObject { ["name"] = fileName[..fileName.IndexOf('-')], ["source"] = source },
        };
    }

    private static byte[] Upstream(params (string FileName, string Source)[] files)
    {
        var records = files.Select(f => Record("noarch", f.FileName, f.Source));
        return CondaRepodata.Write("noarch", records);
    }

    private static JsonObject MergeToJson(byte[] feed, IReadOnlyList<byte[]> mirrors, Func<string, bool> include)
    {
        using var output = new MemoryStream();
        CondaRepodata.Merge(output, "noarch", feed, mirrors.Select(m => (Func<Stream>)(() => new MemoryStream(m))).ToList(), include);
        return Parse(output.ToArray());
    }

    private static JsonObject Parse(byte[] json)
    {
        return JsonNode.Parse(json)!.AsObject();
    }
}
