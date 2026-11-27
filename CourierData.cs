using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using MelonLoader.Utils;

namespace Couriers
{
    /// <summary>A loading dock, identified the way it can be found again after loading: property code + dock index.</summary>
    public class DockRef
    {
        public string Property { get; set; }
        public int Index { get; set; }
        public override string ToString() => $"{Property}#{Index}";
    }

    public enum CourierState
    {
        AtOrigin,        // parked at the origin dock; handlers load it; leaves when the wait timer ends
        ToDestination,   // travelling (hidden)
        WaitingAtDestination, // arrived, but the destination dock is busy (hidden)
        AtDestination,   // parked at the destination dock; handlers unload it
        ToOrigin,        // travelling back (hidden)
        WaitingAtOrigin, // back, but the origin dock is busy (hidden)
    }

    public class Courier
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);
        public string VehicleGuid { get; set; }
        public string HandlerGuid { get; set; }
        public string HandlerName { get; set; }
        public string VehicleName { get; set; }
        public DockRef Origin { get; set; }
        public DockRef Destination { get; set; }
        /// <summary>Game minutes the courier waits at each dock before leaving.</summary>
        public int WaitMinutes { get; set; } = 60;
        public CourierState State { get; set; } = CourierState.AtOrigin;
        /// <summary>Courier clock (game minutes) at which the current wait or trip ends.</summary>
        public long UntilMinute { get; set; }

        [JsonIgnore] public bool IsHidden => State is CourierState.ToDestination or CourierState.WaitingAtDestination
                                                    or CourierState.ToOrigin or CourierState.WaitingAtOrigin;
    }

    public class SaveFile
    {
        public string SaveFolder { get; set; }
        /// <summary>Game minutes counted by the mod (adds up across midnights and sleeping).</summary>
        public long ClockMinutes { get; set; }
        public List<Courier> Couriers { get; set; } = new();
    }

    /// <summary>One file per game save: UserData\Couriers\&lt;steamid&gt;_&lt;SaveGame_N&gt;.json</summary>
    public static class Store
    {
        public static SaveFile Data;      // null when no save is loaded
        public static string SaveFolder;
        static string _file;
        static float _writeAt = -1f;

        static readonly JsonSerializerOptions Json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() },
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };

        static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "Couriers");

        static string KeyFor(string folder)
        {
            var full = Path.GetFullPath(folder).TrimEnd('\\', '/');
            var key = Path.GetFileName(Path.GetDirectoryName(full) ?? "") + "_" + Path.GetFileName(full);
            foreach (var c in Path.GetInvalidFileNameChars()) key = key.Replace(c, '_');
            return key;
        }

        /// <summary>Called every frame with the game's loaded save folder. Returns true when the save changed.</summary>
        public static bool Track(string folder)
        {
            if (string.IsNullOrEmpty(folder)) folder = null;
            if (string.Equals(folder, SaveFolder, StringComparison.OrdinalIgnoreCase)) return false;
            FlushNow();
            SaveFolder = folder;
            if (folder == null) { Data = null; _file = null; return true; }
            _file = Path.Combine(Dir, KeyFor(folder) + ".json");
            try
            {
                Data = File.Exists(_file) ? JsonSerializer.Deserialize<SaveFile>(File.ReadAllText(_file), Json) ?? new SaveFile() : new SaveFile();
            }
            catch (Exception e)
            {
                Mod.Log.Error($"Could not read {_file}: {e.Message}. Couriers for this save are paused (file left untouched).");
                Data = new SaveFile();
                _file = null;
            }
            Data.SaveFolder = folder;
            Data.Couriers ??= new List<Courier>();
            Mod.Log.Msg($"Save loaded: {Data.Couriers.Count} courier(s) from {(_file ?? "(not saving)")}");
            return true;
        }

        public static void MarkDirty() => _writeAt = UnityEngine.Time.unscaledTime + 1f;

        public static void Tick()
        {
            if (_writeAt >= 0 && UnityEngine.Time.unscaledTime >= _writeAt) FlushNow();
        }

        public static void FlushNow()
        {
            if (_writeAt < 0) return;
            _writeAt = -1f;
            if (Data == null || _file == null) return;
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
                File.Move(tmp, _file, true);
            }
            catch (Exception e) { Mod.Log.Error($"Could not write {_file}: {e.Message}"); }
        }
    }
}
