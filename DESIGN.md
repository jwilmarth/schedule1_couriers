# Couriers: design

A courier is a hired **Handler** put on courier duty with a vehicle you own. It shuttles goods between a loading dock
at one property and a loading dock at another. Your existing handlers do all loading and unloading.

Single-player only for now. Recommended alongside: [schedule1_logistics](https://github.com/jwilmarth/schedule1_logistics)
(6 routes per handler, +1 employee at properties with a loading dock).

## Rules

### Becoming a courier
- Park any vehicle you own in a loading dock (this becomes the **origin dock**) and assign a hired Handler to it.
- Prototype: assign in a **phone app**. Later: in the Handler's **clipboard** panel.
- From then on the vehicle belongs to the courier; the player can't drive or use it.
- The only way to recognise a courier vehicle is its **map marker** (and whatever colour the player paints it).

### The route
- **Shuttle only:** origin dock and one destination dock, back and forth. No multi-stop routes.
- It parks only in its designated docks, because handler routes are tied to specific docks.
- Docks can be shared with other couriers and deliveries: first come, first served.

### Timing
- One **wait timer** per courier, used at **both** ends: when it runs out, the courier leaves, however much has been
  loaded or unloaded. Leftover cargo rides along; managing throughput is the player's job.
- Trip and wait times count in **game minutes**, so sleeping and skipping time move couriers along (like deliveries and drying).

### Loading and unloading
- Done entirely by handlers: storage -> dock routes at the loading end, dock -> storage routes at the unloading end.
- What gets loaded is controlled with the **vehicle's storage filters** and **route filters**.
- Avoiding loops (handlers unloading a courier at the same dock they load it) is up to the player, using filters and
  whitelists as in the base game.

### Docks occupied
- If the destination (or origin) dock is occupied on arrival, the courier enters a **waiting state**: it stays out of
  sight and appears the moment the dock frees up (deliveries sometimes do the same).

### Travel
- **Prototype: virtual travel.** The vehicle leaves the dock, is hidden for a travel time based on distance, then
  appears parked at the destination dock.
- **Later: real AI driving** when the player is nearby: visible, non-interactive, reacts to traffic, can get stuck if
  blocked (like other vehicles; sleeping resolves it). No visible driver (you can't see into vehicles in this game).

### Pay
- The courier keeps its **locker** (Home) and stays registered to its **home property**, wherever its runs take it.
- Paid daily from the locker like any employee. Couriers never walk to their locker, so the mod takes the daily wage itself.
- **If unpaid** (or no locker assigned): the courier finishes the leg it's on and parks. At the next departure it
  stops; the **vehicle stays parked where it is** and the courier **joins the employee crowd at its home property**
  (the game's normal unpaid idle and "not paid" dialogue). Once paid, it returns to the vehicle and resumes with a
  fresh timer.

### Unassigning and firing
- **Unassigned mid-trip:** the vehicle returns to the origin with its cargo; the handler returns to the property as an
  unassigned employee.
- **Fired:** the vehicle returns to the origin and is handed back to the player.

### Map
- A location marker per courier vehicle, no status. Refreshed often (the game's markers for player vehicles update
  rarely and drift out of date).

## Findings from the game code (0.4.7f12)

Confirmed in game:
- Handlers can route **from** a vehicle parked in a loading dock to storage, and **to** it from storage, for delivery
  vans and player-owned vehicles alike. Vehicle storage filters limit what handlers load.

From the decompiled interop assemblies (signatures only; method bodies are native):
- `Delivery.LoadingDock` is a transit entity (input/output slots, access points, `IsAcceptingItems`). It has a
  `StaticOccupant` (set for delivery vans) and a `DynamicOccupant` found by a `VehicleDetector` (any parked vehicle),
  plus its own `ParkingLot`. `Property.LoadingDocks` lists a property's docks.
- `Map.ParkingLot` / `ParkingSpot`: free-spot queries and per-spot occupant.
- `Vehicles.LandVehicle`: `Storage`, `IsPlayerOwned`, `Park(...)` / `ExitPark(...)`, `AlignTo(...)`,
  `SetTransform(...)`, `SetVisible(bool)`, `Agent`, seats, `TeleportToNavMesh`.
- `Vehicles.AI.VehicleAgent`: `Navigate(position, settings, callback)` with a result callback, road-graph pathing,
  sensors, overtaking, speed zones, stuck detection, reversing, and a **kinematic mode** for vehicles far from the player.
- `Delivery.DeliveryInstance` / `DeliveryVehicle`: deliveries count down `TimeUntilArrival` in game minutes and the van
  is then **placed** at the dock (`DeliveryVehicle.Activate`), i.e. virtual travel. The manager tracks minutes since a
  van was emptied.
- `NPCs.NPC`: `EnterVehicle(...)`, `ExitVehicle()`, `CurrentVehicle`; police drive with `VehiclePatrolBehaviour`.
- `Employees.Employee`: `DailyWage`, `PaidForToday`, `IsPayAvailable()`, `RemoveDailyWage()`, `SetIsPaid()`,
  `CanWork()`, `GetHome()`, `WorkIssues`, `NotPaidDialogue`, `BedNotAssignedDialogue`, wait-outside idle.
  `EmployeeHome` (locker): `Storage`, `GetCashSum()`, `RemoveCash(float)`.
- `EEmployeeType` has exactly four types (Botanist, Handler, Chemist, Cleaner); a new type would be a large, risky
  change, hence Handler-on-courier-duty.

## Open technical questions (prototype)
1. Pausing a handler's normal behaviour safely while on courier duty (and whether the game's employee code fights it).
2. Daily pay from the locker without the courier visiting it.
3. Locking the vehicle against player use; hiding or moving it during virtual trips without breaking vehicle tracking
   or saving.
4. The game's map marker system.
5. Saving courier state per save.

## Engineering rules (learned the hard way in another mod)
- Avoid Harmony hooks on game functions where possible; prefer the mod's own update. If the game errors inside a
  hooked function, the error can't unwind through the .NET hook and the game aborts.
- Never search the whole scene often (`FindObjectsOfType` with inactive objects is expensive); cache and search rarely.
- Guard every callback the game calls directly (button clicks, input/exit listeners).
- Log short `[trace]` breadcrumbs for notable actions so crashes can be traced.

## Build order
1. Phone app: assign a handler and a parked vehicle; pick the destination dock.
2. Virtual trips on the timer; arrival parking; waiting for an occupied dock.
3. Daily pay and the unpaid behaviour; unassign/fire handling.
4. Per-save saving.
5. Map markers.
6. Real AI driving near the player.
7. Clipboard assignment.
