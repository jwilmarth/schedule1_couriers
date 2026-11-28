using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Il2CppScheduleOne.Delivery;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Map;
using Il2CppScheduleOne.Vehicles;
using MelonLoader.Utils;
using UnityEngine;

namespace Couriers
{
    /// <summary>
    /// Which way round to park at a dock. The game's delivery vans always park the right way, but the rule they use
    /// isn't visible in the game's code (only its signatures are), so this watches parked delivery vans and remembers
    /// the direction they used for each dock's parking lot. Docks no van has been seen at use the parking spot's own
    /// direction. Saved for all saves in UserData\Couriers\dock_orientation.json.
    /// </summary>
    public static class Orientation
    {
        static Dictionary<string, string> _learned; // parking lot GUID -> EParkingAlignment name
        static float _nextCheck;
        static readonly HashSet<string> _logged = new();

        static string File_ => Path.Combine(MelonEnvironment.UserDataDirectory, "Couriers", "dock_orientation.json");

        static Dictionary<string, string> Learned
        {
            get
            {
                if (_learned != null) return _learned;
                try { _learned = File.Exists(File_) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(File_)) : null; }
                catch (Exception e) { Mod.Log.Warning($"Could not read {File_}: {e.Message}"); }
                _learned ??= new Dictionary<string, string>();
                return _learned;
            }
        }

        public static EParkingAlignment Flip(EParkingAlignment a) =>
            a == EParkingAlignment.FrontToKerb ? EParkingAlignment.RearToKerb : EParkingAlignment.FrontToKerb;

        // Delivery vans pull in forwards at every dock except these properties, where they back in.
        static readonly HashSet<string> BackInProperties = new(StringComparer.OrdinalIgnoreCase) { "bungalow", "storageunit" };

        public static EParkingAlignment For(string propertyCode, ParkingLot lot, ParkingSpot spot)
        {
            string key = lot.GUID.ToString();
            if (Learned.TryGetValue(key, out var name) && Enum.TryParse<EParkingAlignment>(name, out var a)) return a;
            var rule = BackInProperties.Contains(propertyCode ?? "") ? EParkingAlignment.RearToKerb : EParkingAlignment.FrontToKerb;
            if (_logged.Add("rule " + key)) Mod.Trace($"parking at {propertyCode}: {rule} (spot default {spot.Alignment})");
            return rule;
        }

        /// <summary>Every 5 s: look at delivery vans parked at docks and remember the direction they used.</summary>
        public static void Tick()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 5f;
            var dm = NetworkSingleton<DeliveryManager>.Instance;
            var list = dm?.Deliveries;
            for (int i = 0; list != null && i < list.Count; i++)
            {
                var veh = list[i]?.ActiveVehicle?.Vehicle;
                if (veh == null || !veh.isParked) continue;
                var pd = veh.CurrentParkData;
                var lot = veh.CurrentParkingLot;
                var spot = veh.CurrentParkingSpot;
                if (pd == null || lot == null) continue;
                string key = lot.GUID.ToString(), value = pd.alignment.ToString();
                if (Learned.TryGetValue(key, out var old) && old == value) continue;
                Learned[key] = value;
                Mod.Log.Msg($"Delivery van at {list[i].Destination?.PropertyName} dock {list[i].LoadingDockIndex + 1} parks {value} " +
                            $"(the spot's default is {spot?.Alignment}); couriers will park the same way there");
                Write();
            }
        }

        static void Write()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File_));
                File.WriteAllText(File_, JsonSerializer.Serialize(_learned, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) { Mod.Log.Error($"Could not write {File_}: {e.Message}"); }
        }
    }
}
