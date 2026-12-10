using System;
using PaGetto.Core.Conan;
using Xunit;

namespace PaGetto.Core.Tests.Conan;

public class ConanRevisionTests
{
    public class ParseTime
    {
        [Theory]
        [InlineData("2025-12-09T12:51:39.337+0000")]
        [InlineData("2025-12-09T12:51:39.337Z")]
        [InlineData("2025-12-09T15:51:39.337+03:00")]
        public void ReadsTheTimesOfTheRestApi(string time)
        {
            var expected = new DateTime(2025, 12, 9, 12, 51, 39, 337, DateTimeKind.Utc);

            Assert.Equal(expected, ConanRevision.ParseTime(time));
            Assert.Equal("2025-12-09T12:51:39.337+0000", new ConanRevision("r1", expected).FormattedTime);
        }
    }
}
