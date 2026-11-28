# Couriers (Schedule I, MelonLoader)

Hired handlers on courier duty: a vehicle you own shuttles goods between loading docks at two of your properties,
leaving on a timer. Your existing handlers load and unload it through their normal dock routes.

See [DESIGN.md](DESIGN.md) for the agreed rules, findings from the game's code, open questions and the build order.
Recommended alongside: [schedule1_logistics](https://github.com/jwilmarth/schedule1_logistics) (6 routes per handler,
+1 employee at properties with a loading dock).

## Status: prototype (build-order steps 1, 2 and 4)

- **Couriers window:** F11, or the **Couriers** app on the phone.
  - Lists your couriers with their route, wait time (adjustable in 15-minute steps) and what they're doing.
  - **New courier:** pick a vehicle you own that's parked in one of your loading docks (that dock becomes the origin),
    a handler with cash in their locker (shown on each handler), a destination dock and the wait time.
  - **Change handler** (only while parked at its home dock): pick another handler in step 2, then press it on the
    courier: the old handler goes back to work and the new one rides along.
  - **Turn round:** while it's parked at a dock, park it the other way round there (remembered for that end).
  - **Unassign** (only while parked at its home dock): the vehicle is yours again where it stands; the handler goes
    back to work at their property.
- **The cycle:** wait at the origin (handlers load) -> leave -> travel -> park at the destination dock, or wait out of
  sight while it's busy -> wait (handlers unload) -> travel back -> repeat. Leftover cargo rides along.
- **Virtual travel:** while travelling or waiting for a dock, the vehicle is hidden and frozen far off the map; trip time
  is distance / speed (`TravelMetresPerGameMinute`, default 20, clamped to 15-240 game minutes).
- **Time** is counted in game minutes by the mod (across midnights and sleeping) and saved, so trips continue across
  sessions.
- **Parking direction:** like the game's delivery vans: forwards at every dock except the Bungalow and the Storage
  Unit, where they back in. A dock where a delivery van has been seen parked uses that van's direction instead (saved
  in `UserData\Couriers\dock_orientation.json`). **Turn round** overrides it per courier.
- **Busy docks:** a dock counts as busy if the game lists it in use, a vehicle is in its detector, or any other vehicle
  is in the space the courier would take.
- **Pay:** the handler's daily wage comes from their locker. If the game hasn't paid them 30 game minutes into the day,
  the mod pays from the locker itself. If the locker can't cover it, the courier heads home (turning round if it's on
  the way out), parks at its home dock, and the handler gets out; it carries on by itself once they're paid (put cash
  in their locker). A handler with an empty locker can't be made a courier.
- **The handler** is kept idle and out of sight while on duty (riding along).
- **The vehicle** can't be driven: getting in puts you back out.
- **Saving:** per save, in `UserData\Couriers\<steamid>_<SaveGame_N>.json`, written only when the game saves, so it
  always matches the world. Couriers set up or changed after the last game save are gone after a reload, like
  everything else.

Not yet: firing a courier's handler, map markers, real AI driving, clipboard assignment.

**Before removing the mod**, unassign all couriers (at their home docks): a courier vehicle that's travelling sits
hidden far off the map.

## Testing checklist (use a test copy of your world)

1. Park a vehicle you own in a loading dock at one property; make sure you have a free handler.
2. F11 (or the phone app) -> pick the vehicle, the handler, a destination dock at another property, a short wait
   (15 min) -> **Start courier**.
3. Give a handler at the origin a route **storage -> origin dock**, and one at the destination **destination dock ->
   storage** (vehicle storage filters limit what gets loaded).
4. Watch: the vehicle should leave when the wait ends, reappear parked at the destination after the trip time, get
   unloaded, and come back. The window shows the state and minutes left.
5. Park something else in the destination dock and check the courier waits, then arrives once it's free.
6. Try to drive the courier vehicle (you should be put back out).
7. Save and reload mid-trip; the courier should continue.
8. **Unassign** the courier: vehicle back at the origin dock, handler back to work.

The log (`MelonLoader\Latest.log`) shows `[trace]` lines for each departure, arrival and wait.

## Building

Requirements: .NET SDK 6 or newer, Schedule I with MelonLoader 0.7.x installed and run once.

```bash
dotnet build -c Release
```

The build copies `Couriers.dll` into the game's `Mods` folder (moving a locked old copy to `ModsOld` if the game is
running). Set the game folder with `-p:GameDir="C:\path\to\Schedule I"` if needed.
