using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Settings;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ClearOMeter.Tests {

    // The one snapshot every chart in the plugin draws from. What it covers is decided by the horizon its callers
    // ask for, so a caller that asks for less than the charts show is what caps them all.
    [TestFixture]
    public class ForecastServiceTests {
        private static readonly SiteLocation Site = new SiteLocation(46.5, 6.6, 500, false);

        // Serves the number of days it is told to, regardless of how many were asked for - the way a model that
        // advertises eight days and delivers five behaves.
        private sealed class StubClient : OpenMeteoClient {
            private readonly int daysDelivered;

            public StubClient(int daysDelivered) {
                this.daysDelivered = daysDelivered;
            }

            public int Fetches { get; private set; }
            public List<int> DaysRequested { get; } = new List<int>();

            public override Task<IReadOnlyList<ForecastHour>> Fetch(ForecastModel model, double latitude, double longitude,
                    int forecastDays, int pastDays, CancellationToken token) {
                Fetches++;
                DaysRequested.Add(forecastDays);
                var start = DateTime.UtcNow.Date;
                IReadOnlyList<ForecastHour> hours = Enumerable.Range(0, daysDelivered * 24)
                    .Select(i => new ForecastHour(start.AddHours(i), 10, 0))
                    .ToList();
                return Task.FromResult(hours);
            }
        }

        [Test]
        public async Task TheHorizonAskedForDecidesHowManyDaysAreFetched() {
            var client = new StubClient(8);
            var service = new ForecastService(client);

            await service.Get(ForecastModels.BestMatch, Site, DateTime.UtcNow.AddDays(8), CancellationToken.None);

            // Asking for two hours - which is all the sky state needs - floors the fetch at three days, and that
            // snapshot is the one the charts then draw. The horizon has to carry what the charts want.
            Assert.That(OpenMeteoClient.ForecastDaysFor(TimeSpan.FromHours(2)), Is.EqualTo(3));
            Assert.That(client.DaysRequested.Single(), Is.EqualTo(OpenMeteoClient.MaxForecastDays));
        }

        [Test]
        public async Task AModelThatDeliversLessThanAskedIsNotRefetchedOnEveryCall() {
            // Eight days requested, five returned: the coverage never reaches the horizon, and without a second
            // test for "we already asked for this much" every call would miss the cache and fetch again.
            var client = new StubClient(5);
            var service = new ForecastService(client);
            var horizon = DateTime.UtcNow.AddDays(8);

            var first = await service.Get(ForecastModels.BestMatch, Site, horizon, CancellationToken.None);
            var second = await service.Get(ForecastModels.BestMatch, Site, horizon, CancellationToken.None);

            Assert.That(client.Fetches, Is.EqualTo(1), "the second call is served from the cache");
            Assert.That(second, Is.SameAs(first));
            Assert.That(first.CoverageEndUtc, Is.LessThan(horizon), "and it genuinely falls short of what was asked");
        }

        [Test]
        public async Task AShorterHorizonIsServedFromASnapshotThatAlreadyCoversIt() {
            var client = new StubClient(8);
            var service = new ForecastService(client);

            await service.Get(ForecastModels.BestMatch, Site, DateTime.UtcNow.AddDays(8), CancellationToken.None);
            await service.Get(ForecastModels.BestMatch, Site, DateTime.UtcNow.AddHours(2), CancellationToken.None);

            Assert.That(client.Fetches, Is.EqualTo(1), "a near-term caller does not shrink what is already held");
        }
    }
}
