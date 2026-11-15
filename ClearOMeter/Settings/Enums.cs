namespace NINA.Plugin.ClearOMeter.Settings {

    public enum TwilightDefinition {
        Civil,
        Nautical,
        Astronomical
    }

    public enum LiveSkySource {
        None,
        CloudCover,
        SkyTemperature
    }

    // Which cloud-cover number the forecast is judged on. The model's own total is not the combination of its three
    // layer fields, and has been seen reporting cloud with every layer at zero.
    public enum CloudCoverMetric {
        LowMidHalfHigh,   // low and mid in full, cirrus at half: the long-standing default
        LowHalfMidTenthHigh, // low in full, mid at half, cirrus at a tenth: the weights the sensor measures
        CombinedLayers,   // 1-(1-low)(1-mid)(1-high): the layers, assuming they overlap at random
        ModelTotal,       // cloud_cover as served by the model
        LowAndMid,        // ignores cirrus entirely
        LowOnly,          // cloud_cover_low
        MidOnly,          // cloud_cover_mid
        HighOnly          // cloud_cover_high
    }

    // When a Wait Until Clear Forecast instruction is allowed to finish.
    public enum WaitUntil {
        ForecastClear,      // as soon as the forecast contains the required clear run
        ForecastClearTime   // not until that clear run actually starts, plus or minus an offset
    }

    public enum SkyState {
        Unknown,
        Clear,
        Cloudy,
        Overcast
    }
}
