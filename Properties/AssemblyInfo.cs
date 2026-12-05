using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[assembly: InternalsVisibleTo("ClearOMeter.Tests")]

[assembly: SupportedOSPlatform("windows")]

[assembly: Guid("8d08d44b-c4fe-4b51-a2c1-acb1f5c3944a")]

[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyFileVersion("0.1.0.0")]

[assembly: AssemblyTitle("Clear-O-Meter")]
[assembly: AssemblyDescription("Starts, holds and stops imaging on the state of the sky: waits for a clear cloud forecast, then images for as long as your weather station sees a clear sky.")]

[assembly: AssemblyCompany(" Carl Björk (Elveteek Sàrl)")]
[assembly: AssemblyProduct("ClearOMeter")]
[assembly: AssemblyCopyright("Copyright © 2026 Elveteek Sàrl - Carl Björk")]

[assembly: AssemblyMetadata("MinimumApplicationVersion", "3.2.0.9001")]

[assembly: AssemblyMetadata("License", "MPL-2.0")]
[assembly: AssemblyMetadata("LicenseURL", "https://www.mozilla.org/en-US/MPL/2.0/")]
[assembly: AssemblyMetadata("Repository", "https://github.com/palmito9/Nina.ClearOMeter")]
[assembly: AssemblyMetadata("ChangelogURL", "https://github.com/palmito9/Nina.ClearOMeter/blob/main/CHANGELOG.md")]
[assembly: AssemblyMetadata("Homepage", "https://elveteek.ch/nina-plugins/clear-o-meter")]

[assembly: AssemblyMetadata("Tags", "Sequencer,Weather,Forecast,Clouds,Safety,Condition")]

//[assembly: AssemblyMetadata("FeaturedImageURL", "https://github.com/palmito9/Nina.ClearOMeter/blob/main/images/ClearOMeter.png?raw=true")]
// Embedded until the repository is public. N.I.N.A. hands this string straight to an Image source, so a pack URI
// works for the installed plugin; the online plugin list resolves it without the assembly loaded, so switch to the
// GitHub URL above before publishing a manifest.
[assembly: AssemblyMetadata("FeaturedImageURL", "pack://application:,,,/NINA.Plugin.ClearOMeter;component/images/ClearOMeter.png")]
[assembly: AssemblyMetadata("ScreenshotURL", "")]
[assembly: AssemblyMetadata("AltScreenshotURL", "")]
[assembly: AssemblyMetadata("LongDescription", @"Clear-O-Meter answers two questions for your sequence: **will it be clear tonight**, and **is it clear right now**.

## Will it be clear? The forecast

An hourly cloud forecast for your site, from [Open-Meteo](https://open-meteo.com). By default the model is picked from your location (MeteoSwiss ICON-CH1/CH2 in and around Switzerland, the best local model elsewhere); you can choose another in the options.

A model gives a total cloud cover and three layers (low, mid, high). **Cloud cover to judge on** chooses which to use. *Low and mid* ignores high, thin cirrus, which a model can report as full cover while the sky is still good for imaging.

## Is it clear right now? Your weather station

Your weather device, connected in N.I.N.A.'s equipment tab (an AAG CloudWatcher for example), reads the sky. Choose to judge on its **sky temperature** or on its own **cloud cover**. The live state is only ever Clear, Cloudy or Overcast, and comes from the device alone: the forecast never overrides what the sky is doing.

Sky temperature is judged against what a clear sky reads. Set the clear and overcast temperatures by hand, or let Clear-O-Meter **calibrate**: every hour N.I.N.A. runs with the device connected, it stores the reading next to what the forecast said for that hour, learns what your sensor reads under a clear sky in any air, and judges each reading by how far above that it sits.

## Sequencer

- **Wait Until Clear Forecast** holds the sequence until the forecast shows enough clear hours, now or from the moment they start.
- **Wait Until Clear** holds it until the weather device reads Clear.
- **Loop While Clear**, **Not Clear**, **Cloudy**, **Overcast** keep a block running while the device reads that state, and stop it when it changes.
- **Notify Conditions** and **Notify Forecast** send the current conditions, or the forecast for the night, to Discord.
- **Wait for Time (Notify)** is N.I.N.A.'s Wait for Time, sending the conditions while it waits.

Notifications go to a Discord channel through a webhook you set in the options.

## Panels

**Clear-O-Meter Forecast** shows the forecast for the night with the dark hours and the clear stretches. **Clear-O-Meter Live** shows the last readings against the clear, cloudy and overcast zones.

## InfluxDB

Optionally writes the forecast, the sky verdict, the hourly history and the calibration to InfluxDB for Grafana, next to the raw weather the InfluxDB Exporter plugin writes.")]

[assembly: ComVisible(false)]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
