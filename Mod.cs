using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(Couriers.Mod), "Couriers", "0.1.0", "jay")]
[assembly: MelonGame("TVGS", "Schedule I")]

namespace Couriers
{
    /// <summary>
    /// Couriers prototype: a hired handler on courier duty shuttles a vehicle you own between two of your loading
    /// docks, leaving on a timer. Your handlers load and unload it through their normal dock routes. See DESIGN.md.
    ///
    /// No Harmony hooks into game functions; everything runs from the mod's own update and is guarded.
    /// </summary>
    public class Mod : MelonMod
    {
        public static MelonLogger.Instance Log;
        static MelonPreferences_Entry<float> _speed;
        public static float MetresPerGameMinute => _speed?.Value ?? 20f;
        static MelonPreferences_Entry<bool> _flip;
        public static bool FlipParking => _flip?.Value ?? true;

        public override void OnInitializeMelon()
        {
            Log = LoggerInstance;
            var cat = MelonPreferences.CreateCategory("Couriers", "Couriers");
            _speed = cat.CreateEntry("TravelMetresPerGameMinute", 20f, "Travel speed",
                "Virtual travel speed in metres per game minute (trip time = distance / speed, 15-240 min).");
            _flip = cat.CreateEntry("FlipDockParking", true, "Flip dock parking",
                "Park courier vehicles the opposite way round from the dock spot's default (doors out, for the handlers).");
            var built = File.GetLastWriteTime(typeof(Mod).Assembly.Location);
            Log.Msg($"Build from {built:yyyy-MM-dd HH:mm}. F11 or the phone's Couriers app opens the window.");
        }

        public override void OnUpdate()
        {
            Step("Save tracking", () =>
            {
                string folder = null;
                try
                {
                    var lm = Il2CppScheduleOne.DevUtilities.PersistentSingleton<Il2CppScheduleOne.Persistence.LoadManager>.Instance;
                    if (lm != null && lm.IsGameLoaded) folder = lm.LoadedGameFolderPath;
                }
                catch { }
                if (Store.Track(folder))
                {
                    CourierManager.ResetClockTracking();
                    if (CourierWindow.IsOpen) CourierWindow.Close();
                }
            });
            Step("Clock", CourierManager.TickClock);
            Step("Couriers", CourierManager.Tick);
            Step("Save writing", Store.Tick);
            Step("Phone icon", PhoneIcon.Update);
            Step("Window", CourierWindow.Update);
            Step("Hotkey", Hotkey);
        }

        public override void OnLateUpdate() => Step("Vehicle lock", CourierManager.LockVehicles);

        public override void OnGUI() => Step("Window drawing", CourierWindow.OnGUI);


        // ---- F11

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        bool _f11Down;

        void Hotkey()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
            if (pid != (uint)Environment.ProcessId) return;
            bool down = (GetAsyncKeyState(0x7A) & 0x8000) != 0;
            if (down && !_f11Down) { if (CourierWindow.IsOpen) CourierWindow.Close(); else CourierWindow.Open(); }
            _f11Down = down;
        }

        // ---- logging helpers

        public static void Msg(string text) => Log.Msg(text);

        static string _lastTrace; static float _lastTraceAt;
        public static void Trace(string what)
        {
            float now = Time.unscaledTime;
            if (what == _lastTrace && now - _lastTraceAt < 2f) return;
            _lastTrace = what; _lastTraceAt = now;
            Log.Msg("[trace] " + what);
        }

        static readonly Dictionary<string, float> _errorAt = new();
        static void Step(string name, Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                float now = Time.unscaledTime;
                if (!_errorAt.TryGetValue(name, out var t) || now - t > 10f) { _errorAt[name] = now; Log.Error($"{name} failed: {e}"); }
            }
        }
    }
}
