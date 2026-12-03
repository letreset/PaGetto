using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PaGetto.Core.Entities;
using PaGetto.Core.Feeds;
using Xunit;

namespace PaGetto.Core.Tests.Feeds;

public class FeedStorageQuotaTests
{
    public class CanStoreAsync : FactsBase
    {
        [Fact]
        public async Task FeedWithoutQuotaTakesAnything()
        {
            Assert.True(await Target.CanStoreAsync(Feed, long.MaxValue, Ct));
            Usage.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task PushWithinTheQuotaIsAccepted()
        {
            SetQuota(usedBytes: Mib - 100);

            Assert.True(await Target.CanStoreAsync(Feed, 100, Ct));
        }

        [Fact]
        public async Task PushOverTheQuotaIsRefused()
        {
            SetQuota(usedBytes: Mib - 100);

            Assert.False(await Target.CanStoreAsync(Feed, 101, Ct));
        }

        [Fact]
        public async Task FullFeedRefusesAPushOfUnknownSize()
        {
            SetQuota(usedBytes: Mib);

            Assert.False(await Target.CanStoreAsync(Feed, 0, Ct));
        }
    }

    public class GetExceededMessage : FactsBase
    {
        [Fact]
        public void NamesTheQuota()
        {
            SetQuota(usedBytes: 0);

            Assert.Contains("storage quota of 1 MiB", Target.GetExceededMessage(Feed));
        }
    }

    public class FactsBase
    {
        protected const long Mib = 1024 * 1024;

        protected readonly Feed Feed = new() { Id = Guid.NewGuid(), Slug = "feed" };
        protected readonly Mock<IFeedSettingsResolver> FeedSettings = new();
        protected readonly Mock<IFeedStorageUsageService> Usage = new();
        protected readonly CancellationToken Ct = CancellationToken.None;
        protected readonly FeedStorageQuota Target;

        protected FactsBase()
        {
            Target = new FeedStorageQuota(FeedSettings.Object, Usage.Object, NullLogger<FeedStorageQuota>.Instance);
        }

        protected void SetQuota(long usedBytes)
        {
            FeedSettings.Setup(s => s.GetStorageQuotaMiB(Feed)).Returns(1);
            Usage.Setup(u => u.GetUsedBytesAsync(Feed.Id, Ct)).ReturnsAsync(usedBytes);
        }
    }
}
