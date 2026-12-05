using NINA.Plugin.ClearOMeter.Forecast;
using NINA.Plugin.ClearOMeter.Influx;
using NINA.Plugin.ClearOMeter.Settings;
using NINA.Plugin.ClearOMeter.Sky;
using NUnit.Framework;
using System.Globalization;
using System.Net;

namespace ClearOMeter.Tests {

    [TestFixture]
    public class HistoryPointTests {
        private static readonly DateTime At = new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc);

        private static SkyHistoryRecord Labelled(DateTime hour) {
            return new SkyHistoryRecord {
                HourStartUtc = hour, Latitude = 46.95, Longitude = 7.45, Sky = -18.5, Ambient = 3.5, Humidity = 80,
                SampleCount = 120, SunAltitude = -35.2, Model = "meteoswiss_icon_seamless",
                CloudTotal = 12, CloudLow = 0, CloudMid = 5, CloudHigh = 30, LabelResolved = true
            };
        }

        private static SkyHistoryRecord Unlabelled(DateTime hour) {
            return new SkyHistoryRecord {
                HourStartUtc = hour, Latitude = 46.95, Longitude = 7.45, Sky = -18.5, Ambient = 3.5, Humidity = 80, SampleCount = 120
            };
        }

        private static SkyCalibrationResult Calibration(int clearSamples = 40) {
            return new SkyCalibrationResult {
                IsValid = true, ClearSamples = clearSamples, OvercastSamples = 25, ClearIntercept = -21.5, OvercastIntercept = -4,
                Bands = new Dictionary<SunBand, BandFit> { [SunBand.Night] = new BandFit(new BaselineFit(-22), 17.5, -4.5, 30, 20) },
                Status = "Calibrated"
            };
        }

        private static readonly SkyCalibrationQuality Quality = new SkyCalibrationQuality {
            Verdict = CalibrationVerdict.Good, TestedHours = 40, CorrectHours = 36, Accuracy = 0.9, ClearSpread = 1.5, OvercastSpread = 2.5,
            Separation = 17.5, SeparationToNoise = 5.8, Headline = "Good", Detail = "36 of 40 hours"
        };

        [Test]
        public void Hour_CarriesTheReadingAndWhatTheModelSaid() {
            Assert.That(InfluxPoints.Hour(Labelled(At), "Home", "OBS"), Is.EqualTo(
                "clearometer_hour,host_name=OBS,profile_name=Home sky_temp=-18.5,ambient=3.5,humidity=80,samples=120i,sun_altitude=-35.2,night=true,model=\"meteoswiss_icon_seamless\",cloud=12,cloud_low=0,cloud_mid=5,cloud_high=30,labelled=true 1796072400000"));
        }

        [Test]
        public void Hour_BeforeLabellingCarriesTheReadingOnly() {
            Assert.That(InfluxPoints.Hour(Unlabelled(At), "Home", "OBS"), Is.EqualTo(
                "clearometer_hour,host_name=OBS,profile_name=Home sky_temp=-18.5,ambient=3.5,humidity=80,samples=120i,night=true,labelled=false 1796072400000"));
        }

        [Test]
        public void HourExport_SendsNewAndRelabelledHoursOnly() {
            var export = new HourExport();
            var store = new object();
            var records = new List<SkyHistoryRecord> { Labelled(At), Unlabelled(At.AddHours(1)) };
            Assert.That(export.Next(store, records, "Home", "OBS"), Is.Empty, "what the store already held goes out only when asked");

            records.Add(Unlabelled(At.AddHours(2)));
            Assert.That(export.Next(store, records, "Home", "OBS"), Has.Count.EqualTo(1), "a new hour");

            records[1].Model = "meteoswiss_icon_seamless";
            records[1].CloudTotal = 80;
            records[1].LabelResolved = true;
            var relabelled = export.Next(store, records, "Home", "OBS");
            Assert.That(relabelled, Has.Count.EqualTo(1));
            Assert.That(relabelled[0], Does.Contain("cloud=80").And.Contain("labelled=true"));

            Assert.That(export.Next(store, records, "Home", "OBS"), Is.Empty, "nothing changed");
            Assert.That(export.Next(new object(), records, "Home", "OBS"), Is.Empty, "another profile's store starts over");
        }

        [Test]
        public void HourExport_SendsAnUnwrittenHourAgain() {
            var export = new HourExport();
            var store = new object();
            var records = new List<SkyHistoryRecord> { Labelled(At) };
            export.Next(store, records, "Home", "OBS");

            records.Add(Unlabelled(At.AddHours(1)));
            records.Add(Unlabelled(At.AddHours(2)));
            var sent = export.Next(store, records, "Home", "OBS");
            export.Forget(new[] { sent[1] });
            Assert.That(export.Next(store, records, "Home", "OBS"), Is.EqualTo(new[] { sent[1] }), "that hour only");
        }

        [Test]
        public void HourExport_IgnoresAnUnwrittenLineThatWasSuperseded() {
            var export = new HourExport();
            var store = new object();
            var records = new List<SkyHistoryRecord>();
            export.Next(store, records, "Home", "OBS");

            records.Add(Unlabelled(At));
            var before = export.Next(store, records, "Home", "OBS");
            records[0] = Labelled(At);
            export.Next(store, records, "Home", "OBS");

            export.Forget(before);
            Assert.That(export.Next(store, records, "Home", "OBS"), Is.Empty);
        }

        [Test]
        public void Calibration_CarriesTheFitAndItsCheck() {
            Assert.That(InfluxPoints.Calibration(Calibration(), Quality, "Home", "OBS", At), Is.EqualTo(
                "clearometer_calibration,host_name=OBS,profile_name=Home valid=true,status=\"Calibrated\",clear_samples=40i,overcast_samples=25i,clear_baseline=-21.5,overcast_baseline=-4,night_clear=-22,night_overcast=-4.5,night_excess=17.5,verdict=\"Good\",accuracy=0.9,tested_hours=40i,separation=17.5,separation_to_noise=5.8,clear_spread=1.5,overcast_spread=2.5 1796072400000"));
        }

        [Test]
        public void Calibration_BeforeTheCheckScoresLeavesAccuracyOut() {
            var unscored = new SkyCalibrationQuality {
                Verdict = CalibrationVerdict.NotEnoughData, TestedHours = 6, Headline = "Not enough history to check yet", Detail = "6/10 recent confident night hours"
            };
            var line = InfluxPoints.Calibration(Calibration(), unscored, "Home", "OBS", At);
            Assert.That(line, Does.EndWith("verdict=\"NotEnoughData\",tested_hours=6i 1796072400000"));
            Assert.That(line, Does.Not.Contain("accuracy="));
        }

        [Test]
        public void CalibrationExport_WritesOnlyWhenTheFitChanged() {
            var export = new CalibrationExport();
            Assert.That(export.Next(Calibration(), Quality, "Home", "OBS", At), Is.Not.Null);
            Assert.That(export.Next(Calibration(), Quality, "Home", "OBS", At.AddHours(1)), Is.Null, "the same fit an hour later");
            Assert.That(export.Next(Calibration(41), Quality, "Home", "OBS", At.AddHours(2)), Does.EndWith(" 1796079600000"));
            Assert.That(export.Next(null, null, "Home", "OBS", At), Is.Null);
        }

        [Test]
        public void CalibrationExport_WritesAnUnwrittenFitAgain() {
            var export = new CalibrationExport();
            var line = export.Next(Calibration(), Quality, "Home", "OBS", At);

            export.Forget(new[] { InfluxPoints.Hour(Labelled(At), "Home", "OBS") });
            Assert.That(export.Next(Calibration(), Quality, "Home", "OBS", At), Is.Null, "something else was not written");

            export.Forget(new[] { line });
            Assert.That(export.Next(Calibration(), Quality, "Home", "OBS", At), Is.EqualTo(line));
        }
    }

    [TestFixture]
    public class SkyPointTests {
        private static readonly DateTime At = new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

        private static SkyEvaluation Evaluation(DateTime utc, SkyState previous, SkyState state) {
            return new SkyEvaluation(utc, previous, state, SkyState.Cloudy, double.NaN, 1.2, -18.2, 4.5, 71, null, "live 1.2° above clear -> " + state);
        }

        private static IReadOnlyList<string> Next(SkyExport export, DateTime utc, SkyState previous, SkyState state) {
            return export.Next(Evaluation(utc, previous, state), Interval, "SkyTemperature", "events", "Home", "OBS");
        }

        [Test]
        public void Sky_WritesTheVerdictAndWhatItWasDecidedOn() {
            Assert.That(InfluxPoints.Sky(Evaluation(At, SkyState.Unknown, SkyState.Clear), "SkyTemperature", "Home", "OBS"),
                Is.EqualTo("clearometer_sky,host_name=OBS,profile_name=Home state=\"Clear\",excess=1.2,sky_temp=-18.2,ambient=4.5,humidity=71,forecast_state=\"Cloudy\",source=\"SkyTemperature\" 1796072400000"));
        }

        [Test]
        public void Sky_FromDeviceCloudCoverWritesThePercentInstead() {
            var cover = new SkyEvaluation(At, SkyState.Unknown, SkyState.Cloudy, SkyState.Cloudy, 50, double.NaN, -18.2, 4.5, 71, null, "live 50% -> Cloudy");
            Assert.That(InfluxPoints.Sky(cover, "CloudCover", "Home", "OBS"),
                Is.EqualTo("clearometer_sky,host_name=OBS,profile_name=Home state=\"Cloudy\",percent=50,sky_temp=-18.2,ambient=4.5,humidity=71,forecast_state=\"Cloudy\",source=\"CloudCover\" 1796072400000"));
        }

        [Test]
        public void Sky_WithoutAReadingKeepsTheStateAndTheIssue() {
            var blind = new SkyEvaluation(At, SkyState.Unknown, SkyState.Unknown, SkyState.Cloudy,
                double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, "no weather device connected", "no weather device connected");
            Assert.That(InfluxPoints.Sky(blind, "SkyTemperature", "Home", "OBS"),
                Is.EqualTo("clearometer_sky,host_name=OBS,profile_name=Home state=\"Unknown\",forecast_state=\"Cloudy\",source=\"SkyTemperature\",issue=\"no weather device connected\" 1796072400000"));
        }

        [Test]
        public void StateChanged_IsAnAnnotationWithTheReason() {
            Assert.That(InfluxPoints.SkyStateChanged("events", Evaluation(At, SkyState.Unknown, SkyState.Clear), "Home", "OBS"),
                Is.EqualTo("events,host_name=OBS,name=clearometer_sky_state,profile_name=Home title=\"Sky Clear\",text=\"Sky Unknown → Clear (live 1.2° above clear -> Clear)\" 1796072400000"));
        }

        [Test]
        public void Export_WritesOnTheIntervalAndAtOnceOnAChange() {
            var export = new SkyExport();
            Assert.That(Next(export, At, SkyState.Unknown, SkyState.Unknown), Has.Count.EqualTo(1), "the first evaluation");
            Assert.That(Next(export, At.AddSeconds(10), SkyState.Unknown, SkyState.Unknown), Is.Empty, "inside the interval");
            Assert.That(Next(export, At.AddSeconds(60), SkyState.Unknown, SkyState.Unknown), Has.Count.EqualTo(1), "the interval is up");

            var change = Next(export, At.AddSeconds(70), SkyState.Unknown, SkyState.Clear);
            Assert.That(change, Has.Count.EqualTo(2), "a change is written at once, with its annotation");
            Assert.That(change[0], Does.StartWith("clearometer_sky,"));
            Assert.That(change[1], Does.StartWith("events,host_name=OBS,name=clearometer_sky_state,"));
        }

        [Test]
        public void Export_WritesAClearPeriodWhenItEnds() {
            var export = new SkyExport();
            Next(export, At, SkyState.Unknown, SkyState.Clear);
            Assert.That(Next(export, At.AddHours(1), SkyState.Clear, SkyState.Clear), Has.None.Contain("clearometer_clear_period"), "still clear");

            var end = Next(export, At.AddHours(2).AddMinutes(14), SkyState.Clear, SkyState.Cloudy);
            Assert.That(end, Has.Count.EqualTo(3));
            Assert.That(end[2], Is.EqualTo("events,host_name=OBS,name=clearometer_clear_period,profile_name=Home title=\"Clear\",text=\"Clear for 2h 14m\",timeEnd=1796080440000i 1796072400000"));

            Assert.That(Next(export, At.AddHours(3), SkyState.Cloudy, SkyState.Overcast), Has.None.Contain("clearometer_clear_period"), "only a Clear period ends in a region");
        }
    }

    [TestFixture]
    public class ForecastPointTests {
        private static readonly DateTime At = new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc);
        private static readonly ForecastThresholds Thresholds = new ForecastThresholds(20, 20, 80, usePrecipitationProbability: true, metric: CloudCoverMetric.ModelTotal);
        private const string Target = "http://influx.local:8086/api/v2/write?bucket=nina&precision=ms";

        private static ForecastSnapshot Snapshot(DateTime fetchedUtc, double firstCloud = 10) {
            var hours = new List<ForecastHour> {
                new ForecastHour(At, firstCloud, 20, 5, 0, 40),
                new ForecastHour(At.AddHours(1), null, null),
                new ForecastHour(At.AddHours(2), 90, null)
            };
            return ForecastSnapshot.Success(fetchedUtc, "meteoswiss_icon_seamless", 46.95, 7.45, hours);
        }

        [Test]
        public void Forecast_WritesEveryHourWithDataAtItsStart() {
            var lines = InfluxPoints.Forecast(Snapshot(At), Thresholds, "Home", "OBS", LineProtocol.UnixMilliseconds(At));
            Assert.That(lines, Is.EqualTo(new[] {
                "clearometer_forecast,host_name=OBS,model=meteoswiss_icon_seamless,profile_name=Home cloud=10,cloud_low=5,cloud_mid=0,cloud_high=40,precip=20,effective=10,state=\"Clear\",metric=\"ModelTotal\",fetched=1796072400000i 1796072400000",
                "clearometer_forecast,host_name=OBS,model=meteoswiss_icon_seamless,profile_name=Home cloud=90,effective=90,state=\"Unknown\",metric=\"ModelTotal\",fetched=1796072400000i 1796079600000"
            }));
        }

        [Test]
        public void Forecast_WithoutAFetchTimeLeavesTheFieldOut() {
            var lines = InfluxPoints.Forecast(Snapshot(At), Thresholds, "Home", "OBS", null);
            Assert.That(lines, Has.Count.EqualTo(2));
            Assert.That(lines, Has.None.Contain("fetched="));
        }

        [Test]
        public void Export_WritesOnlyWhenTheForecastChanged() {
            var export = new ForecastExport();
            Assert.That(export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target), Has.Count.EqualTo(2), "first forecast");
            Assert.That(export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target), Is.Empty, "same forecast again");
            Assert.That(export.Next(Snapshot(At.AddMinutes(15)), Thresholds, "Home", "OBS", Target), Is.Empty, "refetched, unchanged");

            var changed = export.Next(Snapshot(At.AddMinutes(30), firstCloud: 60), Thresholds, "Home", "OBS", Target);
            Assert.That(changed, Has.Count.EqualTo(2), "every hour is rewritten, so they all share the new fetch time");
            Assert.That(changed, Has.All.Contain("fetched=1796074200000i"));
        }

        [Test]
        public void Export_WritesAgainForNewSettingsOrANewTarget() {
            var export = new ForecastExport();
            export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target);
            var combined = new ForecastThresholds(20, 20, 80, usePrecipitationProbability: true, metric: CloudCoverMetric.CombinedLayers);
            Assert.That(export.Next(Snapshot(At), combined, "Home", "OBS", Target), Has.Count.EqualTo(2), "another metric");
            Assert.That(export.Next(Snapshot(At), combined, "Home", "OBS", Target + "&other"), Has.Count.EqualTo(2), "another bucket");
        }

        [Test]
        public void Export_WritesAnUnwrittenForecastAgain() {
            var export = new ForecastExport();
            var lines = export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target);

            export.Forget(new[] { "clearometer_sky,host_name=OBS state=\"Clear\" 1796072400000" });
            Assert.That(export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target), Is.Empty, "something else was not written");

            export.Forget(lines);
            Assert.That(export.Next(Snapshot(At), Thresholds, "Home", "OBS", Target), Is.EqualTo(lines));
        }

        [Test]
        public void Export_IgnoresAFailedFetch() {
            var failed = ForecastSnapshot.Failure(At, "meteoswiss_icon_seamless", 46.95, 7.45, "offline");
            Assert.That(new ForecastExport().Next(failed, Thresholds, "Home", "OBS", Target), Is.Empty);
        }
    }

    [TestFixture]
    public class LineProtocolTests {
        private static readonly DateTime At = new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc);

        [Test]
        public void Point_SortsTagsTypesFieldsAndStampsMilliseconds() {
            var line = new LinePoint("clearometer_test")
                .Tag("profile_name", "Home")
                .Tag("host_name", "OBS")
                .Field("cloud", 12.5)
                .Field("samples", 42L)
                .Field("night", true)
                .Field("state", "Clear")
                .ToLine(At);
            Assert.That(line, Is.EqualTo("clearometer_test,host_name=OBS,profile_name=Home cloud=12.5,samples=42i,night=true,state=\"Clear\" 1796072400000"));
        }

        [Test]
        public void Point_EscapesWhatLineProtocolReserves() {
            var line = new LinePoint("my events,x")
                .Tag("profile name", "Site A,=1")
                .Field("text", "say \"hi\" \\ bye\nnext")
                .ToLine(At);
            Assert.That(line, Is.EqualTo("my\\ events\\,x,profile\\ name=Site\\ A\\,\\=1 text=\"say \\\"hi\\\" \\\\ bye next\" 1796072400000"));
        }

        [Test]
        public void Point_LeavesOutWhatLineProtocolCannotCarry() {
            var line = new LinePoint("m")
                .Tag("empty", string.Empty)
                .Tag("none", null)
                .Field("nan", double.NaN)
                .Field("infinite", double.PositiveInfinity)
                .Field("missing", (double?)null)
                .Field("nothing", (string)null)
                .Field("ok", 1d)
                .ToLine(At);
            Assert.That(line, Is.EqualTo("m ok=1 1796072400000"));
        }

        [Test]
        public void Point_WithoutFieldsIsNoLine() {
            Assert.That(new LinePoint("m").Tag("a", "b").ToLine(At), Is.Null);
        }

        [Test]
        public void Point_NumbersIgnoreTheCulture() {
            var previous = Thread.CurrentThread.CurrentCulture;
            try {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("fr-CH");
                Assert.That(new LinePoint("m").Field("v", 1234.5).ToLine(At), Is.EqualTo("m v=1234.5 1796072400000"));
            } finally {
                Thread.CurrentThread.CurrentCulture = previous;
            }
        }

        [Test]
        public void Point_LocalTimeIsWrittenAsUtc() {
            Assert.That(new LinePoint("m").Field("v", 1d).ToLine(At.ToLocalTime()), Is.EqualTo("m v=1 1796072400000"));
        }

        [Test]
        public void Connected_IsAnAnnotationInTheExportersShape() {
            Assert.That(InfluxPoints.Connected("events", "Home", "OBS", At),
                Is.EqualTo("events,host_name=OBS,name=clearometer_connected,profile_name=Home title=\"Clear-O-Meter\",text=\"Clear-O-Meter connected\" 1796072400000"));
        }
    }

    [TestFixture]
    public class InfluxConnectionTests {

        [TestCase(false, "http://influx:8086", "nina")]
        [TestCase(true, "", "nina")]
        [TestCase(true, "influx:8086", "nina")]
        [TestCase(true, "ftp://influx", "nina")]
        [TestCase(true, "http://influx:8086", "")]
        [TestCase(true, "http://influx:8086", "  ")]
        public void Create_NeedsAnEnabledHttpUrlAndABucket(bool enabled, string url, string bucket) {
            Assert.That(InfluxConnection.Create(enabled, url, "astro", bucket, "token"), Is.Null);
        }

        [Test]
        public void WriteUrl_CarriesOrgBucketAndPrecision() {
            var target = InfluxConnection.Create(true, " https://influx.example:8086/ ", "my org", "nina", "token");
            Assert.That(target.WriteUrl, Is.EqualTo("https://influx.example:8086/api/v2/write?org=my%20org&bucket=nina&precision=ms"));
        }

        [Test]
        public void WriteUrl_LeavesOutAnEmptyOrg() {
            var target = InfluxConnection.Create(true, "http://localhost:8181", "", "db/autogen", "");
            Assert.That(target.WriteUrl, Is.EqualTo("http://localhost:8181/api/v2/write?bucket=db%2Fautogen&precision=ms"));
        }
    }

    [TestFixture]
    public class InfluxWriterTests {
        private static readonly InfluxConnection Target = InfluxConnection.Create(true, "http://influx.local:8086/", "astro", "nina", "secret");

        private sealed record Sent(HttpMethod Method, string Uri, string Authorization, string MediaType, string Body);

        private sealed class StubHandler : HttpMessageHandler {
            private readonly Queue<Func<HttpResponseMessage>> answers;

            public StubHandler(params Func<HttpResponseMessage>[] answers) {
                this.answers = new Queue<Func<HttpResponseMessage>>(answers);
            }

            public List<Sent> Sent { get; } = new List<Sent>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                Sent.Add(new Sent(request.Method, request.RequestUri.AbsoluteUri, request.Headers.Authorization?.ToString(),
                    request.Content.Headers.ContentType?.MediaType, await request.Content.ReadAsStringAsync(cancellationToken)));
                var answer = answers.Count > 1 ? answers.Dequeue() : answers.Peek();
                return answer();
            }
        }

        private static Func<HttpResponseMessage> Answer(HttpStatusCode status, string body = "") {
            return () => new HttpResponseMessage(status) { Content = new StringContent(body) };
        }

        private static InfluxWriter Writer(StubHandler handler, InfluxConnection target) {
            return new InfluxWriter(() => target, new HttpClient(handler), runLoop: false);
        }

        private static IEnumerable<string> Lines(int count) {
            return Enumerable.Range(0, count).Select(i => $"m v={i} {i}");
        }

        [Test]
        public async Task WriteNow_PostsLineProtocolToTheV2Endpoint() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var result = await Writer(handler, Target).WriteNow(new[] { "a v=1 1", "b v=2 2" }, CancellationToken.None);
            Assert.That(result.Ok, Is.True);
            var sent = handler.Sent.Single();
            Assert.That(sent.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(sent.Uri, Is.EqualTo("http://influx.local:8086/api/v2/write?org=astro&bucket=nina&precision=ms"));
            Assert.That(sent.Authorization, Is.EqualTo("Token secret"));
            Assert.That(sent.MediaType, Is.EqualTo("text/plain"));
            Assert.That(sent.Body, Is.EqualTo("a v=1 1\nb v=2 2"));
        }

        [Test]
        public async Task WriteNow_WithoutATokenSendsNoAuthorization() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var target = InfluxConnection.Create(true, "http://localhost:8181", "", "nina", "");
            await Writer(handler, target).WriteNow(new[] { "a v=1 1" }, CancellationToken.None);
            Assert.That(handler.Sent.Single().Authorization, Is.Null);
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://localhost:8181/api/v2/write?bucket=nina&precision=ms"));
        }

        [Test]
        public async Task Flush_SendsInBatches() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var writer = Writer(handler, Target);
            writer.Enqueue(Lines(12000));
            await writer.FlushAsync(CancellationToken.None);
            Assert.That(handler.Sent.Select(s => s.Body.Split('\n').Length), Is.EqualTo(new[] { 5000, 5000, 2000 }));
            Assert.That(writer.Queued, Is.Zero);
        }

        [Test]
        public async Task Flush_KeepsTheBatchWhenTheServerIsDown() {
            var handler = new StubHandler(Answer(HttpStatusCode.ServiceUnavailable), Answer(HttpStatusCode.NoContent));
            var writer = Writer(handler, Target);
            writer.Enqueue(Lines(3));

            var failed = await writer.FlushAsync(CancellationToken.None);
            Assert.That(failed.Retry, Is.True);
            Assert.That(writer.Queued, Is.EqualTo(3));

            var written = await writer.FlushAsync(CancellationToken.None);
            Assert.That(written.Ok, Is.True);
            Assert.That(writer.Queued, Is.Zero);
            Assert.That(handler.Sent[1].Body, Is.EqualTo(handler.Sent[0].Body), "the same lines, in the same order");
        }

        [Test]
        public async Task Flush_KeepsTheBatchWhenTheNetworkFails() {
            var handler = new StubHandler(() => throw new HttpRequestException("No connection could be made"), Answer(HttpStatusCode.NoContent));
            var writer = Writer(handler, Target);
            writer.Enqueue(Lines(3));

            var failed = await writer.FlushAsync(CancellationToken.None);
            Assert.That(failed.Retry, Is.True);
            Assert.That(failed.Error, Does.Contain("No connection"));
            Assert.That(writer.Queued, Is.EqualTo(3));

            await writer.FlushAsync(CancellationToken.None);
            Assert.That(writer.Queued, Is.Zero);
        }

        [Test]
        public async Task Flush_DropsABatchTheServerRejects() {
            var handler = new StubHandler(Answer(HttpStatusCode.Unauthorized, "{\"code\":\"unauthorized\",\"message\":\"unauthorized access\"}"));
            var writer = Writer(handler, Target);
            writer.Enqueue(Lines(3));

            var result = await writer.FlushAsync(CancellationToken.None);
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Retry, Is.False);
            Assert.That(result.Error, Does.Contain("401").And.Contain("unauthorized access"));
            Assert.That(writer.Queued, Is.Zero);
            Assert.That(writer.Dropped, Is.EqualTo(3));
            Assert.That(writer.Status, Does.Contain("401").And.Contain("3 dropped"));
        }

        [Test]
        public async Task Flush_ReportsARejectedBatchAsDiscarded() {
            var writer = Writer(new StubHandler(Answer(HttpStatusCode.Unauthorized)), Target);
            var discarded = new List<string>();
            writer.Discarded += (_, lines) => discarded.AddRange(lines);
            writer.Enqueue(Lines(3));

            await writer.FlushAsync(CancellationToken.None);
            Assert.That(discarded, Is.EqualTo(Lines(3)));
        }

        [Test]
        public async Task Flush_DiscardsNothingItWillRetry() {
            var writer = Writer(new StubHandler(Answer(HttpStatusCode.ServiceUnavailable)), Target);
            var discarded = new List<string>();
            writer.Discarded += (_, lines) => discarded.AddRange(lines);
            writer.Enqueue(Lines(3));

            await writer.FlushAsync(CancellationToken.None);
            Assert.That(discarded, Is.Empty);
        }

        [Test]
        public async Task Flush_ReportsWhatWasQueuedWhenOutputWentOff() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var current = Target;
            var writer = new InfluxWriter(() => current, new HttpClient(handler), runLoop: false);
            var discarded = new List<string>();
            writer.Discarded += (_, lines) => discarded.AddRange(lines);
            writer.Enqueue(Lines(3));

            current = null;
            await writer.FlushAsync(CancellationToken.None);
            Assert.That(discarded, Is.EqualTo(Lines(3)));
            Assert.That(writer.Queued, Is.Zero);
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task Off_NothingIsQueuedOrSent() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var writer = Writer(handler, null);
            writer.Enqueue(Lines(3));
            await writer.FlushAsync(CancellationToken.None);
            var result = await writer.WriteNow(new[] { "m v=1 1" }, CancellationToken.None);
            Assert.That(writer.Queued, Is.Zero);
            Assert.That(result.Ok, Is.False);
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task Enqueue_DropsTheOldestBeyondTheCap() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var writer = Writer(handler, Target);
            writer.Enqueue(Lines(InfluxWriter.MaxQueuedLines + 10));
            Assert.That(writer.Queued, Is.EqualTo(InfluxWriter.MaxQueuedLines));
            Assert.That(writer.Dropped, Is.EqualTo(10));

            await writer.FlushAsync(CancellationToken.None);
            Assert.That(handler.Sent[0].Body, Does.StartWith("m v=10 10\n"));
        }

        [Test]
        public async Task WriteNow_SendsLargeExportsInBatchesAndStopsAtARefusal() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent), Answer(HttpStatusCode.Unauthorized), Answer(HttpStatusCode.NoContent));
            var result = await Writer(handler, Target).WriteNow(Lines(12000).ToList(), CancellationToken.None);
            Assert.That(result.Ok, Is.False);
            Assert.That(handler.Sent, Has.Count.EqualTo(2), "the third batch is not tried once the server refused the second");
            Assert.That(handler.Sent[0].Body.Split('\n'), Has.Length.EqualTo(5000));
        }

        [Test]
        public async Task WriteNow_NothingToWriteSendsNothing() {
            var handler = new StubHandler(Answer(HttpStatusCode.NoContent));
            var result = await Writer(handler, Target).WriteNow(Array.Empty<string>(), CancellationToken.None);
            Assert.That(result.Ok, Is.True);
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task Status_ReportsTheLastOutcome() {
            var writer = Writer(new StubHandler(Answer(HttpStatusCode.NoContent)), Target);
            Assert.That(writer.Status, Does.StartWith("Nothing written yet"));
            await writer.WriteNow(new[] { "m v=1 1" }, CancellationToken.None);
            Assert.That(writer.Status, Does.StartWith("Last write").And.Contain("OK"));
        }
    }
}
