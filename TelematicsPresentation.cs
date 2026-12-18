using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using ModernWpf.Controls;

namespace BmwCarDataClient
{
    /// <summary>One telematic key, ready for display.</summary>
    public sealed class TelematicsEntry
    {
        public string Key { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;
        public string ValueText { get; init; } = "—";
        public string TimeText { get; init; } = string.Empty;
        public bool HasValue { get; init; }
    }

    /// <summary>Keys sharing the same topic (door, seat, navigation...).</summary>
    public sealed class TelematicsGroup
    {
        public string Title { get; init; } = string.Empty;
        public Symbol Icon { get; init; } = Symbol.Setting;
        public List<TelematicsEntry> Entries { get; init; } = new();
        public string CountText => Entries.Count.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Parsed result of a GET .../telematicData response.</summary>
    public sealed class TelematicsSnapshot
    {
        public List<TelematicsGroup> Groups { get; init; } = new();
        public int FilledCount { get; init; }
        public int EmptyCount { get; init; }
    }

    /// <summary>
    /// Turns the raw CarData JSON ({"telematicData":{key:{timestamp,unit,value}}})
    /// into readable groups: "vehicle.cabin.door.row1.driver.isOpen" becomes
    /// group "Door", label "Row 1 · Driver · Open", value "✓".
    /// </summary>
    public static class TelematicsFormatter
    {
        public static TelematicsSnapshot? TryParse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith("{")) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("telematicData", out var data) || data.ValueKind != JsonValueKind.Object)
                    return null;

                var groups = new Dictionary<string, List<TelematicsEntry>>(StringComparer.OrdinalIgnoreCase);
                int filled = 0, empty = 0;

                foreach (var prop in data.EnumerateObject())
                {
                    string? value = ReadString(prop.Value, "value");
                    string? unit = ReadString(prop.Value, "unit");
                    string? timestamp = ReadString(prop.Value, "timestamp");
                    bool hasValue = !string.IsNullOrWhiteSpace(value);
                    if (hasValue) filled++; else empty++;

                    var (group, label) = SplitKey(prop.Name);
                    if (!groups.TryGetValue(group, out var list)) groups[group] = list = new List<TelematicsEntry>();
                    list.Add(new TelematicsEntry
                    {
                        Key = prop.Name,
                        Label = label,
                        ValueText = hasValue ? FormatValue(value!, unit) : "—",
                        TimeText = FormatTime(timestamp),
                        HasValue = hasValue
                    });
                }

                return new TelematicsSnapshot
                {
                    FilledCount = filled,
                    EmptyCount = empty,
                    Groups = groups
                        .OrderBy(g => g.Key == "general" ? "" : g.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new TelematicsGroup
                        {
                            Title = g.Key == "general" ? Localization.Loc.T("Telemetry_General") : GroupTitle(g.Key),
                            Icon = IconFor(g.Key),
                            Entries = g.Value.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList()
                        })
                        .ToList()
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>"vehicle.cabin.door.row1.driver.isOpen" -> ("door", "Row 1 · Driver · Open").</summary>
        public static (string Group, string Label) SplitKey(string key)
        {
            var parts = key.Split('.', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (parts.Count > 0 && parts[0] == "vehicle") parts.RemoveAt(0);   // root
            if (parts.Count > 1) parts.RemoveAt(0);                             // domain (cabin, body...)
            if (parts.Count <= 1) return ("general", Humanize(parts.FirstOrDefault() ?? key));

            var group = parts[0];
            var label = string.Join(" · ", parts.Skip(1).Select(Humanize));
            return (group, label);
        }

        /// <summary>"driverSide" -> "Driver side", "row1" -> "Row 1", "isOpen" -> "Open".</summary>
        public static string Humanize(string segment)
        {
            if (string.IsNullOrEmpty(segment)) return segment;
            if (segment.Length > 2 && segment.StartsWith("is") && char.IsUpper(segment[2]))
                segment = segment.Substring(2);

            var sb = new StringBuilder();
            for (int i = 0; i < segment.Length; i++)
            {
                char c = segment[i];
                char prev = i > 0 ? segment[i - 1] : ' ';
                bool boundary = i > 0 &&
                    ((char.IsUpper(c) && !char.IsUpper(prev)) ||
                     (char.IsDigit(c) && !char.IsDigit(prev)));
                if (boundary) sb.Append(' ');
                sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : (char.IsUpper(c) && i + 1 < segment.Length && !char.IsUpper(segment[i + 1]) ? char.ToLowerInvariant(c) : c));
            }
            return sb.ToString();
        }

        private static readonly Dictionary<string, string> Acronyms = new(StringComparer.OrdinalIgnoreCase)
        {
            ["hvac"] = "HVAC", ["hmi"] = "HMI", ["cbs"] = "CBS", ["ecu"] = "ECU"
        };

        private static string GroupTitle(string group) =>
            Acronyms.TryGetValue(group, out var a) ? a : Humanize(group);

        private static readonly Dictionary<string, string> Units = new(StringComparer.OrdinalIgnoreCase)
        {
            ["percent"] = "%", ["celsius"] = "°C", ["degrees"] = "°"
        };

        public static string FormatValue(string value, string? unit)
        {
            if (bool.TryParse(value, out var b)) return b ? "✓" : "✗";
            if (value.Length >= 19 && value[10] == 'T' &&
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            {
                // ISO date/time value (e.g. inspection due date): show it in local format
                var local = date.ToLocalTime();
                return date.TimeOfDay == TimeSpan.Zero
                    ? date.UtcDateTime.ToString("d", CultureInfo.CurrentCulture)
                    : local.ToString("g", CultureInfo.CurrentCulture);
            }
            if (string.IsNullOrWhiteSpace(unit)) return value;
            var u = Units.TryGetValue(unit, out var mapped) ? mapped : unit;
            return u is "%" or "°" or "°C" ? $"{value}{(u == "°C" ? " " : "")}{u}" : $"{value} {u}";
        }

        public static string FormatTime(string? timestamp)
        {
            if (string.IsNullOrWhiteSpace(timestamp)) return string.Empty;
            return DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t)
                ? t.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                : timestamp;
        }

        private static Symbol IconFor(string group) => group.ToLowerInvariant() switch
        {
            "door" or "window" or "trunk" or "hood" or "flap" or "sunroof" or "convertible" or "lock" or "doors" or "antitheftalarmsystem" => Symbol.Permissions,
            "seat" or "steeringwheel" => Symbol.Contact,
            "hvac" or "climate" => Symbol.Sync,
            "infotainment" or "navigation" or "location" => Symbol.MapPin,
            "lights" => Symbol.Highlight,
            "chargingport" or "electricengine" or "tractionbattery" or "electric" or "batterymanagement" => Symbol.Sync,
            "fuelsystem" or "engine" or "internalcombustionengine" => Symbol.Repair,
            "servicetime" or "conditionbasedservices" or "checkcontrolmessages" or "servicedistance" or "diagnostictroublecodes" => Symbol.Important,
            "timers" => Symbol.Clock,
            "axle" => Symbol.Target,                          // tyres
            "segment" => Symbol.Map,                          // trips
            "teleservice" or "ngtp" => Symbol.Phone,
            "battery" or "battery48v" => Symbol.Repair,
            "preconditioning" => Symbol.Sync,
            _ => Symbol.Setting
        };

        private static string? ReadString(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return null;
            return v.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.String => v.GetString(),
                _ => v.GetRawText()
            };
        }
    }

    // ---------------- Smart Maintenance tyre diagnosis ----------------

    public sealed class TyreLine
    {
        public string Label { get; init; } = string.Empty;
        public string Value { get; init; } = string.Empty;
    }

    public sealed class TyreView
    {
        public string Title { get; init; } = string.Empty;
        public List<TyreLine> Lines { get; init; } = new();
        public bool HasData => Lines.Count > 0;
    }

    public sealed class TyreSetView
    {
        public string Title { get; init; } = string.Empty;
        public TyreView FrontLeft { get; init; } = new();
        public TyreView FrontRight { get; init; } = new();
        public TyreView RearLeft { get; init; } = new();
        public TyreView RearRight { get; init; } = new();
        public string Summary { get; init; } = string.Empty;
        public bool HasData => FrontLeft.HasData || FrontRight.HasData || RearLeft.HasData || RearRight.HasData || Summary.Length > 0;
    }

    /// <summary>
    /// Parses GET .../smartMaintenanceTyreDiagnosis (passengerCar.mountedTyres/unmountedTyres).
    /// Only fields that carry a real value are kept: BMW also sends empty
    /// placeholders (labels only, zeros) for vehicles without tyre data.
    /// </summary>
    public static class TyreFormatter
    {
        public static List<TyreSetView>? TryParse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith("{")) return null;
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("passengerCar", out var car) || car.ValueKind != JsonValueKind.Object)
                    return null;

                var sets = new List<TyreSetView>();
                foreach (var setName in new[] { "mountedTyres", "unmountedTyres" })
                {
                    if (!car.TryGetProperty(setName, out var set) || set.ValueKind != JsonValueKind.Object) continue;
                    sets.Add(new TyreSetView
                    {
                        Title = Str(set, "label") ?? TelematicsFormatter.Humanize(setName),
                        Summary = FieldValue("aggregatedQualityStatus", set.TryGetProperty("aggregatedQualityStatus", out var q) ? q : default) ?? string.Empty,
                        FrontLeft = Wheel(set, "frontLeft"),
                        FrontRight = Wheel(set, "frontRight"),
                        RearLeft = Wheel(set, "rearLeft"),
                        RearRight = Wheel(set, "rearRight")
                    });
                }
                return sets;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static TyreView Wheel(JsonElement set, string name)
        {
            if (!set.TryGetProperty(name, out var w) || w.ValueKind != JsonValueKind.Object)
                return new TyreView { Title = TelematicsFormatter.Humanize(name) };

            var lines = new List<TyreLine>();
            foreach (var field in w.EnumerateObject())
            {
                if (field.Value.ValueKind != JsonValueKind.Object) continue;
                var value = FieldValue(field.Name, field.Value);
                if (string.IsNullOrWhiteSpace(value)) continue;
                lines.Add(new TyreLine { Label = Str(field.Value, "label") ?? TelematicsFormatter.Humanize(field.Name), Value = value });
            }
            return new TyreView { Title = Str(w, "label") ?? TelematicsFormatter.Humanize(name), Lines = lines };
        }

        /// <summary>The meaningful value of one tyre field, or null if BMW sent only a placeholder.</summary>
        private static string? FieldValue(string name, JsonElement f)
        {
            if (f.ValueKind != JsonValueKind.Object) return null;

            if (name == "dimension")
            {
                int width = Int(f, "sectionWidth"), ratio = Int(f, "aspectRatio"), rim = Int(f, "rimDiameter"), load = Int(f, "loadIndex");
                if (width > 0 && rim > 0)
                    return $"{width}/{ratio} R{rim} {(load > 0 ? load.ToString(CultureInfo.InvariantCulture) : "")}{Str(f, "speedRating")}".Trim();
                return Str(f, "value");
            }
            if (name == "tyreWear")
            {
                int due = Int(f, "dueMileage");
                var parts = new[] { Str(f, "value"), Str(f, "status"), due > 0 ? $"{due} {Str(f, "unit")}".Trim() : null };
                var text = string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
                return text.Length > 0 ? text : null;
            }

            // Generic: "value" is BMW's display text; otherwise any other non-empty text field
            var display = Str(f, "value");
            if (display != null) return display;
            var texts = f.EnumerateObject()
                .Where(p => p.Name is not ("label" or "statusColor") && p.Value.ValueKind == JsonValueKind.String)
                .Select(p => p.Value.GetString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct()
                .ToList();
            return texts.Count > 0 ? string.Join(" · ", texts) : null;
        }

        private static string? Str(JsonElement o, string name) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
                ? v.GetString() : null;

        private static int Int(JsonElement o, string name) =>
            o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : 0;
    }
}
