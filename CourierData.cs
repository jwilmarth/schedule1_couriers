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
        /// <summary>Park the other way round from the delivery vans at this end (set with the window's Turn round).</summary>
        public bool FlipAtOrigin { get; set; }
        public bool FlipAtDestination { get; set; }
        /// <summary>Courier clock when the current trip started (to turn round part-way).</summary>
        public long LegStart { get; set; }
        /// <summary>Wages not paid: the courier heads home, parks, and the handler gets out until paid.</summary>
        public bool Unpaid { get; set; }
        /// <summary>Courier clock since which the handler has shown as not paid for today (-1: paid).</summary>
        public long NotPaidSince { get; set; } = -1;
        /// <summary>Each wheel model's pose relative to the vehicle (x,y,z, qx,qy,qz,qw), recorded while it looked right.</summary>
        public List<float[]> WheelPoses { get; set; }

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
            CheckGameSaved(); // a save that finished in the same frame as quitting to the menu
            SaveFolder = folder;
            _lastSince = -1f; _wasSaving = false;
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

        // Courier state is written only when the game itself saves, so it always matches the world in the save file
        // (where the vehicles and handlers are). Changes since the last game save are dropped on reload, like the
        // rest of the game.
        public static void MarkDirty() { }

        static bool _wasSaving;
        static float _lastSince = -1f;

        public static void Tick() => CheckGameSaved();

        static void CheckGameSaved()
        {
            if (Data == null) return;
            var sm = Il2CppScheduleOne.DevUtilities.PersistentSingleton<Il2CppScheduleOne.Persistence.SaveManager>.Instance;
            if (sm == null) return;
            bool saving = sm.IsSaving;
            float since = sm.SecondsSinceLastSave;
            bool finished = _wasSaving && !saving;
            bool reset = !saving && _lastSince >= 0 && since + 1f < _lastSince; // timer restarted without us seeing IsSaving
            _wasSaving = saving;
            _lastSince = since;
            if (finished || reset) Write();
        }

        static void Write()
        {
            if (Data == null || _file == null) return;
            try
            {
                Directory.CreateDirectory(Dir);
                var tmp = _file + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
                File.Move(tmp, _file, true);
                Mod.Trace($"game saved: wrote {Data.Couriers.Count} courier(s)");
            }
            catch (Exception e) { Mod.Log.Error($"Could not write {_file}: {e.Message}"); }
        }
    }
}
