using NINA.Equipment.Equipment.MyWeatherData;
using NINA.Equipment.Interfaces.Mediator;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Sky {

    public sealed class SkySample {
        public DateTime Utc { get; init; }
        public double Sky { get; init; } = double.NaN;
        public double Ambient { get; init; } = double.NaN;
        public double CloudCover { get; init; } = double.NaN;
        public double Humidity { get; init; } = double.NaN;
        public double RainRate { get; init; } = double.NaN;
    }

    public sealed class LiveSkyReading {
        public bool Available { get; init; }
        public string Issue { get; init; }
        public int SampleCount { get; init; }
        public double Sky { get; init; } = double.NaN;
        public double Ambient { get; init; } = double.NaN;
        public double CloudCover { get; init; } = double.NaN;
        public double Humidity { get; init; } = double.NaN;
    }

    public sealed class LiveSkyMonitor : IWeatherDataConsumer {
        // Floor only: the real cadence is N.I.N.A.'s device polling interval, so every pushed reading is kept.
        public static readonly TimeSpan MinimumSampleInterval = TimeSpan.FromSeconds(1);
        // Long enough that the chart's past window can be drawn from live samples; ~1000 samples at one per 10s.
        // Long enough to cover a whole session, so the live trace on the options chart runs back as far as the
        // chart shows rather than stopping partway. At one sample per polling interval this is a few thousand
        // small structs.
        public static readonly TimeSpan Retention = TimeSpan.FromHours(24);
        public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan SmoothingWindow = TimeSpan.FromMinutes(5);

        private readonly IWeatherDataMediator weatherDataMediator;
        private readonly Func<TimeSpan> sampleInterval;
        private readonly object lockObj = new object();
        private readonly List<SkySample> samples = new List<SkySample>();
        private bool connected;

        public LiveSkyMonitor(IWeatherDataMediator weatherDataMediator, Func<TimeSpan> sampleInterval) {
            this.weatherDataMediator = weatherDataMediator;
            this.sampleInterval = sampleInterval;
            weatherDataMediator.RegisterConsumer(this);
        }

        public event EventHandler<SkySample> SampleAdded;

        public bool Connected => connected;

        public void UpdateDeviceInfo(WeatherDataInfo deviceInfo) {
            connected = deviceInfo?.Connected == true;
            if (!connected) {
                return;
            }
            var now = DateTime.UtcNow;
            var sample = new SkySample {
                Utc = now,
                Sky = deviceInfo.SkyTemperature,
                Ambient = deviceInfo.Temperature,
                CloudCover = deviceInfo.CloudCover,
                Humidity = deviceInfo.Humidity,
                RainRate = deviceInfo.RainRate
            };
            lock (lockObj) {
                var minimumGap = sampleInterval?.Invoke() ?? MinimumSampleInterval;
                if (minimumGap < MinimumSampleInterval) {
                    minimumGap = MinimumSampleInterval;
                }
                if (samples.Count > 0 && now - samples[^1].Utc < minimumGap) {
                    return;
                }
                samples.Add(sample);
                samples.RemoveAll(s => now - s.Utc > Retention);
            }
            SampleAdded?.Invoke(this, sample);
        }

        // Every retained sample, for drawing the live line on the chart.
        public IReadOnlyList<SkySample> Snapshot() {
            lock (lockObj) {
                return samples.ToList();
            }
        }

        // Medians over the smoothing window. Cloud cover uses the lower median so that discrete device values
        // (e.g. AAG 0/50/100) are never averaged into an intermediate value.
        public LiveSkyReading GetReading(DateTime utcNow) {
            if (!connected) {
                return new LiveSkyReading { Available = false, Issue = "Weather device not connected" };
            }
            List<SkySample> window;
            lock (lockObj) {
                window = samples.Where(s => utcNow - s.Utc <= SmoothingWindow).ToList();
            }
            if (window.Count == 0 || utcNow - window[^1].Utc > StaleAfter) {
                // No samples yet - this happens right after start-up or right after the device connects, because
                // samples only arrive when N.I.N.A. pushes an update. Fall back to the mediator's current values so
                // the state does not stay Unknown until the first push; smoothing starts once samples accumulate.
                var info = weatherDataMediator.GetInfo();
                if (info?.Connected == true && !double.IsNaN(info.SkyTemperature)) {
                    return new LiveSkyReading {
                        Available = true,
                        SampleCount = 0,
                        Sky = info.SkyTemperature,
                        Ambient = info.Temperature,
                        Humidity = info.Humidity,
                        CloudCover = info.CloudCover
                    };
                }
                return new LiveSkyReading { Available = false, Issue = "No recent weather data" };
            }
            return new LiveSkyReading {
                Available = true,
                SampleCount = window.Count,
                Sky = Median(window.Select(s => s.Sky)),
                Ambient = Median(window.Select(s => s.Ambient)),
                Humidity = Median(window.Select(s => s.Humidity)),
                CloudCover = LowerMedian(window.Select(s => s.CloudCover))
            };
        }

        public static double Median(IEnumerable<double> values) {
            var finite = values.Where(v => !double.IsNaN(v)).ToList();
            return finite.Count == 0 ? double.NaN : SkyCalibration.Median(finite);
        }

        public static double LowerMedian(IEnumerable<double> values) {
            var finite = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToList();
            return finite.Count == 0 ? double.NaN : finite[(finite.Count - 1) / 2];
        }

        public void Dispose() {
            weatherDataMediator.RemoveConsumer(this);
        }
    }
}
