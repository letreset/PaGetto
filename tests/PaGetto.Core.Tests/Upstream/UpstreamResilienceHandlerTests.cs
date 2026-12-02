using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using PaGetto.Core.Upstream;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace PaGetto.Core.Tests.Upstream;

public class UpstreamResilienceHandlerTests
{
    public class SendAsync : FactsBase
    {
        [Theory]
        [InlineData(HttpStatusCode.RequestTimeout)]
        [InlineData(HttpStatusCode.TooManyRequests)]
        [InlineData(HttpStatusCode.InternalServerError)]
        [InlineData(HttpStatusCode.BadGateway)]
        [InlineData(HttpStatusCode.ServiceUnavailable)]
        [InlineData(HttpStatusCode.GatewayTimeout)]
        public async Task RetriesTransientStatus(HttpStatusCode status)
        {
            Upstream.Respond(status);
            Upstream.Respond(HttpStatusCode.OK);

            using var response = await SendAsync(HttpMethod.Get);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, Upstream.Requests);
        }

        [Fact]
        public async Task RetriesConnectionError()
        {
            Upstream.Fail();
            Upstream.Respond(HttpStatusCode.OK);

            using var response = await SendAsync(HttpMethod.Get);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(2, Upstream.Requests);
        }

        [Fact]
        public async Task ReturnsLastAnswerAfterMaxRetries()
        {
            Upstream.RespondAlways(HttpStatusCode.ServiceUnavailable);

            using var response = await SendAsync(HttpMethod.Get, maxRetries: 2);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(3, Upstream.Requests);
        }

        [Fact]
        public async Task ThrowsLastErrorAfterMaxRetries()
        {
            Upstream.FailAlways();

            await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(HttpMethod.Get, maxRetries: 1));

            Assert.Equal(2, Upstream.Requests);
        }

        [Fact]
        public async Task DoesNotRetryWithoutRetries()
        {
            Upstream.RespondAlways(HttpStatusCode.ServiceUnavailable);

            using var response = await SendAsync(HttpMethod.Get, maxRetries: 0);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(1, Upstream.Requests);
        }

        [Fact]
        public async Task DoesNotRetryPost()
        {
            Upstream.RespondAlways(HttpStatusCode.ServiceUnavailable);

            using var response = await SendAsync(HttpMethod.Post);

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal(1, Upstream.Requests);
        }

        [Theory]
        [InlineData(HttpStatusCode.NotFound)]
        [InlineData(HttpStatusCode.Unauthorized)]
        [InlineData(HttpStatusCode.BadRequest)]
        public async Task DoesNotRetryOtherStatus(HttpStatusCode status)
        {
            Upstream.RespondAlways(status);

            using var response = await SendAsync(HttpMethod.Get);

            Assert.Equal(status, response.StatusCode);
            Assert.Equal(1, Upstream.Requests);
        }

        [Fact]
        public async Task WaitsForRetryAfter()
        {
            Upstream.Respond(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(1));
            Upstream.Respond(HttpStatusCode.OK);

            var stopwatch = Stopwatch.StartNew();
            using var response = await SendAsync(HttpMethod.Get);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(stopwatch.Elapsed >= TimeSpan.FromMilliseconds(900), $"Retried after {stopwatch.Elapsed}.");
        }

        [Fact]
        public async Task DoesNotWaitForTooLongRetryAfter()
        {
            Upstream.Respond(HttpStatusCode.TooManyRequests, retryAfter: UpstreamResilienceHandler.MaxRetryAfter + TimeSpan.FromSeconds(1));
            Upstream.Respond(HttpStatusCode.OK);

            using var response = await SendAsync(HttpMethod.Get);

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(1, Upstream.Requests);
        }

        [Fact]
        public async Task TimesOutAndCountsTheTimeout()
        {
            Upstream.HangAlways();

            var exception = await Assert.ThrowsAsync<TaskCanceledException>(
                () => SendAsync(HttpMethod.Get, timeout: TimeSpan.FromMilliseconds(50)));

            Assert.IsType<TimeoutException>(exception.InnerException);
            Assert.Equal(1, Upstream.Requests);
            AssertFailuresCounted(1);
        }

        [Fact]
        public async Task DoesNotCountCallerCancellation()
        {
            Upstream.HangAlways();
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => SendAsync(HttpMethod.Get, cancellationToken: cancellation.Token));

            AssertFailuresCounted(0);
        }

        [Fact]
        public async Task SkipsUnavailableHostWithoutSending()
        {
            Upstream.RespondAlways(HttpStatusCode.ServiceUnavailable);
            for (var i = 0; i < UpstreamCircuitBreaker.FailureThreshold; i++)
            {
                using var failed = await SendAsync(HttpMethod.Get, maxRetries: 0);
            }

            var exception = await Assert.ThrowsAsync<HttpRequestException>(() => SendAsync(HttpMethod.Get));

            Assert.Contains("skipped", exception.Message);
            Assert.Equal(UpstreamCircuitBreaker.FailureThreshold, Upstream.Requests);
        }

        [Fact]
        public async Task SuccessResetsTheFailures()
        {
            Upstream.Respond(HttpStatusCode.ServiceUnavailable);
            Upstream.Respond(HttpStatusCode.OK);

            using var response = await SendAsync(HttpMethod.Get);

            AssertFailuresCounted(0);
        }
    }

    public class FactsBase
    {
        protected static readonly Uri Url = new("https://upstream.test/v3/index.json");

        protected readonly StubUpstream Upstream = new();
        protected readonly UpstreamCircuitBreaker CircuitBreaker = new(NullLogger<UpstreamCircuitBreaker>.Instance);

        protected async Task<HttpResponseMessage> SendAsync(
            HttpMethod method,
            int maxRetries = 2,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var handler = new UpstreamResilienceHandler(
                Upstream,
                CircuitBreaker,
                maxRetries,
                timeout ?? TimeSpan.FromSeconds(30),
                TimeSpan.Zero,
                NullLogger<UpstreamResilienceHandler>.Instance);

            using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
            using var request = new HttpRequestMessage(method, Url);
            if (method == HttpMethod.Post)
            {
                request.Content = new StringContent("{}");
            }

            return await invoker.SendAsync(request, cancellationToken);
        }

        /// <summary>
        /// Checks how many failures in a row the circuit breaker has seen, by adding failures until
        /// it skips the host.
        /// </summary>
        protected void AssertFailuresCounted(int expected)
        {
            var added = 0;
            while (CircuitBreaker.TryAcquire(Url))
            {
                CircuitBreaker.RecordFailure(Url);
                added++;
            }

            Assert.Equal(UpstreamCircuitBreaker.FailureThreshold - expected, added);
        }
    }

    public class StubUpstream : HttpMessageHandler
    {
        private readonly Queue<Func<CancellationToken, Task<HttpResponseMessage>>> _answers = new();
        private Func<CancellationToken, Task<HttpResponseMessage>> _always;

        public int Requests { get; private set; }

        public void Respond(HttpStatusCode status, TimeSpan? retryAfter = null)
        {
            _answers.Enqueue(_ => Task.FromResult(Response(status, retryAfter)));
        }

        public void RespondAlways(HttpStatusCode status)
        {
            _always = _ => Task.FromResult(Response(status, null));
        }

        public void Fail()
        {
            _answers.Enqueue(_ => throw new HttpRequestException("Connection refused."));
        }

        public void FailAlways()
        {
            _always = _ => throw new HttpRequestException("Connection refused.");
        }

        public void HangAlways()
        {
            _always = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return null;
            };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var answer = _answers.Count > 0 ? _answers.Dequeue() : _always;
            return answer(cancellationToken);
        }

        private static HttpResponseMessage Response(HttpStatusCode status, TimeSpan? retryAfter)
        {
            var response = new HttpResponseMessage(status);
            if (retryAfter is { } delay)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(delay);
            }

            return response;
        }
    }
}
