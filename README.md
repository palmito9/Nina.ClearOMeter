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
| Ground Station | Only for the notification instructions. Install and configure that plugin there; Clear-O-Meter never asks for webhooks or tokens of its own |
| Internet | For the forecast, from [Open-Meteo](https://open-meteo.com). No account and no API key |

The forecast works on its own, with no weather device connected. The live sky works on its own,
with no internet — except that calibration needs the forecast to label its readings.

## Installing

This is version `0.1.0.0` and is not yet published to N.I.N.A.'s plugin list, so install it by
hand or [build it from source](#building-from-source):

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
**Cloudy**, **Overcast** or **Unknown**, and by default it comes from the device alone: the
forecast never overrides what the sky is doing. There is an opt-in setting if you want the
forecast to have a say; it is off by default, because the sensor measures your sky while the model
forecasts a grid cell.

Two details keep the state honest:

- **Agreement count** (default 3). A change between two known states is only published after it
  has been seen on that many consecutive evaluations, so a sensor sitting near a threshold does
  not flap between Clear and Cloudy. Losing the reading, and getting it back, are published
  immediately in both directions — a loop must end without delay when the data goes away.
- **A borderline margin** of 10% around each threshold, so a reading that only just decided a
  verdict is reported as the near thing it was rather than as a confident call.

### Calibration

Sky temperature needs a scale before it becomes a cloud percentage. Set one by hand — clear at
−5 °C, overcast at 0 °C by default — or let Clear-O-Meter **calibrate** it for you.

Every hour N.I.N.A. runs with the device connected, the readings are aggregated into one hourly
record and later labelled with what the forecast said the cloud cover was for that hour, every
layer of it. An hour is kept when it has enough coverage and no rain was reported. From that
history the plugin learns what your sensor reads under a clear sky and under an overcast one.

The fit is more careful than two thresholds:

- The reading drifts colder as the sun climbs — by around 6 °C at midsummer noon — and the drift
  differs between a clear sky and an overcast one, so it cannot be removed with a single offset.
  Night, twilight, low sun and high sun are therefore fitted **separately**.
- A clear sky's reading depends on how much water is in the air, so the clear baseline is fitted
  as a plane in dew point and ambient temperature rather than as a constant.

Calibration is also **judged**, not just produced. The fit is recomputed on the older 70% of your
history and then used to classify the newer 30%, which it has never seen — scoring a fit on its
own training data would flatter it. Two numbers decide the verdict:

- **Accuracy** — the share of held-out hours put on the right side of the clear/overcast
  thresholds. Good at 85%, fair at 70%.
- **Separation to noise** — how far apart the two baselines sit compared with the scatter around
  them. A wide gap with tight scatter classifies reliably; a narrow gap buried in noise does not.
  Good at 4, fair at 2.5.

The verdict is reported as **Not enough data**, **Poor**, **Fair** or **Good**, with the numbers
behind it, and a calibration chart showing the anchors, the baselines and the hours the fit did
not use. Producing a mapping needs far fewer anchors than calling one good: the two questions —
*can it fit* and *is it worth trusting yet* — get two separate bars.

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
| **Notify Conditions** | Sends the current sky and weather conditions through Ground Station |
| **Notify Forecast** | Sends the cloud forecast for the coming night through Ground Station |
| **Wait for Time (Notify)** | N.I.N.A.'s own Wait For Time, sending the conditions through Ground Station while it waits |

The three waiting instructions report as they go rather than sitting silent, at the interval you
set under Notifications — 15 minutes by default, 30 seconds at the shortest — and can send the
forecast when they finish waiting.

## Panels

Two dockable panels, both available from N.I.N.A.'s panel list:

- **Clear-O-Meter Forecast** — the forecast for the night, with the dark hours shaded and the
  clear stretches marked. The length is configurable, 2 days by default.
- **Clear-O-Meter Live** — the last readings plotted against the clear, cloudy and overcast zones.

The forecast chart is also available inside the sequencer, next to the instructions that use it.

## Options

All settings live under **Plugins → Clear-O-Meter** and are stored **per N.I.N.A. profile**, so
two sites in two profiles keep their own thresholds, their own calibration and their own history.

| Group | Covers |
|---|---|
| **Site** | Latitude, longitude and elevation from the active profile, or entered by hand |
| **Forecast (Open-Meteo)** | Model, cloud metric, max cloud cover, max precipitation probability, overcast threshold, minimum clear hours, chart length |
| **Dark time** | Which twilight counts as dark — civil, nautical or astronomical |
| **Notifications** | On/off, Discord and Telegram channels, reporting interval |
| **Live sky** | Source (none, cloud cover, sky temperature), weather-device auto-connect, the manual clear/overcast temperatures, calibration on or off, and the agreement count |

Recorded sky history is kept as CSV, per profile, in N.I.N.A.'s application data folder under
`Clear-O-Meter\<profile-id>\sky-history.csv`, capped at 20 000 hourly records. Deleting that file
discards the calibration history and nothing else.

## Building from source

```bash
git clone https://git.elveteek.ch/astro/clear-o-meter.git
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
deliberately a warning and not silence, so you notice you are still running the old plugin. Pass
`-p:PostBuildEvent=` to skip the deployment entirely.

### Tests

```bash
dotnet test ClearOMeter.sln -c Release
```

235 NUnit tests over the calibration fit and its quality check, forecast parsing and evaluation,
the charts, the reports and every sequencer instruction. Several fixtures run against recorded sky
history in `ClearOMeter.Tests/Data/`, including a four-month and a multi-year set, so the
calibration is judged against real readings rather than only synthetic ones.

## License

[Mozilla Public License 2.0](LICENSE.txt) — Copyright © 2026 Elveteek Sàrl, Carl Björk.
