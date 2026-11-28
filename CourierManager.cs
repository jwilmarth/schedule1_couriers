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
            // The dock's occupant field can be empty or stale right after the mod parks a vehicle (e.g. after
            // Unassign), so also accept a vehicle parked in the dock's lot or listed in one of its spots.
            var lot = v.isParked ? v.CurrentParkingLot : null;
            foreach (var (r, d) in AllDocks())
            {
                var occ = d.DynamicOccupant;
                if (occ != null && occ.Pointer == v.Pointer) return r;
                var parking = d.Parking;
                if (parking == null) continue;
                if (lot != null && lot.Pointer == parking.Pointer) return r;
                var spots = parking.ParkingSpots;
                for (int i = 0; spots != null && i < spots.Count; i++)
                    if (spots[i]?.OccupantVehicle != null && spots[i].OccupantVehicle.Pointer == v.Pointer) return r;
            }
            return null;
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
            return true;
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

                if (enforce)
                {
                    var h = FindHandler(c.HandlerGuid);
                    if (h != null) KeepOffDuty(h);
                    if (c.IsHidden && !IsHiddenNow(c, v)) Hide(c, v); // e.g. after loading a save
                }

                switch (c.State)
                {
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
                Mod.Trace($"courier {c.Id} parked at {DockLabel(dock)} for {c.WaitMinutes} min");
            }
            else if (c.State != waiting)
            {
                c.State = waiting;
                Store.MarkDirty();
                Mod.Trace($"courier {c.Id} waiting for {DockLabel(dock)} (busy)");
            }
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
            var c = new Courier
            {
                VehicleGuid = v.GUID.ToString(), VehicleName = NameOf(v),
                HandlerGuid = h.GUID.ToString(), HandlerName = NameOf(h),
                Origin = origin, Destination = dest, WaitMinutes = waitMinutes,
                State = CourierState.AtOrigin, UntilMinute = Now + waitMinutes,
            };
            Store.Data.Couriers.Add(c);
            Store.MarkDirty();
            KeepOffDuty(h);
            Mod.Trace($"courier {c.Id} assigned: {c.HandlerName} with {c.VehicleName}, {DockLabel(origin)} <-> {DockLabel(dest)}, wait {waitMinutes} min");
            return null;
        }

        /// <summary>
        /// Stop a courier: the vehicle goes back to its origin dock with its cargo (or next to it if the dock is busy)
        /// and is the player's again; the handler returns to the property as a normal employee.
        /// </summary>
        public static void Unassign(Courier c)
        {
            var v = FindVehicle(c.VehicleGuid);
            UnlockVehicle(v);
            if (v != null && (c.IsHidden || c.State == CourierState.AtDestination))
            {
                if (!TryPark(v, c.Origin, c.FlipAtOrigin))
                {
                    var dock = FindDock(c.Origin);
                    var entry = dock?.Parking?.EntryPoint;
                    v.SetVisible(true);
                    Freeze(v, false);
                    if (entry != null) v.SetTransform(entry.position + Vector3.up * 0.5f, entry.rotation);
                }
            }
            ReturnHandler(FindHandler(c.HandlerGuid));
            Store.Data.Couriers.Remove(c);
            Store.MarkDirty();
            Mod.Trace($"courier {c.Id} unassigned");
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
            }
            catch (Exception e) { Mod.Log.Warning($"Could not return handler: {e.Message}"); }
        }

        /// <summary>Swap the courier's handler: the old one goes back to work, the new one rides along.</summary>
        public static string ChangeHandler(Courier c, Packager h)
        {
            if (h == null) return "Pick the new handler in step 2 first.";
            if (h.GUID.ToString() == c.HandlerGuid) return $"{NameOf(h)} is already this courier's handler.";
            if (IsCourierHandler(h)) return $"{NameOf(h)} is already a courier.";
            var old = FindHandler(c.HandlerGuid);
            string oldName = c.HandlerName;
            ReturnHandler(old);
            c.HandlerGuid = h.GUID.ToString();
            c.HandlerName = NameOf(h);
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
