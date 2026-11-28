using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Employees;
using Il2CppScheduleOne.PlayerScripts;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;

namespace Couriers
{
    /// <summary>
    /// The Couriers window (F11 or the phone's Couriers app): list couriers, create and stop them.
    /// Uses only IMGUI calls that are native in this game build (text fields, DrawTexture and others are missing).
    /// </summary>
    public static class CourierWindow
    {
        public static bool IsOpen { get; private set; }

        static Rect _rect;
        static GUI.WindowFunction _func;
        const int WindowId = 0x434F5552;
        static Il2CppScheduleOne.GameInput.ExitDelegate _exitDelegate;
        static bool _closeRequested;
        static float _openAt = -1f;

        // new-courier form
        static string _vehicleGuid, _handlerGuid;
        static DockRef _destination;
        static int _wait = 60;
        static string _message;

        static Il2CppReferenceArray<GUILayoutOption> O(params GUILayoutOption[] o) => new(o);
        static GUILayoutOption W(float w) => GUILayout.Width(w);
        static GUILayoutOption H(float h) => GUILayout.Height(h);

        public static void OpenSoon(float delay) => _openAt = Time.unscaledTime + delay;

        public static void Open()
        {
            if (IsOpen) return;
            if (Store.Data == null) { Mod.Log.Msg("Couriers: load a save first."); return; }
            IsOpen = true;
            _message = null;
            Mod.Trace("couriers window opened");
            SetPlayerControl(false);
            try
            {
                _exitDelegate ??= new Action<Il2CppScheduleOne.ExitAction>(OnExit);
                Il2CppScheduleOne.GameInput.RegisterExitListener(_exitDelegate, 100);
            }
            catch (Exception e) { Mod.Log.Warning($"Could not register Esc handler: {e.Message}"); }
        }

        public static void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            _closeRequested = false;
            Mod.Trace("couriers window closed");
            try { if (_exitDelegate != null) Il2CppScheduleOne.GameInput.DeregisterExitListener(_exitDelegate); } catch { }
            SetPlayerControl(true);

        }

        static void OnExit(Il2CppScheduleOne.ExitAction a)
        {
            try
            {
                if (!IsOpen || a == null || a.Used) return;
                a.used = true;
                _closeRequested = true; // close outside the game's listener loop
            }
            catch (Exception e) { Mod.Log.Error($"Esc handler failed: {e.Message}"); }
        }

        public static void Update()
        {
            if (_openAt >= 0 && Time.unscaledTime >= _openAt) { _openAt = -1f; Open(); }
            if (!IsOpen) return;
            if (_closeRequested) { Close(); return; }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam != null && cam.CanLook) cam.SetCanLook(false);
                var move = PlayerSingleton<PlayerMovement>.Instance;
                if (move != null && move.CanMove) move.CanMove = false;
            }
            catch { }
        }

        static void SetPlayerControl(bool enabled)
        {
            try
            {
                var cam = PlayerSingleton<PlayerCamera>.Instance;
                if (cam != null)
                {
                    if (enabled) { cam.RemoveActiveUIElement("CouriersWindow"); if (cam.ActiveUIElementCount == 0) { cam.SetCanLook(true); cam.LockMouse(true); } }
                    else { cam.AddActiveUIElement("CouriersWindow"); cam.SetCanLook(false); cam.FreeMouse(true); }
                }
                var move = PlayerSingleton<PlayerMovement>.Instance;
                if (move != null) move.CanMove = enabled;
                var inv = PlayerSingleton<PlayerInventory>.Instance;
                if (inv != null) inv.SetEquippingEnabled(enabled); // not SetInventoryEnabled: that dropped the hotbar selection
            }
            catch (Exception e) { Mod.Log.Warning($"Could not change player controls: {e.Message}"); }
        }

        // ---------------------------------------------------------------- drawing

        public static void OnGUI()
        {
            if (!IsOpen) return;
            float scale = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float sw = Screen.width / scale, sh = Screen.height / scale;
            if (_rect.width == 0) _rect = new Rect((sw - 900) / 2, Mathf.Max(10, (sh - 760) / 2), 900, 760);
            _func ??= DelegateSupport.ConvertDelegate<GUI.WindowFunction>(new Action<int>(Draw));
            _rect = GUI.Window(WindowId, _rect, _func, "Couriers  -  Esc to close");
            GUI.matrix = Matrix4x4.identity;
        }

        static int _errors;

        static void Draw(int id)
        {
            try
            {
                GUILayout.BeginVertical(O());
                DrawCouriers();
                GUILayout.Space(14);
                DrawNewCourier();
                GUILayout.FlexibleSpace();
                GUILayout.BeginHorizontal(O());
                GUILayout.Label(_message ?? "", O(W(760)));
                if (GUILayout.Button("Close", O(W(100), H(28)))) _closeRequested = true;
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
            catch (Exception e)
            {
                if (_errors++ < 5) Mod.Log.Error($"Couriers window error: {e}");
            }
        }

        static void DrawCouriers()
        {
            GUILayout.Label("Your couriers", O());
            var list = Store.Data?.Couriers ?? new List<Courier>();
            if (list.Count == 0) GUILayout.Label("   None yet.", O());
            foreach (var c in list.ToArray())
            {
                GUILayout.BeginHorizontal(O());
                GUILayout.Label($"{c.VehicleName} - {c.HandlerName}", O(W(260)));
                GUILayout.Label($"{CourierManager.DockLabel(c.Origin)} <-> {CourierManager.DockLabel(c.Destination)}", O(W(300)));
                if (GUILayout.Button("-15", O(W(40), H(24)))) { c.WaitMinutes = Math.Max(15, c.WaitMinutes - 15); Store.MarkDirty(); }
                GUILayout.Label($"wait {c.WaitMinutes}m", O(W(80)));
                if (GUILayout.Button("+15", O(W(40), H(24)))) { c.WaitMinutes = Math.Min(24 * 60, c.WaitMinutes + 15); Store.MarkDirty(); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal(O());
                GUILayout.Label("      " + CourierManager.Describe(c), O(W(450)));
                if (GUILayout.Button("Turn round", O(W(105), H(24))))
                    _message = CourierManager.TurnRound(c) ?? $"Turned the {c.VehicleName} round; it will park this way at this dock from now on.";
                if (GUILayout.Button("Change handler", O(W(130), H(24))))
                {
                    var nh = _handlerGuid != null ? CourierManager.FindHandler(_handlerGuid) : null;
                    string old = c.HandlerName;
                    var err = CourierManager.ChangeHandler(c, nh);
                    _message = err ?? $"{old} is back at work; {c.HandlerName} now rides with the {c.VehicleName}.";
                    if (err == null) _handlerGuid = null;
                }
                if (GUILayout.Button("Unassign", O(W(100), H(24))))
                {
                    var err = CourierManager.Unassign(c);
                    _message = err ?? $"Unassigned: the {c.VehicleName} is yours again at {CourierManager.DockLabel(c.Origin)}; {c.HandlerName} is back at work.";
                }
                GUILayout.EndHorizontal();
            }
        }

        static void DrawNewCourier()
        {
            GUILayout.Label("New courier", O());

            // 1) a vehicle you own, parked in one of your loading docks (that dock becomes the origin)
            GUILayout.Label("1. Vehicle parked in one of your loading docks (its dock is the starting point):", O());
            var vm = NetworkSingleton<VehicleManager>.Instance;
            var vehicles = new List<(LandVehicle v, DockRef dock)>();
            var owned = vm?.PlayerOwnedVehicles;
            for (int i = 0; owned != null && i < owned.Count; i++)
            {
                var v = owned[i];
                if (v == null || CourierManager.IsCourierVehicle(v)) continue;
                var dock = CourierManager.DockOf(v);
                if (dock != null) vehicles.Add((v, dock));
            }
            if (vehicles.Count == 0) GUILayout.Label("   Park a vehicle you own in a loading dock first.", O());
            DockRef origin = null;
            foreach (var (v, dock) in vehicles)
            {
                bool sel = v.GUID.ToString() == _vehicleGuid;
                if (sel) origin = dock;
                if (GUILayout.Button($"{(sel ? "> " : "")}{CourierManager.NameOf(v)}  at {CourierManager.DockLabel(dock)}", O(H(24))))
                    _vehicleGuid = v.GUID.ToString();
            }

            // 2) a handler
            GUILayout.Label("2. Handler to put on courier duty (or pick one, then Change handler above):", O());
            var handlers = CourierManager.AllHandlers().Where(h => !CourierManager.IsCourierHandler(h)).ToList();
            if (handlers.Count == 0) GUILayout.Label("   No free handlers. Hire one first.", O());
            int perRow = 3, n = 0;
            foreach (var h in handlers)
            {
                if (n % perRow == 0) GUILayout.BeginHorizontal(O());
                bool sel = h.GUID.ToString() == _handlerGuid;
                string where = h.AssignedProperty != null ? CourierManager.PropName(h.AssignedProperty) : "?";
                float cash = CourierManager.LockerCash(h);
                string pay = cash > 0 ? $"${cash:0} in locker" : "locker empty";
                if (GUILayout.Button($"{(sel ? "> " : "")}{CourierManager.NameOf(h)} ({where}, {pay})", O(W(285), H(24)))) _handlerGuid = h.GUID.ToString();
                n++;
                if (n % perRow == 0) GUILayout.EndHorizontal();
            }
            if (n % perRow != 0) GUILayout.EndHorizontal();

            // 3) destination dock
            GUILayout.Label("3. Destination loading dock:", O());
            n = 0;
            foreach (var (r, _) in CourierManager.AllDocks())
            {
                if (origin != null && r.Property == origin.Property && r.Index == origin.Index) continue;
                if (n % perRow == 0) GUILayout.BeginHorizontal(O());
                bool sel = _destination != null && _destination.Property == r.Property && _destination.Index == r.Index;
                if (GUILayout.Button($"{(sel ? "> " : "")}{CourierManager.DockLabel(r)}", O(W(285), H(24)))) _destination = r;
                n++;
                if (n % perRow == 0) GUILayout.EndHorizontal();
            }
            if (n % perRow != 0) GUILayout.EndHorizontal();

            // 4) wait time
            GUILayout.BeginHorizontal(O());
            GUILayout.Label("4. Wait at each dock:", O(W(160)));
            if (GUILayout.Button("-15", O(W(40), H(24)))) _wait = Math.Max(15, _wait - 15);
            GUILayout.Label($"{_wait} game minutes", O(W(140)));
            if (GUILayout.Button("+15", O(W(40), H(24)))) _wait = Math.Min(24 * 60, _wait + 15);
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            if (GUILayout.Button("Start courier", O(W(200), H(30))))
            {
                var v = _vehicleGuid != null ? CourierManager.FindVehicle(_vehicleGuid) : null;
                var h = _handlerGuid != null ? CourierManager.FindHandler(_handlerGuid) : null;
                if (v == null) _message = "Pick a vehicle.";
                else if (h == null) _message = "Pick a handler.";
                else if (_destination == null) _message = "Pick a destination dock.";
                else
                {
                    var err = CourierManager.Assign(v, h, CourierManager.DockOf(v), _destination, _wait);
                    _message = err ?? $"{CourierManager.NameOf(h)} is now a courier with the {CourierManager.NameOf(v)}.";
                    if (err == null) { _vehicleGuid = null; _handlerGuid = null; _destination = null; }
                }
            }
        }
    }
}
