using System;
using System.Linq;
using Moq;
using PaGetto.Core.Extensions;
using PaGetto.Core.Webhooks;
using Xunit;

namespace PaGetto.Core.Tests.Webhooks;

public class WebhookDeliveryFailuresTests
{
    public class Add : FactsBase
    {
        [Fact]
        public void KeepsTheNewestFailuresFirst()
        {
            for (var i = 0; i < WebhookDeliveryFailures.Capacity + 5; i++)
            {
                Target.Add(Change("pkg" + i), "https://hooks.test", "The webhook answered 500.");
            }

            var failures = Target.List();

            Assert.Equal(WebhookDeliveryFailures.Capacity, failures.Count);
            Assert.Equal("pkg" + (WebhookDeliveryFailures.Capacity + 4), failures[0].Change.PackageId);
            Assert.Equal("pkg5", failures[^1].Change.PackageId);
            Assert.All(failures, f => Assert.Equal(Now, f.FailedAtUtc));
        }
    }

    public class Remove : FactsBase
    {
        [Fact]
        public void ForgetsAFailure()
        {
            Target.Add(Change("a"), "https://hooks.test", "error");
            Target.Add(Change("b"), "https://hooks.test", "error");
            var failure = Target.List().Single(f => f.Change.PackageId == "a");

            Assert.Same(failure, Target.Remove(failure.Id));

            Assert.Equal(["b"], Target.List().Select(f => f.Change.PackageId));
            Assert.Null(Target.Remove(failure.Id));
        }
    }

    public class FactsBase
    {
        protected static readonly DateTime Now = new(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        protected FactsBase()
        {
            var time = new Mock<SystemTime>();
            time.Setup(t => t.UtcNow).Returns(Now);
            Target = new WebhookDeliveryFailures(time.Object);
        }

        protected WebhookDeliveryFailures Target { get; }

        protected static WebhookEvent Change(string packageId)
        {
            return new WebhookEvent("package_upload_succeeded", "npm", packageId, "1.0.0", "alice", Now);
        }
    }
}
