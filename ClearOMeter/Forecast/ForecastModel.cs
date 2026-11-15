using NINA.Plugin.ClearOMeter.Settings;
using System.Collections.Generic;
using System.Linq;

namespace NINA.Plugin.ClearOMeter.Forecast {

    // An Open-Meteo model that can be used for the forecast.
    //
    // SupportsPrecipitationProbability is not cosmetic: several regional models (Meteo-France AROME, UK Met Office,
    // ARPAE ICON-2I) serve cloud_cover but return precipitation_probability as null for every hour. Because a missing
    // value fails closed, using such a model without knowing would keep the forecast permanently "not clear".
    // For those models the variable is not requested at all and the precipitation threshold is simply not applied.
    public sealed record ForecastModel(string Id, string DisplayName, bool SupportsPrecipitationProbability) {
        public const string AutoId = "auto";

        public override string ToString() => DisplayName;
    }

    // One entry in the chart's period list: a number of days and the words for it.
    public sealed record ForecastPeriod(int Days, string Label) {
        public override string ToString() => Label;
    }

    // One entry in the cloud metric list: the setting and the words for it.
    public sealed record CloudMetricOption(CloudCoverMetric Metric, string Label) {
        public override string ToString() => Label;

        public static readonly IReadOnlyList<CloudMetricOption> All = new List<CloudMetricOption> {
            new CloudMetricOption(CloudCoverMetric.LowMidHalfHigh, "Low and mid, half of high"),
            new CloudMetricOption(CloudCoverMetric.LowHalfMidTenthHigh, "Low, half of mid, a tenth of high"),
            new CloudMetricOption(CloudCoverMetric.CombinedLayers, "Combined layers"),
            new CloudMetricOption(CloudCoverMetric.ModelTotal, "Model total"),
            new CloudMetricOption(CloudCoverMetric.LowAndMid, "Low and mid"),
            new CloudMetricOption(CloudCoverMetric.LowOnly, "Low only"),
            new CloudMetricOption(CloudCoverMetric.MidOnly, "Mid only"),
            new CloudMetricOption(CloudCoverMetric.HighOnly, "High only")
        };
    }

    public static class ForecastModels {

        // Switzerland and the immediate Alpine surroundings, where the MeteoSwiss ICON-CH1/CH2 domain applies.
        public const double SwissLatMin = 45.4;
        public const double SwissLatMax = 48.0;
        public const double SwissLonMin = 5.5;
        public const double SwissLonMax = 11.0;

        public static readonly ForecastModel Auto = new ForecastModel(ForecastModel.AutoId, "Automatic (from site)", true);
        public static readonly ForecastModel BestMatch = new ForecastModel("best_match", "Best match (per location)", true);
        public static readonly ForecastModel MeteoSwiss = new ForecastModel("meteoswiss_icon_seamless", "MeteoSwiss ICON-CH1/CH2", true);

        // Ordered as shown in the options page.
        public static readonly IReadOnlyList<ForecastModel> All = new List<ForecastModel> {
            Auto,
            BestMatch,
            MeteoSwiss,
            new ForecastModel("meteoswiss_icon_ch1", "MeteoSwiss ICON-CH1 (CH, 1 km)", true),
            new ForecastModel("meteoswiss_icon_ch2", "MeteoSwiss ICON-CH2 (CH, 2 km)", true),
            new ForecastModel("dwd_icon_seamless", "DWD ICON (DE / Europe)", true),
            new ForecastModel("dwd_icon_d2", "DWD ICON-D2 (DE, 2 km)", true),
            new ForecastModel("dwd_icon_eu", "DWD ICON-EU (Europe, 7 km)", true),
            new ForecastModel("dwd_icon", "DWD ICON global (11 km)", true),
            new ForecastModel("knmi_seamless", "KNMI Harmonie (NL / BE)", true),
            new ForecastModel("knmi_harmonie_arome_europe", "KNMI Harmonie AROME Europe (cloud only)", false),
            new ForecastModel("dmi_seamless", "DMI Harmonie (Nordics)", true),
            new ForecastModel("dmi_harmonie_arome_europe", "DMI Harmonie AROME Europe (cloud only)", false),
            new ForecastModel("metno_seamless", "MET Norway Nordic", true),
            new ForecastModel("ecmwf_ifs025", "ECMWF IFS 0.25°", true),
            new ForecastModel("ecmwf_aifs025_single", "ECMWF AIFS 0.25° (AI, cloud only)", false),
            new ForecastModel("gfs_seamless", "NOAA GFS", true),
            new ForecastModel("gfs_global", "NOAA GFS global (13 km)", true),
            new ForecastModel("gem_seamless", "ECCC GEM (Canada)", true),
            new ForecastModel("jma_seamless", "JMA (Japan, cloud only)", false),
            new ForecastModel("cma_grapes_global", "CMA GRAPES global (cloud only)", false),
            new ForecastModel("meteofrance_seamless", "Meteo-France (cloud only)", false),
            new ForecastModel("meteofrance_arpege_europe", "Meteo-France ARPEGE Europe (cloud only)", false),
            new ForecastModel("meteofrance_arome_france_hd", "Meteo-France AROME France HD (layers only)", false),
            new ForecastModel("ukmo_seamless", "UK Met Office", true),
            new ForecastModel("ukmo_global_deterministic_10km", "UK Met Office global (10 km)", true),
            new ForecastModel("ukmo_uk_deterministic_2km", "UK Met Office UK (2 km)", true),
            new ForecastModel("italia_meteo_arpae_icon_2i", "ARPAE ICON-2I IT (cloud only)", false)
        };

        // Auto: the MeteoSwiss seamless model inside its domain (the prototype's model), best_match everywhere else.
        // best_match already selects the best regional model per location server-side and always serves
        // precipitation probability, which the regional models above do not all do.
        public static ForecastModel Resolve(string configuredId, SiteLocation site) {
            if (!string.IsNullOrEmpty(configuredId) && configuredId != ForecastModel.AutoId) {
                var configured = All.FirstOrDefault(m => m.Id == configuredId);
                if (configured != null) {
                    return configured;
                }
            }
            return IsSwissDomain(site) ? MeteoSwiss : BestMatch;
        }

        public static bool IsSwissDomain(SiteLocation site) {
            return site.Latitude >= SwissLatMin && site.Latitude <= SwissLatMax
                && site.Longitude >= SwissLonMin && site.Longitude <= SwissLonMax;
        }
    }
}
