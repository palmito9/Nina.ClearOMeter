<p align="center">
  <img src="images/ClearOMeter.png" alt="Clear-O-Meter" width="128">
</p>

<h1 align="center">Clear-O-Meter</h1>

<p align="center">
  A plugin for <a href="https://nighttime-imaging.eu">N.I.N.A.</a> that starts, holds and stops
  imaging on the state of the sky.
</p>

<p align="center">
  <a href="LICENSE.txt"><img src="https://img.shields.io/badge/license-MPL--2.0-blue" alt="MPL-2.0"></a>
  <img src="https://img.shields.io/badge/N.I.N.A.-3.2%2B-informational" alt="N.I.N.A. 3.2+">
  <img src="https://img.shields.io/badge/.NET-8.0--windows-512bd4" alt=".NET 8.0 Windows">
</p>

---

Clear-O-Meter answers two questions for your sequence: **will it be clear tonight**, and
**is it clear right now**.

It waits for a clear cloud forecast, then images for as long as your weather station reads a
clear sky. Both answers are available to the sequencer, to the notification instructions, and to
two panels you can dock anywhere in N.I.N.A.

## Requirements

| | |
|---|---|
| N.I.N.A. | 3.2 or later (minimum application version `3.2.0.9001`) |
| Platform | Windows, .NET 8 |
| Weather device | Optional, but needed for every *live sky* feature. Any device N.I.N.A. connects in its equipment tab that reports sky temperature or cloud cover — an AAG CloudWatcher, for example |
| Discord | Only for the notification instructions: a webhook URL for the channel to post to, set under **Plugins → Clear-O-Meter** |
| InfluxDB | Optional, for the InfluxDB output: InfluxDB 2.x or Cloud, or InfluxDB 3 or 1.8+ through their v2-compatible write endpoint |
| Internet | For the forecast, from [Open-Meteo](https://open-meteo.com). No account and no API key |

The forecast works on its own, with no weather device connected. The live sky works on its own,
with no internet — except that calibration needs the forecast to label its readings.

## Installing

Install it from N.I.N.A.'s plugin list: under **Plugins**, pick Clear-O-Meter from the available
plugins, install it and restart N.I.N.A.

To install by hand instead, from a [release](https://github.com/palmito9/Nina.ClearOMeter/releases)
or your own [build](#building-from-source):

1. Close N.I.N.A.
2. Copy `NINA.Plugin.ClearOMeter.dll` (and its `.pdb`, if you want line numbers in logs) into
   `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Clear-O-Meter\`.
3. Start N.I.N.A. The plugin appears under **Plugins → Clear-O-Meter**, where all of its options
   live.

## Will it be clear? The forecast

An hourly cloud forecast for your site, from Open-Meteo. By default the model is picked from your
location — MeteoSwiss ICON-CH1/CH2 in and around Switzerland, Open-Meteo's best local model
elsewhere — or pick from 26 named models, from global ones (ECMWF IFS, NOAA GFS, DWD ICON) to
high-resolution regional ones (MeteoSwiss ICON-CH1 at 1 km, UK Met Office at 2 km, KNMI Harmonie,
DMI Harmonie, Meteo-France AROME, ECCC GEM, JMA), with *Best match (per location)* as a further
option alongside *Automatic*.

A model reports a total cloud cover *and* three separate layers — low, mid and high. These do not
agree: the total is not the combination of the layers, and has been seen reporting cloud with all
three layers at zero. **Cloud cover to judge on** decides which number the plugin believes:

| Option | What it uses |
|---|---|
| Low and mid, half of high | Low and mid in full, cirrus at half — the default |
| Low, half of mid, a tenth of high | The weights a sky-temperature sensor actually measures |
| Combined layers | `1-(1-low)(1-mid)(1-high)`, the layers assuming they overlap at random |
| Model total | `cloud_cover` exactly as the model serves it |
| Low and mid | Ignores high, thin cirrus entirely |
| Low only / Mid only / High only | A single layer |

High, thin cirrus is the reason this choice exists: a model can report it as full cover while the
sky is still perfectly good for imaging.

An hour counts as clear when cloud cover is at or below **Max cloud cover** (default 20%) and
precipitation probability is at or below **Max precipitation probability** (default 20%). A few
models serve cloud cover but return precipitation probability as `null` for every hour; for those
the variable is not requested and the precipitation threshold is simply not applied, rather than
failing closed and leaving the forecast permanently "not clear".

## Is it clear right now? Your weather station

Your weather device, connected in N.I.N.A.'s equipment tab, reads the sky. Choose to judge on its
**sky temperature** or on its own **cloud cover**. The live state is only ever **Clear**,
**Cloudy**, **Overcast** or **Unknown**, and it comes from the device alone: the forecast never
overrides what the sky is doing, because the sensor measures your sky while the model forecasts a
grid cell.

An **agreement count** (default 3) keeps the state honest. A change between two known states is
only published after it has been seen on that many consecutive evaluations, so a sensor sitting
near a threshold does not flap between Clear and Cloudy. Losing the reading, and getting it back,
are published immediately in both directions — a loop must end without delay when the data goes
away.

### Calibration

Sky temperature needs a reference before it says anything about cloud. Set one by hand — clear
at or below −5 °C, overcast at or above 0 °C by default — or let Clear-O-Meter **calibrate** it
for you.

Every hour N.I.N.A. runs with the device connected, the readings are aggregated into one hourly
record and later labelled with what the forecast said the cloud cover was for that hour, every
layer of it. An hour is kept when it has enough coverage and no rain was reported. From that
history the plugin learns what your sensor reads under a clear sky and under an overcast one. The
labels weigh the layers the way the sensor sees them — low cloud in full, mid at half, high at a
tenth — whichever metric the forecast is judged on.

The fit is more careful than two thresholds:

- The reading drifts colder as the sun climbs — by around 6 °C at midsummer noon — and the drift
  differs between a clear sky and an overcast one, so it cannot be removed with a single offset.
  Night, twilight, low sun and high sun are therefore fitted **separately**.
- A clear sky's reading depends on how much water is in the air, so the clear baseline is fitted
  as a plane in dew point and ambient temperature rather than as a constant.

A reading is then judged by how far it sits above what a clear sky reads in the air of the moment:
up to 4.5 °C above is **Clear**, from 8 °C or half the way to an overcast sky — whichever is the
larger — **Overcast**, and **Cloudy** in between. The limits are in degrees rather than a share of
the way to overcast because how far a clear sky scatters around its baseline belongs to the sensor,
while how far away overcast sits changes with the cloud and the season. Once the sky is in a state,
a reading has to cross the limit by a further 0.5 °C to leave it, so a sky sitting right on a limit
does not flap.

Calibration is also **judged**, not just produced. The check replays the newest 30% of your
history the way the plugin lived through it: each day is read by the calibration as it stood when
that day began, fitted only on the hours before it — scoring a fit on hours it was trained on
would flatter it. Only night hours the forecast was confident about are scored: clear at or below
20% on the sensor's weights, overcast at or above 80%, whatever thresholds you image by, so a
part-cloudy hour that reads Cloudy is not counted as a miss. Two numbers decide the verdict:

- **Accuracy** — the share of those hours the live rule reads as the forecast did: Clear, or
  Overcast. Good at 85%, fair at 70%.
- **Separation to noise** — how far above clear an overcast sky sits, compared with how far
  readings scatter around their own level. A wide gap with tight scatter classifies reliably; a
  narrow gap buried in noise does not. Good at 4, fair at 2.5.

The verdict is reported as **Not enough data**, **Poor**, **Fair** or **Good** next to a
calibration chart showing the anchors, the baselines and the hours the fit did not use; the
numbers behind it go to InfluxDB with the calibration. Producing a mapping needs far fewer anchors
than calling one good: the two questions — *can it fit* and *is it worth trusting yet* — get two
separate bars.

![The Live sky options with sky temperature as the source, the calibration, its quality and the chart of every recorded hour](images/ClearOMeter_LiveSky.png)

## Sequencer

Everything below appears in the sequencer under the **Clear-O-Meter** category.

| Instruction | What it does |
|---|---|
| **Wait Until Clear Forecast** | Waits until the forecast has at least N consecutive clear hours within the chosen window. It can finish as soon as that clear run appears anywhere in the forecast, or hold until the run actually starts, plus or minus an offset |
| **Wait Until Clear** | Waits until the weather device reads Clear |
| **Loop While Clear** | Loops while the weather device reads Clear |
| **Loop While Not Clear** | Loops while it reads anything but Clear, including unknown |
| **Loop While Cloudy** | Loops while it reads Cloudy |
| **Loop While Overcast** | Loops while it reads Overcast |
| **Notify Conditions** | Sends the current sky and weather conditions to Discord |
| **Notify Forecast** | Sends the cloud forecast for the coming night to Discord |
| **Wait for Time (Notify)** | N.I.N.A.'s own Wait For Time, sending the conditions to Discord while it waits |

The three waiting instructions report as they go rather than sitting silent, at the interval you
set under Notifications — 15 minutes by default, 30 seconds at the shortest — and can send the
forecast when they finish waiting.

## Panels

Two dockable panels, both available from N.I.N.A.'s panel list:

- **Clear-O-Meter Forecast** — the forecast for the night, with the dark hours shaded and the
  clear stretches marked. The length is configurable, 2 days by default.
- **Clear-O-Meter Live** — the last readings plotted against the clear, cloudy and overcast zones.

The forecast chart is also available inside the sequencer, next to the instructions that use it.

## InfluxDB

Optionally, Clear-O-Meter writes what it works out — the forecast, its verdict on the live sky, the
hourly history the calibration learns from, and the calibration itself — to InfluxDB, for Grafana.
Raw weather readings are left to the
[InfluxDB Exporter](https://github.com/daleghent/nina-influxdb-exporter) plugin. Both use the tags
`profile_name` and `host_name` — turn them on in the Exporter's options — and the same `events`
measurement for annotations, so one dashboard can show both.

Points go to `/api/v2/write` as line protocol: natively on InfluxDB 2.x and Cloud, and through the
v2-compatible endpoint on InfluxDB 3 and 1.8+. For InfluxDB 3 the bucket is the database and the
organization stays empty; for 1.8 the bucket is `database/retention-policy` and the token
`username:password`. Writes go through a background queue that retries while the server is
unreachable and never holds up a sequence. **Test** writes a "Clear-O-Meter connected"
annotation, and **Export history** sends every recorded hour and the current calibration.

| Measurement | One point per | Tags | Fields |
|---|---|---|---|
| `clearometer_forecast` | Forecast hour, at its start | `profile_name`, `host_name`, `model` | `cloud`, `cloud_low`, `cloud_mid`, `cloud_high`, `precip`, `effective`, `state`, `metric`, `fetched` |
| `clearometer_sky` | Live-sky evaluation: every 60 s by default, and at once on a change | `profile_name`, `host_name` | `state`, `percent` (device cloud cover), `excess` (degrees above a clear sky, when calibrated), `sky_temp`, `ambient`, `humidity`, `forecast_state`, `source`, `issue` |
| `clearometer_hour` | Recorded hour, at its start | `profile_name`, `host_name` | `sky_temp`, `ambient`, `humidity`, `samples`, `sun_altitude`, `night`, `model`, `cloud`, `cloud_low`, `cloud_mid`, `cloud_high`, `model_cloud`, `labelled` |
| `clearometer_calibration` | Change in the fit | `profile_name`, `host_name` | `valid`, `status`, `clear_samples`, `overcast_samples`, `clear_baseline`, `overcast_baseline`, `night_clear`, `night_overcast`, `night_excess` and the same for `twilight`, `low_sun` and `high_sun`, `verdict`, `accuracy`, `tested_hours`, `separation`, `separation_to_noise`, `clear_spread`, `overcast_spread` |
| `events` | Sky-state change (`name` is `clearometer_sky_state`) or Clear period (`clearometer_clear_period`) | `name`, `profile_name`, `host_name` | `title`, `text`, and `timeEnd` in milliseconds for a period |

A forecast hour is a single point, overwritten whenever a newer forecast changes it, so the latest
forecast always wins and past hours settle on the shortest-range forecast made for them — the one
worth holding against your sensor. Each write rewrites every hour of the forecast with one
`fetched` time, so the current forecast is the set of points with the latest `fetched`; an older
one marks an hour the latest forecast no longer covers. `effective` and `state` follow the cloud
metric and thresholds set when they were written, and the raw layers are there to recompute from.
In SQL, on InfluxDB 3:

```sql
SELECT time, effective, state
FROM clearometer_forecast
WHERE profile_name = 'Home'
  AND fetched = (SELECT max(fetched) FROM clearometer_forecast WHERE profile_name = 'Home')
ORDER BY time
```

Clear periods as a Grafana annotation query, in InfluxQL:

```sql
SELECT "text", "timeEnd" FROM "events" WHERE $timeFilter AND "name" = 'clearometer_clear_period'
```

The recorded history is sent as it changes: hours that finish, or get their forecast label, after
N.I.N.A. starts go out on their own, and **Export history** sends the rest. A Clear period still
open when N.I.N.A. closes is not written, since it has no end yet.

## Options

All settings live under **Plugins → Clear-O-Meter** and are stored **per N.I.N.A. profile**, so
two sites in two profiles keep their own thresholds, their own calibration and their own history.

| Group | Covers |
|---|---|
| **Site** | Latitude, longitude and elevation from the active profile, or entered by hand |
| **Forecast (Open-Meteo)** | Model, cloud metric, max cloud cover, max precipitation probability, overcast threshold, minimum clear hours, chart length |
| **Dark time** | Which twilight counts as dark — civil, nautical or astronomical |
| **Notifications** | On/off, Discord and its webhook URL (stored encrypted for your Windows user), reporting interval |
| **InfluxDB** | On/off, server URL, token (stored encrypted for your Windows user), organization, bucket, events measurement, live-sky interval, and the Test and Export history buttons |
| **Live sky** | Source (none, cloud cover, sky temperature), weather-device auto-connect, the manual clear/overcast temperatures, calibration on or off, and the agreement count |

Recorded sky history is kept as CSV, per profile, in N.I.N.A.'s application data folder under
`Clear-O-Meter\<profile-id>\sky-history.csv`, capped at 20 000 hourly records. Deleting that file
discards the calibration history and nothing else.

## Building from source

```bash
git clone https://github.com/palmito9/Nina.ClearOMeter.git
```

```bash
dotnet build ClearOMeter.sln -c Release
```

Dependencies come from NuGet: `NINA.Plugin` 3.2.0.9001, `OxyPlot.Wpf` 2.2.0 and
`OxyPlot.Contrib.Wpf` 2.1.2 — the same OxyPlot versions N.I.N.A. 3.2 itself ships, so the plugin
binds to the assemblies already in its folder.

A post-build step copies the built DLL straight into
`%LOCALAPPDATA%\NINA\Plugins\3.0.0\Clear-O-Meter\`, so a build deploys the plugin. If N.I.N.A. is
running it holds a lock on the deployed DLL and the copy fails with a build **warning** —
deliberately a warning and not silence, so you notice you are still running the old plugin. To
build without deploying, point the copy somewhere else with `-p:LOCALAPPDATA=<folder>`; the step
is an MSBuild target, so `-p:PostBuildEvent=` does not turn it off.

### Tests

```bash
dotnet test ClearOMeter.sln -c Release
```

333 NUnit tests over the calibration fit and its quality check, forecast parsing and evaluation,
the charts, the reports, the Discord and InfluxDB output and every sequencer instruction. Several
fixtures run against recorded sky history in `ClearOMeter.Tests/Data/`, including a four-month and
a multi-year set, so the calibration is judged against real readings rather than only synthetic
ones.

## License

[Mozilla Public License 2.0](LICENSE.txt) — Copyright © 2026 Elveteek Sàrl, Carl Björk.
