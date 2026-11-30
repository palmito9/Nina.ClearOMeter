using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace NINA.Plugin.ClearOMeter.Influx {

    public sealed class LinePoint {
        private readonly string measurement;
        private readonly SortedDictionary<string, string> tags = new SortedDictionary<string, string>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, string>> fields = new List<KeyValuePair<string, string>>();

        public LinePoint(string measurement) {
            if (string.IsNullOrWhiteSpace(measurement)) {
                throw new ArgumentException("A point needs a measurement", nameof(measurement));
            }
            this.measurement = measurement;
        }

        public LinePoint Tag(string key, string value) {
            if (!string.IsNullOrEmpty(value)) {
                tags[key] = value;
            }
            return this;
        }

        public LinePoint Field(string key, double value) {
            if (!double.IsNaN(value) && !double.IsInfinity(value)) {
                fields.Add(new KeyValuePair<string, string>(key, value.ToString("R", CultureInfo.InvariantCulture)));
            }
            return this;
        }

        public LinePoint Field(string key, double? value) {
            return value.HasValue ? Field(key, value.Value) : this;
        }

        public LinePoint Field(string key, long value) {
            fields.Add(new KeyValuePair<string, string>(key, value.ToString(CultureInfo.InvariantCulture) + "i"));
            return this;
        }

        public LinePoint Field(string key, bool value) {
            fields.Add(new KeyValuePair<string, string>(key, value ? "true" : "false"));
            return this;
        }

        public LinePoint Field(string key, string value) {
            if (value != null) {
                fields.Add(new KeyValuePair<string, string>(key, "\"" + LineProtocol.EscapeString(value) + "\""));
            }
            return this;
        }

        public bool HasFields => fields.Count > 0;

        public string ToLine(DateTime utc) {
            if (!HasFields) {
                return null;
            }
            var line = new StringBuilder(LineProtocol.EscapeMeasurement(measurement));
            foreach (var tag in tags) {
                line.Append(',').Append(LineProtocol.EscapeKey(tag.Key)).Append('=').Append(LineProtocol.EscapeKey(tag.Value));
            }
            line.Append(' ');
            for (var i = 0; i < fields.Count; i++) {
                if (i > 0) {
                    line.Append(',');
                }
                line.Append(LineProtocol.EscapeKey(fields[i].Key)).Append('=').Append(fields[i].Value);
            }
            line.Append(' ').Append(LineProtocol.UnixMilliseconds(utc).ToString(CultureInfo.InvariantCulture));
            return line.ToString();
        }
    }

    public static class LineProtocol {

        public static string EscapeMeasurement(string text) {
            return Escape(text, escapeEquals: false);
        }

        public static string EscapeKey(string text) {
            return Escape(text, escapeEquals: true);
        }

        public static string EscapeString(string text) {
            var escaped = new StringBuilder(text.Length);
            foreach (var c in OneLine(text)) {
                if (c == '\\' || c == '"') {
                    escaped.Append('\\');
                }
                escaped.Append(c);
            }
            return escaped.ToString();
        }

        public static long UnixMilliseconds(DateTime time) {
            var utc = time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);
            return new DateTimeOffset(utc).ToUnixTimeMilliseconds();
        }

        private static string Escape(string text, bool escapeEquals) {
            var escaped = new StringBuilder(text.Length);
            foreach (var c in OneLine(text)) {
                if (c == '\\' || c == ',' || c == ' ' || (escapeEquals && c == '=')) {
                    escaped.Append('\\');
                }
                escaped.Append(c);
            }
            return escaped.ToString();
        }

        private static string OneLine(string text) {
            return text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
