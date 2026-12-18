using System;
using System.Collections.Generic;
using System.Linq;

namespace BmwCarDataClient
{
    /// <summary>One subscription container created by this app.</summary>
    public sealed record ContainerGroup(string Id, string Name, string Purpose);

    /// <summary>
    /// How the CarData keys are split into containers.
    /// BMW allows at most 10 containers per account (shared with other apps) and every
    /// download costs 1 of the 50 daily calls per container, so the app uses only 3:
    ///  - Essentials: what is useful for every BMW (service, mileage, fuel, doors, tyres, position)
    ///  - Electric:   battery and charging, only meaningful for PHEV / BEV
    ///  - Details:    comfort, infotainment, trips and the rest
    /// A petrol car gets all the useful data with 1 call; 7 slots stay free.
    /// </summary>
    public static class ContainerPlan
    {
        // The purpose text is compared on deploy: change "v2" when the split changes,
        // so older containers with the same name are reported as outdated.
        public static readonly ContainerGroup Essentials = new("essentials", "CarData Essentials",
            "BmwCarDataClient v2: service, mileage, fuel, doors, tyres, position.");
        public static readonly ContainerGroup Electric = new("electric", "CarData Electric",
            "BmwCarDataClient v2: high-voltage battery and charging (PHEV/BEV).");
        public static readonly ContainerGroup Details = new("details", "CarData Details",
            "BmwCarDataClient v2: comfort, climate, infotainment, trips.");

        public static IReadOnlyList<ContainerGroup> All { get; } = new[] { Essentials, Electric, Details };

        // Key prefixes (after "vehicle."), longest match wins. Anything else goes to Details.
        private static readonly (string Prefix, ContainerGroup Group)[] Rules =
        {
            // Electric
            ("body.chargingPort", Electric),
            ("drivetrain.avgElectricRangeConsumption", Electric),
            ("drivetrain.batteryManagement", Electric),
            ("drivetrain.electricEngine", Electric),
            ("powertrain", Electric),

            // Essentials
            ("status", Essentials),
            ("electronicControlUnit", Essentials),
            ("isMoving", Essentials),
            ("vehicle.travelledDistance", Essentials),
            ("vehicle.antiTheftAlarmSystem", Essentials),
            ("drivetrain.fuelSystem", Essentials),
            ("drivetrain.engine", Essentials),
            ("drivetrain.internalCombustionEngine", Essentials),
            ("drivetrain.lastRemainingRange", Essentials),
            ("drivetrain.totalRemainingRange", Essentials),
            ("chassis", Essentials),
            ("body", Essentials),
            ("cabin.door", Essentials),
            ("cabin.window", Essentials),
            ("cabin.sunroof", Essentials),
            ("cabin.convertible", Essentials),
            ("cabin.infotainment.navigation.currentLocation", Essentials),
            ("electricalSystem", Essentials),
        };

        /// <summary>The container a key belongs to, e.g. "vehicle.status.serviceTime.yellow" -> Essentials.</summary>
        public static ContainerGroup GroupFor(string key)
        {
            var k = key.StartsWith("vehicle.", StringComparison.Ordinal) ? key.Substring("vehicle.".Length) : key;
            var match = Rules
                .Where(r => k == r.Prefix || k.StartsWith(r.Prefix + ".", StringComparison.Ordinal))
                .OrderByDescending(r => r.Prefix.Length)
                .Select(r => r.Group)
                .FirstOrDefault();
            return match ?? Details;
        }

        /// <summary>The group a container name belongs to (case-insensitive), or null for foreign containers.</summary>
        public static ContainerGroup? ByName(string name) =>
            All.FirstOrDefault(g => string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
