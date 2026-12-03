using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using PaGetto.Core.BackgroundJobs;
using PaGetto.Core.Extensions;
using Xunit;

namespace PaGetto.Core.Tests.BackgroundJobs;

public class BackgroundJobMonitorTests
{
    public class List : FactsBase
    {
        [Fact]
        public void ListsTheJobsInTheOrderOfRegistration()
        {
            Target.Register("b", "Second", "Hourly");
            Target.Register("a", "First", "Daily", canRunNow: true);
            Target.Register("b", "Second job", "Every minute");

            var jobs = Target.List();

            Assert.Equal(["b", "a"], jobs.Select(j => j.Name));
            Assert.Equal("Second job", jobs[0].Title);
            Assert.Equal("Every minute", jobs[0].Schedule);
            Assert.True(jobs[1].CanRunNow);
            Assert.All(jobs, j => Assert.Equal(BackgroundJobState.NotRun, j.State));
            Assert.All(jobs, j => Assert.Null(j.LastStartedUtc));
        }
    }

    public class RunAsync : FactsBase
    {
        [Fact]
        public async Task RecordsASuccessfulRun()
        {
            Target.Register("job", "Job", "Hourly");

            await Target.RunAsync("job", _ =>
            {
                Assert.Equal(BackgroundJobState.Running, Target.List()[0].State);
                return Task.FromResult("Removed 3 versions");
            }, CancellationToken.None);

            var job = Assert.Single(Target.List());
            Assert.Equal(BackgroundJobState.Succeeded, job.State);
            Assert.Equal(Now, job.LastStartedUtc);
            Assert.NotNull(job.LastDuration);
            Assert.Equal("Removed 3 versions", job.Summary);
        }

        [Fact]
        public async Task RecordsAFailedRunAndThrowsAgain()
        {
            Target.Register("job", "Job", "Hourly");

            await Assert.ThrowsAsync<InvalidOperationException>(() => Target.RunAsync(
                "job",
                _ => throw new InvalidOperationException("The database is gone."),
                CancellationToken.None));

            var job = Assert.Single(Target.List());
            Assert.Equal(BackgroundJobState.Failed, job.State);
            Assert.Equal("The database is gone.", job.Summary);
        }

        [Fact]
        public async Task RefusesAJobThatIsNotRegistered()
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Target.RunAsync("job", _ => Task.FromResult("done"), CancellationToken.None));
        }
    }

    public class SetDisabled : FactsBase
    {
        [Fact]
        public void RecordsWhy()
        {
            Target.Register("job", "Job", "Hourly");

            Target.SetDisabled("job", "Job:Enabled is false.");

            var job = Assert.Single(Target.List());
            Assert.Equal(BackgroundJobState.Disabled, job.State);
            Assert.Equal("Job:Enabled is false.", job.Summary);
        }
    }

    public class RequestRun : FactsBase
    {
        [Fact]
        public async Task EndsTheWaitOfAJobThatCanRunNow()
        {
            Target.Register("job", "Job", "Hourly", canRunNow: true);
            var wait = Target.WaitForNextRunAsync("job", TimeSpan.FromHours(1), CancellationToken.None);

            Assert.True(Target.RequestRun("job"));

            Assert.True(await wait.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(Target.List()[0].RunRequested);

            Target.Start("job").Succeeded("done");
            Assert.False(Target.List()[0].RunRequested);
        }

        [Fact]
        public async Task RunsOnceForSeveralRequests()
        {
            Target.Register("job", "Job", "Hourly", canRunNow: true);

            Assert.True(Target.RequestRun("job"));
            Assert.True(Target.RequestRun("job"));

            Assert.True(await Target.WaitForNextRunAsync("job", TimeSpan.FromHours(1), CancellationToken.None));
            Assert.False(await Target.WaitForNextRunAsync("job", TimeSpan.FromMilliseconds(10), CancellationToken.None));
        }

        [Fact]
        public void RefusesAJobThatCantRunNow()
        {
            Target.Register("job", "Job", "Hourly");

            Assert.False(Target.RequestRun("job"));
            Assert.False(Target.RequestRun("unknown"));
            Assert.False(Target.List()[0].RunRequested);
        }
    }

    public class FactsBase
    {
        protected static readonly DateTime Now = new(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        protected FactsBase()
        {
            var time = new Mock<SystemTime>();
            time.Setup(t => t.UtcNow).Returns(Now);
            Target = new BackgroundJobMonitor(time.Object);
        }

        protected BackgroundJobMonitor Target { get; }
    }
}
