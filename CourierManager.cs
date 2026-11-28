using System;
using System.Collections.Generic;
using Il2CppScheduleOne.Delivery;
using Il2CppScheduleOne.DevUtilities;
using Il2CppScheduleOne.Employees;
using Il2CppScheduleOne.Vehicles;
using UnityEngine;
using Property = Il2CppScheduleOne.Property.Property;

namespace Couriers
{
    /// <summary>
    /// Runs the couriers: counts game minutes, moves each courier through its cycle (wait at origin -> travel ->
    /// park at destination or wait for the dock -> wait -> travel back), keeps the handler off duty and the vehicle
    /// out of the player's hands. Prototype: travel is virtual (the vehicle is hidden while travelling).
    /// </summary>
    public static class CourierManager
    {
        // ---------------------------------------------------------------- game clock

        static int _lastTimeOfDay = -1;

        /// <summary>Add up game minutes from the game's clock, handling midnight and sleeping (time skips).</summary>
        public static void TickClock()
        {
            var tm = NetworkSingleton<Il2CppScheduleOne.GameTime.TimeManager>.Instance;
            if (tm == null || Store.Data == null) { _lastTimeOfDay = -1; return; }
            int t = tm.CurrentTime;                         // hhmm
            int minutes = (t / 100) * 60 + (t % 100);
            if (_lastTimeOfDay < 0) { _lastTimeOfDay = minutes; return; }
            int delta = minutes - _lastTimeOfDay;
            if (delta < 0) delta += 24 * 60;                // past midnight (or a skip across it)
            if (delta > 0 && delta < 24 * 60)
            {
                Store.Data.ClockMinutes += delta;
                Store.MarkDirty();
            }
            _lastTimeOfDay = minutes;
        }

        public static void ResetClockTracking() => _lastTimeOfDay = -1;
        public static long Now => Store.Data?.ClockMinutes ?? 0;

        // ---------------------------------------------------------------- lookups

        public static IEnumerable<Property> Owned()
        {
            var list = Property.OwnedProperties;
            for (int i = 0; list != null && i < list.Count; i++) if (list[i] != null) yield return list[i];
        }

        public static LoadingDock FindDock(DockRef r)
        {
            if (r == null) return null;
            foreach (var p in Owned())
            {
                if (p.propertyCode != r.Property) continue;
                var docks = p.LoadingDocks;
                return docks != null && r.Index >= 0 && r.Index < docks.Length ? docks[r.Index] : null;
            }
            return null;
        }

        public static string DockLabel(DockRef r)
        {
            foreach (var p in Owned())
                if (p.propertyCode == r?.Property)
                    return (p.LoadingDocks?.Length ?? 0) > 1 ? $"{PropName(p)} dock {r.Index + 1}" : PropName(p);
            return r?.ToString() ?? "?";
        }

        public static string PropName(Property p)
        {
            try { return string.IsNullOrEmpty(p.PropertyName) ? p.propertyCode : p.PropertyName; } catch { return p.propertyCode; }
        }

        /// <summary>All loading docks at owned properties.</summary>
        public static List<(DockRef dock, LoadingDock obj)> AllDocks()
        {
            var list = new List<(DockRef, LoadingDock)>();
            foreach (var p in Owned())
            {
                var docks = p.LoadingDocks;
                for (int i = 0; docks != null && i < docks.Length; i++)
                    if (docks[i] != null) list.Add((new DockRef { Property = p.propertyCode, Index = i }, docks[i]));
            }
            return list;
        }

        public static LandVehicle FindVehicle(string guid)
        {
            var vm = NetworkSingleton<VehicleManager>.Instance;
            var list = vm?.PlayerOwnedVehicles;
            for (int i = 0; list != null && i < list.Count; i++)
                if (list[i] != null && list[i].GUID.ToString() == guid) return list[i];
            return null;
        }

        public static Packager FindHandler(string guid)
        {
            foreach (var h in AllHandlers()) if (h.GUID.ToString() == guid) return h;
            return null;
        }

        public static List<Packager> AllHandlers()
        {
            var list = new List<Packager>();
            foreach (var p in Owned())
            {
                var emps = p.Employees;
                for (int i = 0; emps != null && i < emps.Count; i++)
                {
                    var h = emps[i]?.TryCast<Packager>();
                    if (h != null && !list.Exists(x => x.Pointer == h.Pointer)) list.Add(h);
                }
            }
            return list;
        }

        public static string NameOf(Packager h)
        {
            try { return h.FullName; } catch { }
            try { return h.FirstName + " " + h.LastName; } catch { return "Handler"; }
        }

        public static string NameOf(LandVehicle v)
        {
            try { return v.VehicleName; } catch { return "Vehicle"; }
        }

        /// <summary>Which owned dock this vehicle is parked in, if any.</summary>
        public static DockRef DockOf(LandVehicle v)
        {
            // By where the vehicle actually is: the dock whose parking spot is nearest, within a few metres. The game's
            // occupant / parking records can be stale after the mod moves a vehicle (one still pointed at the
            // destination dock after a trip home).
            var pos = v.transform.position;
            DockRef best = null; float bestD = 6f * 6f;
            foreach (var (r, d) in AllDocks())
            {
                var spots = d.Parking?.ParkingSpots;
                for (int i = 0; spots != null && i < spots.Count; i++)
                {
                    var p = spots[i]?.AlignmentPoint != null ? spots[i].AlignmentPoint.position : spots[i]?.transform.position;
                    if (p == null) continue;
                    // the alignment point is at the dock edge; the vehicle's centre is about half a length away
                    float dist = Mathf.Max(0f, Vector3.Distance(pos, p.Value) - 3f);
                    if (dist * dist < bestD) { bestD = dist * dist; best = r; }
                }
            }
            return best;
        }

        public static bool IsCourierVehicle(LandVehicle v) => Store.Data != null && Store.Data.Couriers.Exists(c => c.VehicleGuid == v.GUID.ToString());
        public static bool IsCourierHandler(Packager h) => Store.Data != null && Store.Data.Couriers.Exists(c => c.HandlerGuid == h.GUID.ToString());

        // ---------------------------------------------------------------- moving vehicles

        /// <summary>Travel time in game minutes: distance / speed, clamped.</summary>
        public static int TravelMinutes(DockRef from, DockRef to)
        {
            var a = FindDock(from); var b = FindDock(to);
            if (a == null || b == null) return 30;
            float metres = Vector3.Distance(a.transform.position, b.transform.position);
            return Mathf.Clamp(Mathf.RoundToInt(metres / Math.Max(1f, Mod.MetresPerGameMinute)), 15, 240);
        }

        static Vector3 HiddenPosition(Courier c)
        {
            // Far off the map and high up, one slot per courier; the vehicle is also invisible and frozen there.
            int slot = Math.Abs(c.Id.GetHashCode()) % 200;
            return new Vector3(6000f + slot * 20f, 1500f, 6000f);
        }

        static void Freeze(LandVehicle v, bool frozen)
        {
            var rb = v.GetComponent<Rigidbody>();
            if (rb == null) return;
            if (frozen) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
            rb.isKinematic = frozen;
        }

        static void Hide(Courier c, LandVehicle v)
        {
            try { if (v.isParked) v.ExitPark(false); } catch { }
            Freeze(v, true);
            v.SetTransform(HiddenPosition(c), Quaternion.identity);
            v.SetVisible(false);
            ReleaseDocks(v);
        }

        /// <summary>Clear any dock or parking spot that still lists this vehicle (e.g. after it was hidden).</summary>
        static void ReleaseDocks(LandVehicle v)
        {
            foreach (var (_, dock) in AllDocks())
            {
                try
                {
                    if (dock.DynamicOccupant != null && dock.DynamicOccupant.Pointer == v.Pointer) dock.SetOccupant(null);
                    if (dock.StaticOccupant != null && dock.StaticOccupant.Pointer == v.Pointer) dock.SetStaticOccupant(null);
                    var spots = dock.Parking?.ParkingSpots;
                    for (int i = 0; spots != null && i < spots.Count; i++)
                        if (spots[i]?.OccupantVehicle != null && spots[i].OccupantVehicle.Pointer == v.Pointer) spots[i].SetOccupant(null);
                }
                catch { }
            }
        }

        static bool IsSelfOrNone(LandVehicle occ, LandVehicle v) => occ == null || occ.Pointer == v.Pointer;

        static bool IsHiddenNow(Courier c, LandVehicle v) => (v.transform.position - HiddenPosition(c)).sqrMagnitude < 25f;

        /// <summary>
        /// Park the vehicle in the dock's parking spot, facing the way the game's delivery vans park there (see
        /// Orientation), turned round if the player chose so for this courier and dock.
        /// Returns false if the dock is busy: listed as in use by another vehicle, or physically blocked.
        /// </summary>
        static bool TryPark(LandVehicle v, DockRef r, bool flip)
        {
            var dock = FindDock(r);
            if (dock == null) return false;
            // the dock may still list this same vehicle (stale after hiding / loading): that doesn't count as busy
            if (dock.IsInUse && !(IsSelfOrNone(dock.DynamicOccupant, v) && IsSelfOrNone(dock.StaticOccupant, v))) return false;
            var lot = dock.Parking;
            if (lot == null) return false;
            int idx = -1;
            for (int i = 0; i < lot.ParkingSpots.Count; i++)
                if (lot.ParkingSpots[i]?.OccupantVehicle != null && lot.ParkingSpots[i].OccupantVehicle.Pointer == v.Pointer) { idx = i; break; }
            if (idx < 0) idx = lot.GetRandomFreeSpotIndex();
            if (idx < 0 || idx >= lot.ParkingSpots.Count) return false;
            var spot = lot.ParkingSpots[idx];
            var align = Orientation.For(r.Property, lot, spot);
            if (flip) align = Orientation.Flip(align);
            if (IsBlocked(dock, v, spot, align)) return false;
            if (v.isParked) { try { v.ExitPark(false); } catch { } }
            v.SetVisible(true);
            Freeze(v, false);
            v.Park(null, new ParkData(lot.GUID, idx, align), true);
            _wheelChecks[v.Pointer] = Time.unscaledTime + 5f; // wheel checks every frame for the next few seconds
            return true;
        }

        static readonly Dictionary<IntPtr, float> _wheelChecks = new();
        static readonly HashSet<IntPtr> _guessedWheels = new(); // never record positions the mod only guessed

        /// <summary>A wheel model more than this far from the vehicle has been left behind (e.g. at the hidden spot).</summary>
        const float WheelLeftBehindMetres = 4f;

        static bool WheelsLookRight(LandVehicle v)
        {
            var wheels = v.wheels;
            if (wheels == null || wheels.Count == 0) return false;
            var centre = v.transform.position;
            for (int i = 0; i < wheels.Count; i++)
            {
                var m = wheels[i]?.wheelModel;
                if (m == null || Vector3.Distance(m.position, centre) > WheelLeftBehindMetres) return false;
            }
            return true;
        }

        /// <summary>Record each wheel model's pose relative to the vehicle, once, while they look right.</summary>
        static void CaptureWheels(Courier c, LandVehicle v)
        {
            if (c.WheelPoses != null && c.WheelPoses.Count == (v.wheels?.Count ?? 0)) return;
            if (c.IsHidden || _guessedWheels.Contains(v.Pointer) || !WheelsLookRight(v)) return;
            var t = v.transform;
            var list = new List<float[]>();
            var wheels = v.wheels;
            for (int i = 0; i < wheels.Count; i++)
            {
                var m = wheels[i].wheelModel;
                var p = t.InverseTransformPoint(m.position);
                var q = Quaternion.Inverse(t.rotation) * m.rotation;
                list.Add(new[] { p.x, p.y, p.z, q.x, q.y, q.z, q.w });
            }
            c.WheelPoses = list;
            Store.MarkDirty();
            Mod.Trace($"recorded {list.Count} wheel positions for the {c.VehicleName}");
        }

        /// <summary>
        /// After a hidden trip the wheel models can be left behind far away (the vehicle shows without wheels until the
        /// game next updates them, e.g. when you get in). Put any wheel that's far from the vehicle back where it was
        /// recorded relative to the vehicle, and make sure it's drawn.
        /// </summary>
        static void FixWheels(Courier c, LandVehicle v, string when)
        {
            var wheels = v.wheels;
            if (wheels == null) return;
            var t = v.transform;
            int moved = 0, shown = 0, guessed = 0;
            for (int i = 0; i < wheels.Count; i++)
            {
                var w = wheels[i];
                var m = w?.wheelModel;
                if (m == null) continue;
                try
                {
                    if (Vector3.Distance(m.position, t.position) > WheelLeftBehindMetres)
                    {
                        if (c.WheelPoses != null && i < c.WheelPoses.Count && c.WheelPoses[i]?.Length == 7)
                        {
                            var a = c.WheelPoses[i];
                            m.position = t.TransformPoint(new Vector3(a[0], a[1], a[2]));
                            m.rotation = t.rotation * new Quaternion(a[3], a[4], a[5], a[6]);
                        }
                        else
                        {
                            // no recording yet: put it at the wheel collider's centre, facing along the vehicle
                            var wc = w.wheelCollider;
                            m.position = wc != null ? wc.transform.TransformPoint(wc.center) : w.transform.position;
                            m.rotation = t.rotation;
                            guessed++;
                            _guessedWheels.Add(v.Pointer);
                        }
                        moved++;
                    }
                    foreach (var r in m.GetComponentsInChildren<Renderer>(true))
                        if (r != null && !r.enabled) { r.enabled = true; shown++; }
                    if (!m.gameObject.activeSelf) { m.gameObject.SetActive(true); shown++; }
                }
                catch (Exception e) { Mod.Trace($"wheel fix failed: {e.Message}"); }
            }
            if (moved + shown > 0)
                Mod.Log.Msg($"Fixed {v.VehicleName}'s wheels ({when}): {moved} moved back{(guessed > 0 ? $" ({guessed} approximately: no recorded positions yet)" : "")}, {shown} made visible");
        }

        /// <summary>Wheel checks every frame for a few seconds after parking, then once a second while parked.</summary>
        static void CheckWheels(Courier c, LandVehicle v, bool enforce)
        {
            if (c.IsHidden) return;
            bool recent = _wheelChecks.TryGetValue(v.Pointer, out var until) && Time.unscaledTime < until;
            if (!recent && !enforce) return;
            FixWheels(c, v, recent ? "after parking" : "parked check");
            CaptureWheels(c, v);
        }

        /// <summary>
        /// Physically blocked: another vehicle in the dock's vehicle detector, or another vehicle's collider inside the
        /// space the courier vehicle would take (the dock can report free before a vehicle has fully left).
        /// </summary>
        static bool IsBlocked(LoadingDock dock, LandVehicle v, Il2CppScheduleOne.Map.ParkingSpot spot, EParkingAlignment align)
        {
            try
            {
                var list = dock.VehicleDetector?.vehicles;
                for (int i = 0; list != null && i < list.Count; i++)
                    if (list[i] != null && list[i].Pointer != v.Pointer) return true;
            }
            catch { }
            try
            {
                var pose = v.GetAlignmentTransform(spot.AlignmentPoint, align);
                var half = VehicleHalfExtents(v) + new Vector3(0.3f, 0f, 0.3f);
                var centre = pose.Item1 + pose.Item2 * new Vector3(0f, half.y + 0.2f, 0f);
                foreach (var col in Physics.OverlapBox(centre, half, pose.Item2, ~0, QueryTriggerInteraction.Ignore))
                {
                    var other = col != null ? col.GetComponentInParent<LandVehicle>() : null;
                    if (other != null && other.Pointer != v.Pointer) return true;
                }
            }
            catch (Exception e) { Mod.Trace($"blocked check failed: {e.Message}"); }
            return false;
        }

        static readonly Dictionary<IntPtr, Vector3> _extents = new();

        /// <summary>Half size of the vehicle in its own axes, from its box colliders (cached).</summary>
        static Vector3 VehicleHalfExtents(LandVehicle v)
        {
            if (_extents.TryGetValue(v.Pointer, out var e)) return e;
            var t = v.transform;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            foreach (var bc in v.GetComponentsInChildren<BoxCollider>(true))
            {
                if (bc == null || bc.isTrigger) continue;
                for (int i = 0; i < 8; i++)
                {
                    var sign = new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1);
                    var local = t.InverseTransformPoint(bc.transform.TransformPoint(bc.center + Vector3.Scale(bc.size * 0.5f, sign)));
                    min = Vector3.Min(min, local); max = Vector3.Max(max, local);
                }
            }
            e = float.IsInfinity(min.x) ? new Vector3(1.1f, 1f, 2.5f) : (max - min) * 0.5f;
            _extents[v.Pointer] = e;
            return e;
        }

        // ---------------------------------------------------------------- the cycle

        static float _nextEnforce;
        static readonly HashSet<string> _missingWarned = new();
        static float _restoreViewUntil = -1f;

        /// <summary>
        /// Runs after the game's update each frame: turns a courier vehicle's "enter" prompt into a label so it can't
        /// be entered, and after being put out of one, makes sure the player's hands and body are visible again.
        /// </summary>
        public static void LockVehicles()
        {
            if (Store.Data == null) return;
            foreach (var c in Store.Data.Couriers)
            {
                var v = FindVehicle(c.VehicleGuid);
                var io = v != null ? v.intObj : null;
                if (io == null) continue;
                io.SetMessage($"Courier ({c.HandlerName})");
                io.SetInteractableState(Il2CppScheduleOne.Interaction.InteractableObject.EInteractableState.Label);
            }
            if (_restoreViewUntil > 0)
            {
                var player = Il2CppScheduleOne.PlayerScripts.Player.Local;
                if (player != null && !player.IsInVehicle)
                {
                    try { PlayerSingleton<Il2CppScheduleOne.PlayerScripts.PlayerInventory>.Instance?.SetViewmodelVisible(true); } catch { }
                    try { player.SetVisible(true); } catch { }
                    try { player.ApplyThirdPersonMeshVisibility(); } catch { }
                }
                if (Time.unscaledTime > _restoreViewUntil) _restoreViewUntil = -1f;
            }
        }

        static void UnlockVehicle(LandVehicle v)
        {
            try { v?.intObj?.SetInteractableState(Il2CppScheduleOne.Interaction.InteractableObject.EInteractableState.Default); } catch { }
        }

        public static void Tick()
        {
            if (Store.Data == null) return;
            long now = Now;
            bool enforce = Time.unscaledTime >= _nextEnforce;
            if (enforce) _nextEnforce = Time.unscaledTime + 1f;
            if (enforce) RepairDuplicateEmployees();

            foreach (var c in Store.Data.Couriers)
            {
                var v = FindVehicle(c.VehicleGuid);
                if (v == null)
                {
                    if (_missingWarned.Add(c.Id)) Mod.Log.Warning($"Courier {c.Id}: vehicle {c.VehicleName} not found (yet)");
                    continue;
                }

                // You can't use a courier vehicle: its "enter" prompt is replaced (see LockVehicles); if you still get
                // in, you're put back out and your model and hands are shown again.
                try
                {
                    if (v.LocalPlayerIsDriver || v.IsOccupied && v.localPlayerSeat != null)
                    {
                        v.ExitVehicle();
                        _restoreViewUntil = Time.unscaledTime + 1.5f;
                        Mod.Msg("That vehicle is working as a courier.");
                    }
                }
                catch { }

                bool parkedUnpaid = c.Unpaid && c.State == CourierState.AtOrigin; // handler is out, vehicle parked at home
                if (enforce)
                {
                    var h = FindHandler(c.HandlerGuid);
                    if (h != null)
                    {
                        CheckPay(c, v, h);
                        parkedUnpaid = c.Unpaid && c.State == CourierState.AtOrigin;
                        if (!parkedUnpaid) KeepOffDuty(h);
                        else if (!h.isVisible) h.SetVisible(true); // out of the vehicle: make sure they're drawn
                    }
                    if (c.IsHidden && !IsHiddenNow(c, v)) Hide(c, v); // e.g. after loading a save
                }
                CheckWheels(c, v, enforce);

                switch (c.State)
                {
                    case CourierState.AtOrigin when parkedUnpaid:
                        break; // stays home until paid
                    case CourierState.AtOrigin when now >= c.UntilMinute:
                        Depart(c, v, CourierState.ToDestination, c.Origin, c.Destination);
                        break;
                    case CourierState.AtDestination when now >= c.UntilMinute:
                        Depart(c, v, CourierState.ToOrigin, c.Destination, c.Origin);
                        break;
                    case CourierState.ToDestination when now >= c.UntilMinute:
                    case CourierState.WaitingAtDestination:
                        Arrive(c, v, c.Destination, CourierState.AtDestination, CourierState.WaitingAtDestination);
                        break;
                    case CourierState.ToOrigin when now >= c.UntilMinute:
                    case CourierState.WaitingAtOrigin:
                        Arrive(c, v, c.Origin, CourierState.AtOrigin, CourierState.WaitingAtOrigin);
                        break;
                }
            }
        }

        static void Depart(Courier c, LandVehicle v, CourierState travelling, DockRef from, DockRef to)
        {
            Hide(c, v);
            c.State = travelling;
            c.LegStart = Now;
            c.UntilMinute = Now + TravelMinutes(from, to);
            Store.MarkDirty();
            Mod.Trace($"courier {c.Id} left {DockLabel(from)} for {DockLabel(to)}, arriving in {c.UntilMinute - Now} min");
        }

        static float _nextParkTry;

        static void Arrive(Courier c, LandVehicle v, DockRef dock, CourierState parked, CourierState waiting)
        {
            if (c.State == waiting && Time.unscaledTime < _nextParkTry) return; // busy dock: try once a second
            _nextParkTry = Time.unscaledTime + 1f;
            bool flip = dock == c.Origin ? c.FlipAtOrigin : c.FlipAtDestination;
            if (TryPark(v, dock, flip))
            {
                c.State = parked;
                c.UntilMinute = Now + Math.Max(1, c.WaitMinutes);
                Store.MarkDirty();
                if (c.Unpaid && parked == CourierState.AtOrigin)
                {
                    ReturnHandler(FindHandler(c.HandlerGuid));
                    Mod.Trace($"courier {c.Id} home at {DockLabel(dock)} unpaid: {c.HandlerName} got out");
                }
                else Mod.Trace($"courier {c.Id} parked at {DockLabel(dock)} for {c.WaitMinutes} min");
            }
            else if (c.State != waiting)
            {
                c.State = waiting;
                Store.MarkDirty();
                Mod.Trace($"courier {c.Id} waiting for {DockLabel(dock)} (busy)");
            }
        }

        // ---------------------------------------------------------------- pay

        /// <summary>Game minutes a handler may show as unpaid before the mod pays from the locker / sends them home.</summary>
        const int PayGraceMinutes = 30;

        /// <summary>
        /// Daily wages. The game normally pays employees from their home locker; a handler riding along may be skipped,
        /// so if they still show as unpaid after a short grace the mod pays the wage from their locker itself. If the
        /// locker can't cover it, the courier heads home, parks, and the handler gets out until paid (checked every
        /// second, so adding cash to the locker gets them going again).
        /// </summary>
        static void CheckPay(Courier c, LandVehicle v, Packager h)
        {
            long now = Now;
            if (h.PaidForToday)
            {
                c.NotPaidSince = -1;
                if (c.Unpaid) Resume(c, h);
                return;
            }
            if (c.NotPaidSince < 0) { c.NotPaidSince = now; Store.MarkDirty(); return; }
            if (now - c.NotPaidSince < PayGraceMinutes) return;
            if (TryPayFromLocker(h))
            {
                c.NotPaidSince = -1;
                Mod.Trace($"courier {c.Id}: paid {c.HandlerName}'s wage from the locker");
                if (c.Unpaid) Resume(c, h);
                return;
            }
            if (!c.Unpaid) GoHomeUnpaid(c, v, h);
        }

        public static float LockerCash(Packager h)
        {
            try { var home = h.GetHome(); return home != null ? home.GetCashSum() : 0f; } catch { return 0f; }
        }

        static bool TryPayFromLocker(Packager h)
        {
            try
            {
                var home = h.GetHome();
                if (home == null) return false;
                float wage = h.DailyWage, before = home.GetCashSum();
                if (before < wage) return false;
                h.RemoveDailyWage();
                if (home.GetCashSum() > before - wage + 0.01f) home.RemoveCash(wage); // in case that didn't take it from the locker
                h.SetIsPaid();
                return true;
            }
            catch (Exception e) { Mod.Log.Warning($"Paying {h.FullName} failed: {e.Message}"); return false; }
        }

        static void GoHomeUnpaid(Courier c, LandVehicle v, Packager h)
        {
            c.Unpaid = true;
            Store.MarkDirty();
            Mod.Log.Msg($"{c.HandlerName} hasn't been paid (not enough cash in their locker): the {c.VehicleName} is heading home to {DockLabel(c.Origin)}");
            switch (c.State)
            {
                case CourierState.AtOrigin:
                    ReturnHandler(h);
                    Mod.Trace($"courier {c.Id} home at {DockLabel(c.Origin)} unpaid: {c.HandlerName} got out");
                    break;
                case CourierState.AtDestination:
                case CourierState.WaitingAtDestination:
                    Depart(c, v, CourierState.ToOrigin, c.Destination, c.Origin);
                    break;
                case CourierState.ToDestination: // turn round: back takes as long as it has driven so far
                    long driven = Math.Max(5, Now - c.LegStart);
                    c.State = CourierState.ToOrigin;
                    c.LegStart = Now;
                    c.UntilMinute = Now + driven;
                    break;
                // ToOrigin / WaitingAtOrigin: already on the way home
            }
        }

        static void Resume(Courier c, Packager h)
        {
            c.Unpaid = false;
            if (c.State == CourierState.AtOrigin)
            {
                KeepOffDuty(h);
                c.UntilMinute = Now + Math.Max(1, c.WaitMinutes);
            }
            Store.MarkDirty();
            Mod.Log.Msg($"{c.HandlerName} is paid: the {c.VehicleName} courier is back on duty");
        }

        /// <summary>
        /// Repair: an earlier version re-registered returned handlers, listing them twice in their property's employee
        /// list (shown twice, taking an extra slot, and saved twice). Keep the first entry and fix their index.
        /// </summary>
        public static void RepairDuplicateEmployees()
        {
            foreach (var p in Owned())
            {
                var emps = p.Employees;
                if (emps == null || emps.Count < 2) continue;
                var seen = new HashSet<IntPtr>();
                for (int i = 0; i < emps.Count; i++)
                {
                    var e = emps[i];
                    if (e == null) continue;
                    if (seen.Add(e.Pointer)) continue;
                    string name = e.FullName;
                    emps.RemoveAt(i);
                    i--;
                    int first = emps.IndexOf(e);
                    if (first >= 0) e._EmployeeIndex_k__BackingField = first;
                    Mod.Log.Msg($"Removed a duplicate entry for {name} at {PropName(p)} (employee slot {first})");
                }
            }
        }

        /// <summary>While on courier duty the handler does no handler work and is out of sight (riding along).</summary>
        static void KeepOffDuty(Packager h)
        {
            try
            {
                h.SetIdle(true); // re-asserted every second: the game may put them back to work
                if (h.isVisible) h.SetVisible(false);
            }
            catch (Exception e) { Mod.Log.Warning($"Could not keep handler off duty: {e.Message}"); }
        }

        // ---------------------------------------------------------------- assigning

        public static string Assign(LandVehicle v, Packager h, DockRef origin, DockRef dest, int waitMinutes)
        {
            if (Store.Data == null) return "Load a save first.";
            if (IsCourierVehicle(v)) return "That vehicle is already a courier.";
            if (IsCourierHandler(h)) return "That handler is already a courier.";
            if (origin == null) return "The vehicle must be parked in one of your loading docks.";
            if (dest == null || (dest.Property == origin.Property && dest.Index == origin.Index)) return "Pick a different destination dock.";
            if (LockerCash(h) <= 0f) return $"{NameOf(h)} has no cash in their locker: put some in before making them a courier.";
            var c = new Courier
            {
                VehicleGuid = v.GUID.ToString(), VehicleName = NameOf(v),
                HandlerGuid = h.GUID.ToString(), HandlerName = NameOf(h),
                Origin = origin, Destination = dest, WaitMinutes = waitMinutes,
                State = CourierState.AtOrigin, UntilMinute = Now + waitMinutes,
            };
            Store.Data.Couriers.Add(c);
            CaptureWheels(c, v); // parked by you: the wheels are right now
            Store.MarkDirty();
            KeepOffDuty(h);
            Mod.Trace($"courier {c.Id} assigned: {c.HandlerName} with {c.VehicleName}, {DockLabel(origin)} <-> {DockLabel(dest)}, wait {waitMinutes} min");
            return null;
        }

        /// <summary>Unassign and Change handler only work while the courier is parked at its home (origin) dock.</summary>
        static string NotHomeReason(Courier c) => c.State == CourierState.AtOrigin ? null
            : $"Only while the {c.VehicleName} is parked at its home dock ({DockLabel(c.Origin)}). It's {Describe(c)}.";

        /// <summary>
        /// Stop a courier (only at its home dock): the vehicle stays parked there with its cargo and is the player's
        /// again; the handler goes back to work as a normal employee.
        /// </summary>
        public static string Unassign(Courier c)
        {
            var why = NotHomeReason(c);
            if (why != null) return why;
            UnlockVehicle(FindVehicle(c.VehicleGuid));
            ReturnHandler(FindHandler(c.HandlerGuid));
            Store.Data.Couriers.Remove(c);
            Store.MarkDirty();
            Mod.Trace($"courier {c.Id} unassigned");
            return null;
        }

        /// <summary>The handler goes back to work as a normal employee at their property.</summary>
        static void ReturnHandler(Employee h)
        {
            if (h == null) return;
            try
            {
                h.SetVisible(true);
                h.SetIdle(false);
                // Not AssignProperty: they are still registered there, and calling it again added them to the
                // property's employee list a second time.
                _showUntil[h.GUID.ToString()] = Time.unscaledTime + 10f;
            }
            catch (Exception e) { Mod.Log.Warning($"Could not return handler: {e.Message}"); }
        }

        static readonly Dictionary<string, float> _showUntil = new();

        /// <summary>
        /// For a few seconds after a handler gets out, keep making sure they're drawn: once they stayed invisible until
        /// something made the game redraw them. Called every frame from the mod's update.
        /// </summary>
        public static void KeepReturnedHandlersVisible()
        {
            if (_showUntil.Count == 0) return;
            foreach (var guid in new List<string>(_showUntil.Keys))
            {
                if (Time.unscaledTime > _showUntil[guid]) { _showUntil.Remove(guid); continue; }
                var h = FindHandler(guid);
                if (h == null || IsCourierHandler(h) && !(Store.Data.Couriers.Find(c => c.HandlerGuid == guid) is { Unpaid: true, State: CourierState.AtOrigin })) continue;
                try
                {
                    if (!h.isVisible) { h.SetVisible(true); Mod.Trace($"{h.FullName} was invisible after getting out: shown again"); }
                    var av = h.Avatar;
                    if (av != null && !av.gameObject.activeSelf) { av.gameObject.SetActive(true); Mod.Trace($"{h.FullName}'s model was switched off: switched on"); }
                }
                catch { }
            }
        }

        /// <summary>Swap the courier's handler: the old one goes back to work, the new one rides along.</summary>
        public static string ChangeHandler(Courier c, Packager h)
        {
            if (h == null) return "Pick the new handler in step 2 first.";
            if (h.GUID.ToString() == c.HandlerGuid) return $"{NameOf(h)} is already this courier's handler.";
            if (IsCourierHandler(h)) return $"{NameOf(h)} is already a courier.";
            var why = NotHomeReason(c);
            if (why != null) return why;
            if (LockerCash(h) <= 0f) return $"{NameOf(h)} has no cash in their locker: put some in first.";
            var old = FindHandler(c.HandlerGuid);
            string oldName = c.HandlerName;
            ReturnHandler(old);
            c.HandlerGuid = h.GUID.ToString();
            c.HandlerName = NameOf(h);
            if (c.Unpaid) { c.Unpaid = false; c.UntilMinute = Now + Math.Max(1, c.WaitMinutes); } // pay is checked for the new handler
            c.NotPaidSince = -1;
            KeepOffDuty(h);
            Store.MarkDirty();
            Mod.Trace($"courier {c.Id} handler changed: {oldName} -> {c.HandlerName}");
            return null;
        }

        /// <summary>Turn the courier round at the dock it's parked at (remembered for that end of the route).</summary>
        public static string TurnRound(Courier c)
        {
            var v = FindVehicle(c.VehicleGuid);
            if (v == null) return "Vehicle not found.";
            bool atOrigin;
            if (c.State == CourierState.AtOrigin) atOrigin = true;
            else if (c.State == CourierState.AtDestination) atOrigin = false;
            else return "Turn it round while it's parked at a dock.";
            bool flip = !(atOrigin ? c.FlipAtOrigin : c.FlipAtDestination);
            var dock = atOrigin ? c.Origin : c.Destination;
            if (!TryPark(v, dock, flip)) return "Couldn't turn it round: something is in the way.";
            if (atOrigin) c.FlipAtOrigin = flip; else c.FlipAtDestination = flip;
            Store.MarkDirty();
            Mod.Trace($"courier {c.Id} turned round at {DockLabel(dock)}");
            return null;
        }

        public static string Describe(Courier c)
        {
            long left = Math.Max(0, c.UntilMinute - Now);
            if (c.Unpaid)
                return c.State == CourierState.AtOrigin
                    ? $"UNPAID: parked at {DockLabel(c.Origin)}, {c.HandlerName} is out until their locker covers the wage"
                    : $"UNPAID: heading home to {DockLabel(c.Origin)}" + (c.State == CourierState.ToOrigin ? $", {left} min" : " (dock busy)");
            return c.State switch
            {
                CourierState.AtOrigin => $"loading at {DockLabel(c.Origin)}, leaves in {left} min",
                CourierState.ToDestination => $"driving to {DockLabel(c.Destination)}, {left} min",
                CourierState.WaitingAtDestination => $"waiting for {DockLabel(c.Destination)} (busy)",
                CourierState.AtDestination => $"unloading at {DockLabel(c.Destination)}, leaves in {left} min",
                CourierState.ToOrigin => $"driving back to {DockLabel(c.Origin)}, {left} min",
                CourierState.WaitingAtOrigin => $"waiting for {DockLabel(c.Origin)} (busy)",
                _ => c.State.ToString(),
            };
        }
    }
}
