# NINA.Equipment Architecture

## Purpose

`NINA.Equipment` is the hardware integration layer. It defines device abstractions and implements concrete adapters for cameras, mounts, focusers, guiders, domes, switches, weather devices, GNSS sources, planetarium integrations, and vendor SDK wrappers.

Build shape from `NINA.Equipment.csproj`:

- Target framework: `net10.0-windows`
- Output type: `Library`
- WPF enabled

## Top-Level Structure

- `Interfaces/`
  Device contracts such as `ICamera`, `ITelescope`, `IFocuser`, `IGuider`, `IDome`, `ISwitchHub`, `IWeatherData`, plus factories like `IGnssFactory` and `IPlanetariumFactory`.
- `Equipment/`
  Concrete implementations grouped by device category:
  - `MyCamera`
  - `MyTelescope`
  - `MyFocuser`
  - `MyFilterWheel`
  - `MyGuider`
  - `MyDome`
  - `MySwitch`
  - `MyFlatDevice`
  - `MyWeatherData`
  - `MyGPS`
  - `MyPlanetarium`
  - `MyRotator`
  - `MySafetyMonitor`
- `SDK/`
  Native/vendor interop wrappers for camera, focuser, filter wheel, flat device, rotator and telescope SDKs.
- `Utility/`
  Discovery and integration helpers such as `ASCOMInteraction` and `AlpacaInteraction`.
- `Exceptions/` and `Model/`
  Equipment-specific support types.

## Implementation Pattern

The project follows a clear pattern:

- interfaces define the device surface
- category folders contain concrete implementations
- discovery helpers instantiate those implementations
- SDK folders isolate vendor-specific interop

Examples from the code:

- `Utility/ASCOMInteraction.cs`
  Enumerates installed ASCOM drivers and creates `AscomCamera`, `AscomTelescope`, `AscomFilterWheel`, `AscomFocuser`, and related wrappers.
- `Utility/AlpacaInteraction.cs`
  Discovers network devices through `AlpacaDiscovery.GetAscomDevicesAsync(...)`, wraps them in the same adapter types, and also exposes direct Alpaca clients such as `AlpacaDirectCamera`.
- `Equipment/MyCamera/GenericCamera.cs`
  Provides a reusable `ICamera` implementation on top of an `IGenericCameraSDK`.
- `Equipment/MyCamera/FileCamera.cs`
  Provides a non-hardware camera implementation backed by files on disk.
- `Equipment/MyGuider/MGENGuider.cs`
  Adapts the `NINA.MGEN.IMGEN` library into the guider abstraction.
- `Equipment/MyGuider/Internal/`
  pins-only: the Internal Guider, which hosts the guiding engine `NINA.GuideEngine` as a NINA guider and takes its
  frames from the guide camera slot (`IGuideCameraMediator`). One instance, created through DI and listed by the
  guider chooser; its files keep their author's layout (own `.editorconfig`). See
  [`NINA.GuideEngine/ARCHITECTURE.md`](../NINA.GuideEngine/ARCHITECTURE.md#host-boundary).
  The guide loop runs on a thread of its own (`LoopThread`; `PINS_GUIDE_LOOP=pool` in the environment puts it back on
  the thread pool), and so does everything between a frame and the end of its pulses. `GuideCameraSource` keeps the
  context across the capture. `MountPulseOutput` and `CameraSt4PulseOutput` (`MountAdapters.cs`) write the pulse to an
  INDI mount, to the native OnStepX driver or to an INDI camera's ST4 port on the calling thread (a synchronous write
  that returns once the command is out) and wait for its end through `IClock`, on that thread. The pulse's own time
  and the limit of the wait for its end run on the monotonic clock; whether the pulse has ended is still judged on the
  date (`PulseGuideTracker`, the OnStepX driver's pulse end). Sending an INDI pulse on the loop thread relies on the INDI receive loops having threads of their own: with the
  receive loop on the thread pool, the end of a pulse could arrive late enough to be taken for the answer to the next
  one. An ASCOM or Alpaca mount is called on the thread pool, as its call can block for the whole pulse.
- `Interfaces/IAdvancedGuider.cs`, `IGuidingCoach.cs`, `IGuideIncidentRecorder.cs`, `IGuideLogArchive.cs` and `Equipment/MyGuider/Advanced/`
  pins-only: optional extensions of `IGuider` for the internal guider, through which UIs read live frames, guide steps,
  calibration, statistics, alerts and settings, run the Guiding Coach and the incident recorder, and read the guide logs. UIs find them with
  `guiderMediator.GetDevice() as IAdvancedGuider`. The DTOs in `MyGuider/Advanced` are plain JSON-serializable classes
  and the vocabularies (states, event types, codes) are string constants. The contract has no version: its implementer
  and its consumers (the Touch-N-Stars plugin) are built together with pins.
- `Equipment/MyPlanetarium/PlanetariumFactory.cs` and `Equipment/MyGPS/GnssFactory.cs`
  Select concrete external integrations from profile settings.

## ASCOM, Alpaca, And Native SDKs

The code supports multiple backends in parallel:

- ASCOM COM drivers through `ASCOMInteraction`
- Alpaca discovery and direct network clients through `AlpacaInteraction`
- native vendor SDKs under `SDK/*`
- file-based or built-in utility devices like `FileCamera`

The `Equipment/AscomDevice.cs` base class is the shared adapter foundation for many ASCOM/Alpaca implementations.
The QHY SDK (`SDK/CameraSDKs/QHYSDK`) is process wide: `QhyHandleRegistry` initializes it once, keeps one handle per camera id and releases the SDK only when no handle is open or closing. Every `QHYCamera` and `QHYFilterWheel` has its own `QhySdk` instance attached to the handle of its camera, so two QHY cameras (imaging and guide) have separate handles, while a camera and the CFW plugged into it share one (`IQhySdk.InitCameraIfNeeded` lets the CFW skip InitQHYCCD when the camera already ran it, checked and run under one hold of the handle's lock). Calls on a handle are serialized by that handle's lock; init, release, scan, open and close by the SDK lock, because they all change libqhyccd's device list. Closing a handle first waits under the handle's lock for the call still running on it and takes the SDK lock only for the close itself, so a readout on one camera never blocks the other. A call that was waiting for the lock of a handle that got closed meanwhile gets a zero handle, which the SDK rejects, and runs under the SDK lock like a call before Open, so it can't overlap a release of the SDK. Scan and open don't wait for calls on open handles, so a camera list rescan runs alongside a readout. `QhyHandleRegistryTest` covers these rules with a fake native layer.

### OnStepX (pins)

`SDK/TelescopeSDKs/OnStepXSDK` talks to OnStepX mount controllers over USB serial without INDI. Commands, formats and
reply types follow INDI's `lx200_OnStep.cpp` and `lx200driver.cpp`; vendor firmware built on OnStepX derives from
`OnStepXDevice` (`ProxiskyUmiDevice` adds the Proxisky `:P…` commands of INDI's `lx200_proxisky.cpp`), and
`OnStepXDevice.Connect` picks the class from what the controller reports.

`Equipment/MyTelescope/OnStepXTelescope` is the `ITelescope` on top, listed by `TelescopeChooserVM` and connected on
`TelescopeSettings.SerialPort`. `OnStepXTelescope.Discover` names the list entry after the model the mount reports: it
opens the port briefly with short timeouts, but not one this process has open (`OnStepXSerialPort.IsOpenInProcess`);
a port another program holds exclusively (TIOCEXCL, as INDI and .NET do) fails to open, others are not detected, and a
scan never replaces a known model with the generic name. `Id` and `Name` stay fixed for the profile's selection. It
reads the mount's state as one set of reads at most every 250 ms (the UI polls about 30 properties at a time); an
unreadable state is not retried by the rest of that poll, and the connection counts as lost only after three failures
over at least 2 s. It handles the OnStep behaviours `INDITelescope` documents: a goto right after tracking was switched
on is refused as below the horizon (one retry). A goto refused as already in motion (a guide pulse or a braking move,
`Goto::validate`) is repeated for up to 15 s. A goto whose `:MS#` got no answer counts as started when `:GU#` shows the
slew, or as done within 2' of the target.
Homing ends when the controller clears its homing flag `h` in `:GU#`; `H` only means the axes are within the home
tolerance, which the UMi misses after a long slew. The `:GU#` flags are decoded as OnStepX 10.20a writes them
(`src/telescope/mount/status/Status.command.cpp` of hjd1964/OnStepX at 79492e8, the base of the UMi firmware); INDI
still reads some of them as OnStep 3.x did (e.g. `W`, the pier side, as a PEC state). Where the firmware answers a
command INDI sends blind, the driver reads the answer: `:hP#` is `1` or `0` (OnStepX replies `1`/`0` without `#` unless
a command sets `numericReply = false`, see `src/libApp/commands/ProcessCmds.cpp`).

- It does not use `NINA.Core.Utility.SerialCommunication.SerialSdk`: OnStepX replies end in `#`, are a single bare
  character, or are absent, and an unknown command is answered with a bare `0`.
- ESP32 controllers reset while RTS is set and DTR is not. `OnStepXSerialPort` keeps both set, as Linux sets them on
  open, and never toggles them; clearing DTR before RTS restarts the mount (about 8 s without replies).
- Refusals: a command answered `0` is followed at once, in the same exchange, by `:GE#` (the controller's last
  command error, `ProcessCmds.cpp`; codes in `OnStepXCommandError`, the same in 10.20a and 10.24c) and throws
  `OnStepXCommandRefusedException` with that reason. `:hC#` has no reply but records its error, so `:GE#` follows it
  too. `OnStepXTelescope` turns refusals of goto, park, unpark, find home and set park into exceptions: `TelescopeVM`
  ignores the result of `SlewToCoordinates` and reports a park as done unless `Park` throws. A cancelled goto, park or
  home stops the mount (`:Q#`), as ASCOM drivers do.
- Park and home: `Park::request` and `Home::request` refuse during a goto (also while it brakes) and any guide motion,
  so the driver stops everything first and waits until `:GU#` shows neither a slew nor `g`/`G`.
- Manual moves: `Slewing` covers gotos, homing and manual moves. A move faster than 2x shows as `g`, a slower one as a
  pulse guide (`G`), so the driver also counts the moves it started, until a status read after the move command shows
  neither flag. A stop is sent only for an axis known to move, since `:Qn#` and friends also end a guide pulse (and
  abort homing). Two motions show no motion flag in `:GU#`: homing with home sensors runs as a guide, not a goto
  (`Home::request`), and a fast move brakes after its stop as `GA_BREAK`, which `Guide::active()` leaves out. The driver
  counts `h` and, like `INDITelescope`, RA/Dec changing faster than 0.05°/s, taken over at least 0.5 s because `:GR#`
  has whole seconds.
- Position: read with `:GRH#`/`:GDH#` (0.0001 s, 0.001"), as `:GR#` has 15" steps in RA. A controller that answers the
  first one with the bare `0` of an unknown command is read with `:GR#`/`:GD#` for the rest of the connection.
- Clock: `:SL` is sent with milliseconds, taken after the exchange for `:SG`, since a second is 15" of pointing until
  the first sync; whole seconds when the controller refuses them. `:GL#` is read in whole seconds.
- Custom tracking rates are OnStepX's tracking rate offsets (`:SXTR,n.n#`, `:SXTD,n.n#`, `Mount.command.cpp`), in
  arc-seconds per sidereal second with RA counted in RA: ASCOM's RA rate times 15, its Dec rate (per SI second)
  divided by 1.0027379. `:GU#` does not show them, so the driver keeps what it set and reads `:GXTR#`/`:GXTD#` only at
  connect, after homing, which clears them (`Home::reset`), and after unparking, which does the same without absolute
  encoders (`Park::restore`). INDI's `lx200_OnStep` sends `:RA`/`:RE` for this, which
  OnStepX takes as guide rates.
- Tracking rate and rate compensation come from `:GU#` (`(` lunar, `O` solar, `k` King; `r`/`t` with `s` for one
  axis). `:TL#`, `:TS#` and `:TK#` turn compensation off and `:TQ#` does not restore it, so the driver restores it on
  the way back to sidereal.
- Meridian flip: a plain goto. OnStepX picks the side by its preferred pier side (`:GX96#`/`:SX96,[EWB]#`); with
  "Best" it stays on the current side until the meridian limit (`Goto.cpp` `setTarget`). The driver sets
  `TelescopeSettings.PreferredPierSide` at connect and on change (OnStepX forgets it at power off unless built with
  `PIER_SIDE_PREFERRED_MEMORY`) and treats a flip that ends on the wrong side as failed, so NINA's retries go on.
- Guide pulses: `:Mg` has no reply, so `OnStepXTransport.SendBlindNow` writes it past a read in progress (only the
  writing of commands is serialized, and not between a refused command and its `:GE#`) and returns when the command is
  on the line, estimated from the characters queued at the port's baud rate (`TelescopeSettings.SerialBaudRate`,
  OnStepX's default 9600). Pulses go up to 32767 ms (`Convert::atoi2` reads 16 bits); a longer one is cut with a warning
  in the log. A pulse counts as running until then plus its
  duration plus 15 ms, and after that until `:GU#` no longer shows `G`, so no guide exposure starts while the mount
  moves: on a UMi17S most pulses ended 0-15 ms after the estimate, but now and then the controller still reports a pulse
  35-90 ms after it (noted together at most every 5 minutes, `LatePulseLog`). Pulses the controller would refuse (`Guide::validate`) throw, judged on the last known status, never on a
  fresh read that would delay the pulse; so does a pulse from before a goto, park or home is sent until a status read
  after it, since a pulse aborts a goto and does not wait for the answer to `:MS#`.
- Proxisky vendor settings (`ProxiskyUmiDevice.Settings.cs`, `OnStepXTelescope.GetProxiskySettings` and the
  `SetProxisky…` methods): commands, ranges and replies from INDI's `lx200_proxisky.cpp` and its protocol notes. They
  are read only when asked for, never polled, so they stay off the line while guiding. A feature counts as present
  when the mount answers for it; changing the Dec limits and the Dec second home is allowed on a UMi17X only, the PID
  gains on a UMi20S and UMi17X, as in the vendor's tool. The status LED, auto tracking and the PID gains take effect
  at the next power cycle and read back the running value until then, so the device keeps the written value per
  connection and reports it as pending. The PID commit restarts the axis (all gains read 0 for about 70 ms), so it
  is refused while the mount moves or tracks.
- Tests: `NINA.Test/Equipment/OnStepX`, with a scripted fake port; `OnStepXHardwareTest` is explicit and runs against
  a real mount on `ONSTEPX_PORT`: it reads, and its pulse test moves the mount a few arcseconds. Gotos, parks and moves
  are checked by hand on the mount.

## Equipment Hubs

The built-in safety, switch and weather hubs expose the existing device interfaces. Shared session handling lives under `Equipment/Hubs`; category adapters own aggregation policy. Safety and switch require all children, while weather connects only explicitly mapped sources and preserves healthy readings when another source fails. Hub configuration is fixed for a connection session. Invalid configurations are rejected before connecting any child and report a localized notification with setup guidance, including when no child rows exist. Rejected initial sessions also report child connection errors before rollback clears cached state; cancellation remains silent.

`IEquipmentHub` exposes cached child statuses and a connection refresh operation used by the existing equipment polling workers. Connected status requires a successful connection owned by the current session; rejected children remain disconnected even when native cleanup fails. Safety evaluations update individual `IsSafe` values from the same readings used for the aggregate result and continue evaluating healthy children after another child disconnects or throws. Full teardown clears cached runtime states. An established faulted session remains active until explicit disconnect.

Composite switch channels carry the original device and channel IDs through `ICompositeSwitchIdentity`. Their aggregate IDs and display names are separate from that identity. Visible labels use the child's configured source number and preserve native channel text. `ExpressionName` qualifies native channel names with the source number and one-based channel number (`native ID + 1`), omitting the driver name; identity implementations that omit it default to their normal switch name. A failed switch session blocks writes until reconnect and previously issued channel objects remain invalid after reconnect. Bound target-value edits validate cached session state only; worker polling and writes retain live connection checks. Identity-based writes are exposed directly by `ISwitchMediator` and `ISwitchVM`. Their default implementations return a localized `NotSupportedException`, allowing existing implementations to omit the operation. The built-in mediator forwards to its handler and the switch VM resolves either the child device identity or an ordinary driver ID with its native channel ID before writing. Index-based `SetSwitchValue` is obsolete but retained for compatibility. `NotSupportedException` from the identity API signals unavailable support; the built-in VM wraps driver failures so they cannot trigger a second write through a legacy fallback.

## Special Integration: SBIG Camera Service

This project also contains the SBIG-specific camera service bridge:

- `Equipment/MyCamera/SBIGCamera.cs`
- `Equipment/MyCamera/SBIGCameraASCOMService.cs`

That code uses the protobuf/gRPC camera contract generated in `NINA.Core` plus `GrpcDotNetNamedPipes`. This is an exception to the otherwise simple adapter model and is worth preserving as equipment-layer code rather than moving into UI projects.

## Dependency Position

Project references:

- `NINA.Core`
- `NINA.Astrometry`
- `NINA.Image`
- `NINA.MGEN`
- `NINA.Profile`
- `nikoncswrapper`

That dependency set is consistent with the code:

- shared models/utilities from `NINA.Core`
- coordinate/math types from `NINA.Astrometry`
- exposure/image conversion types from `NINA.Image`
- guider transport for MGEN from `NINA.MGEN`
- runtime settings from `NINA.Profile`

There is no dependency on the main app shell or plugin loader.

## Contribution Notes

- Put new device interfaces in `Interfaces/` before adding implementations.
- Keep vendor DLL interop and P/Invoke code under `SDK/` or device-specific implementation folders.
- Use the existing discovery helpers for ASCOM/Alpaca-backed devices instead of inventing new scanning paths.
- UI-facing mediators and view models do not belong here; those live in `NINA.WPF.Base` and `NINA`.
- If a device needs persisted settings, wire it through `IProfileService` rather than storing state inside the adapter alone.
