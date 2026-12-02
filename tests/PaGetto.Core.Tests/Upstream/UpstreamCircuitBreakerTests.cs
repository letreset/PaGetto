using System;
using PaGetto.Core.Upstream;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PaGetto.Core.Tests.Upstream;

public class UpstreamCircuitBreakerTests
{
    public class TryAcquire : FactsBase
    {
        [Fact]
        public void AllowsUnknownHost()
        {
            Assert.True(Target.TryAcquire(Mirror));
        }

        [Fact]
        public void AllowsHostBelowFailureThreshold()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold - 1);

            Assert.True(Target.TryAcquire(Mirror));
        }

        [Fact]
        public void SkipsHostAfterFailureThreshold()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);

            Assert.False(Target.TryAcquire(Mirror));
            Assert.False(Target.TryAcquire(new Uri("https://upstream.test/other/path")));
        }

        [Fact]
        public void KeepsOtherHostsAvailable()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);

            Assert.True(Target.TryAcquire(new Uri("https://other.test/v3/index.json")));
            Assert.True(Target.TryAcquire(new Uri("https://upstream.test:8443/v3/index.json")));
        }

        [Fact]
        public void LetsOneRequestTryAgainAfterTheBreak()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);
            Time.Advance(UpstreamCircuitBreaker.InitialBreak);

            Assert.True(Target.TryAcquire(Mirror));
            Assert.False(Target.TryAcquire(Mirror));
        }

        [Fact]
        public void SkipsHostTwiceAsLongWhenTheTryFails()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);
            Time.Advance(UpstreamCircuitBreaker.InitialBreak);
            Assert.True(Target.TryAcquire(Mirror));

            Target.RecordFailure(Mirror);

            Time.Advance(UpstreamCircuitBreaker.InitialBreak * 2 - TimeSpan.FromSeconds(1));
            Assert.False(Target.TryAcquire(Mirror));
            Time.Advance(TimeSpan.FromSeconds(1));
            Assert.True(Target.TryAcquire(Mirror));
        }

        [Fact]
        public void LimitsTheBreak()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);
            for (var i = 0; i < 10; i++)
            {
                Time.Advance(UpstreamCircuitBreaker.MaxBreak);
                Assert.True(Target.TryAcquire(Mirror));
                Target.RecordFailure(Mirror);
            }

            Time.Advance(UpstreamCircuitBreaker.MaxBreak);

            Assert.True(Target.TryAcquire(Mirror));
        }
    }

    public class RecordSuccess : FactsBase
    {
        [Fact]
        public void ResetsTheFailureCount()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold - 1);

            Target.RecordSuccess(Mirror);
            Fail(UpstreamCircuitBreaker.FailureThreshold - 1);

            Assert.True(Target.TryAcquire(Mirror));
        }

        [Fact]
        public void MakesHostAvailableAfterASuccessfulTry()
        {
            Fail(UpstreamCircuitBreaker.FailureThreshold);
            Time.Advance(UpstreamCircuitBreaker.InitialBreak);
            Assert.True(Target.TryAcquire(Mirror));

            Target.RecordSuccess(Mirror);

            Assert.True(Target.TryAcquire(Mirror));
            Assert.True(Target.TryAcquire(Mirror));
        }
    }

    public class FactsBase
    {
        protected static readonly Uri Mirror = new("https://upstream.test/v3/index.json");

        protected readonly ManualTimeProvider Time = new();
        protected readonly UpstreamCircuitBreaker Target;

        protected FactsBase()
        {
            Target = new UpstreamCircuitBreaker(Time, NullLogger<UpstreamCircuitBreaker>.Instance);
        }

        protected void Fail(int times)
        {
            for (var i = 0; i < times; i++)
            {
                Target.RecordFailure(Mirror);
            }
        }
    }

    public class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }

        public void Advance(TimeSpan duration)
        {
            _now += duration;
        }
    }
}
