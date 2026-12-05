# Changelog

## 1.0.0.0

First release.

- **Forecast** — an hourly cloud forecast for your site from Open-Meteo, with no account or API
  key. The model is picked from your location or chosen from 26 named ones, and the forecast is
  judged on the cloud cover you choose to trust: the model total, a single layer, or the layers
  weighted, with high cirrus at half by default.
- **Live sky** — Clear, Cloudy or Overcast from your weather device, read from its sky temperature
  or from its own cloud cover. Sky temperature is judged by how far it sits above what a clear sky
  reads in the air of the moment: up to 4.5 °C above is Clear, from 8 °C or half the way to an
  overcast sky is Overcast, and a reading has to cross a limit by a further 0.5 °C to change the
  state.
- **Calibration** — learns what your sensor reads under a clear and an overcast sky from every hour
  N.I.N.A. runs with the device connected, labelled with the forecast for that hour and fitted
  separately for night, twilight, low sun and high sun. It is graded Not enough data, Poor, Fair
  or Good by replaying your own history. Manual thresholds remain available.
- **Sequencer** — Wait Until Clear Forecast, Wait Until Clear, Loop While Clear, Loop While Not
  Clear, Loop While Cloudy, Loop While Overcast, Notify Conditions, Notify Forecast and Wait for
  Time (Notify).
- **Discord** — the conditions and the forecast, sent to a channel through a webhook.
- **Panels** — Clear-O-Meter Forecast and Clear-O-Meter Live, and the forecast chart inside the
  sequencer.
- **InfluxDB** — optional output of the forecast, the live verdict, the hourly history and the
  calibration, for Grafana, alongside the InfluxDB Exporter plugin.
- Runs on N.I.N.A. 3.2 (3.2.0.9001 or later) and on the current 3.3 nightlies.
