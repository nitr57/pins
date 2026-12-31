# NINA.INDI Architecture

## Purpose

`NINA.INDI` is the PI 'N' Stars (pins) library that lets the application talk to astronomy hardware through the [INDI](https://indilib.org/) protocol instead of (or alongside) ASCOM/Alpaca. It owns the indiserver process lifecycle, the wire protocol, a global property store, and a set of per-device-type adapters.

Build shape from `NINA.INDI.csproj`:

- Target framework: `net10.0`
- Output type: `Library`
- Project references: `NINA.Core`, `NINA.Astrometry` only

This project is pins-specific; it does not exist in upstream NINA. It is consumed solely by `NINA.Equipment`, which wraps the INDI device adapters as concrete `NINA.Equipment` devices (camera, telescope, focuser, …).

## Top-Level Structure

- `INDIClient.cs`
  The hub. A process-wide singleton (`INDIClient.Instance`) that starts/stops `indiserver`, maintains the TCP connections (one main connection plus one image connection per camera, see Concurrency Notes), parses inbound XML, owns the global property store and message log, loads/unloads drivers, and routes property updates to registered devices.
- `IndiServerProcesses.cs`, `IndiServerLog.cs`, `IndiServerState.cs`
  Recognize the server and driver processes pins started (`/proc`), keep the server's newest output lines (bounded), and name the server's state.
- `Catalogue/`
  Finds the INDI drivers installed on this machine and checks the INDI installation, see Driver Catalogue.
- `Protocol/`
  Wire-protocol layer. `INDIProperty.cs` (the number/switch/text/light/blob property + element model), `INDIProtocolParser.cs` (XML ⇄ model), `INDIImageReader.cs` (camera images straight from the received bytes), and `INDISnapshot.cs` (immutable, JSON-friendly snapshots for the control panel).
- `Devices/`
  Per-device-type adapters. `INDIDevice.cs` is the base class; `INDICamera`, `INDITelescope`, `INDIFocuser`, `INDIFilterWheel`, `INDIDome`, `INDIRotator`, `INDIFlatDevice`, `INDISafetyMonitor`, `INDISwitchHub`, and `INDIWeatherData` specialize it.
- `Interfaces/`
  The contracts `NINA.Equipment` depends on: `IINDIDevice` plus one interface per device type.
- `Enums/`
  Protocol and domain enums: `PropertyState` (Idle/Ok/Busy/Alert), `PropertyPermission` (ro/wo/rw), `PropertyRule` (switch rules), `DeviceInterface` (the INDI `DRIVER_INTERFACE` bit flags), plus device-domain enums (cover/shutter/tracking-rate).
- `Model/`, `INDISwitchDescriptor.cs`
  Small supporting value types (axis rates, tracking rate, slew-rate capability, switch descriptors).

## Server Lifecycle (Linux-only)

`INDIClient` manages a local `indiserver` started in **FIFO mode**, which is what makes drivers loadable/unloadable at runtime:

- On construction it runs `StartServerInFifoMode()`: checks that `indiserver` is installed, ends a server a crashed pins left behind, checks that nothing else answers on the port or reads the FIFO, `mkfifo ~/.local/share/NINA/indiFIFO` (`CoreUtil.APPLICATIONTEMPPATH`), then launches `indiserver -v -p 7624 -m 1000 -f` with that path.
- pins only ends its own processes. Its server gets the environment variable `PINS_INDI_SERVER=<fifo>|<id of this start>`, which the drivers inherit: that is how a server left behind and drivers that outlived one are found. Only this mark counts, never a command line, which anybody can use. So a server left behind by a pins from before the mark is reported like another program's, and is never ended. Processes are ended by pid, checked against their start time.
- Another program's server on the port, or one that reads pins' FIFO, is neither used nor ended: the start fails with `ServerState` `PortInUse` and a notification. `GetForeignServer` names the process only when `/proc` shows that it listens on this port or reads the FIFO, since the user is asked to stop it; other indiservers and processes of other users are never guessed. `RetryServerStartAsync` starts again once it is gone, or once `indiserver` was installed, with the drivers that ran before (`_driversToRestart` keeps them over failed restarts).
- The FIFO is not in `/tmp`: on new installs of Debian 13 based systems `systemd-tmpfiles` deletes files there whose atime, mtime and ctime are all older than 10 days. A Pi without RTC boots with an old date and jumps forward with NTP after creating the FIFO, so it was deleted under the running server: driver starts failed, and indiserver, which opens the path again after every command, exits when it is gone.
- Drivers are started/stopped by writing `start <driver>` / `stop <driver>` lines into the FIFO.
- Readiness is exposed through `WaitForServerReadyAsync`; callers (e.g. device enumeration) wait on it with a bounded timeout so a missing/broken server never hangs the app.
- `Dispose` / `CleanupServer` kill the server process. The FIFO stays and is used again by the next start: once pins' server has ended, another program's server may read it, and that one exits when the path is gone. For the same reason `start` and `stop` are only written while pins' own server runs.

**Losing the server.** An uncancelled end of the main receive loop or the indiserver process's `Exited` event calls `HandleServerConnectionLost`, once for both (`_recovering`; a loss during a start or recovery is picked up by `FinishRecovery` afterwards):

- The dead session is torn down (cancelled first, so it applies no buffered element), the image connections are closed and the property store is cleared.
- Every registered `INDIDevice` gets `OnServerConnectionLost`: it is disconnected, fails its pending async operations, drops its properties and sets `ServerConnectionLost`, and `OnConnectionLost` releases type-specific waits. Waits ended that way throw (`ThrowIfServerConnectionLost`) instead of returning as completed. `ServerConnectionLost` stays set until the device is connected again, so the equipment layer does not take the `CONNECT=On` that a still-running server reports after the reconnect as connected: that session's image connection and `PostConnect` setup are gone.
- Recovery: a server that still runs keeps its drivers, so only the connection is restored. A dead one is restarted under `_getDriversSemaphore` (so no `GetDevices` starts a driver in between): its driver processes that outlived it get up to 5 s to exit and are then killed (at every start, so also those of a crashed pins), and the drivers that ran under it are started again through `LoadDriver`, which waits until each has described itself. Readiness (`_serverReadyTcs`, replaced for the recovery) is only signalled after that. At most `MaxRecoveries` (3) within `RecoveryWindow` (10 minutes), then the client gives up and asks for a restart of pins.
- Only a server that was ready once is recovered; a failed start stays a start error. A loss reported while a start or recovery runs is turned away and picked up by `FinishRecovery` through `_endedSession` (set before the loss is reported) or the process state.
- Equipment is not reconnected automatically. `Dispose` and `Disconnect` are never treated as a loss.
- Shutdown: `Program.cs` calls `BeginShutdown` first in `ApplicationStopping`, before the equipment disconnects and `WaitForDeviceDisconnects`. A loss from then on (indiserver ending on its own, or a unit that still stops it with pins) still tears the session down and marks the devices, so their disconnect waits end at once, but is neither recovered nor announced. `pins.service` uses `KillMode=mixed`, so systemd signals only pins and the server keeps running until `Dispose` ends it.

This is inherently a Linux deployment story (`mkfifo`, `/proc`, an `indiserver` binary on `PATH`). It aligns with pins being a headless Linux fork — see "Runtime Model (pins fork)" in [`../AGENTS.md`](../AGENTS.md).

## Driver Catalogue

`IndiDriverCatalogue.Instance` answers which drivers this machine has, so nobody has to maintain driver lists. It reads the disk only on a pool thread and on demand, never at the start of pins, and keeps the result until a searched folder or driver file changes or `RescanAsync` is called.

- **Drivers**: every `share/indi/*.xml` (except the `*_sk.xml` skeletons) below `$INDIPREFIX`, `/usr`, `/usr/local` and the parents of the `PATH` folders named `bin`, plus the `indi_*` programs on the `PATH` that no file lists, except INDI's tools. One entry per program with all its models and manufacturers. Files are read without DTD and up to 4 MiB; a broken one is logged and skipped. `IndiDriverName` holds the rules for names: strict for the catalogue, while a name from a profile may have a path, arguments or `@host`, but never a line break, as every line in the FIFO is a command.
- **State**: `Startable` uses the same check as `LoadDriver` (`IsDriverInstalled`); `NotOnPath` is installed where indiserver can't find it; `NotInstalled` is only named in a driver file.
- **Types** (`IndiDeviceTypes`): from the driver file's group and from the `DRIVER_INTERFACE` a running driver reported, which `IndiLearnedTypes` keeps in `indi-driver-types.json` together with the program's modification time, so it is learned again after an update. Both are in `ConfirmedTypes`. INDI's groups Auxiliary and Others say nothing about the type, so the small table in `IndiDriverHints` supplements some drivers. It never removes a type, and a driver without any is still listed: show it as "other", don't drop it.
- **Detected**: a USB device of the driver's vendor is plugged in (`NINA.Core`'s `UsbSysfsReader`). Vendors of generic serial converters suggest nothing.

`IndiSetup.CheckAsync` reports what a user needs to get INDI going: whether `indiserver` is installed and with which command it can be, the server's state, a foreign server, drivers that run without a device and the newest log lines.

## Wire Protocol And Property Model

INDI is line-oriented XML over TCP. The receive path is in `INDIClient.ReceiveLoop` → `ProcessXmlMessage` → `ProcessElement`; an image that `INDIImageReader` decodes goes `ReceiveLoop` → `INDIImageReader` → `ProcessImage` → `ProcessElement`:

- `ProcessXmlMessage` extracts complete XML elements from a streaming buffer. It has a dedicated **large-element fast path** (`XmlScanState.PendingBigTagName`) so multi-megabyte `setBLOBVector` payloads (camera images that `INDIImageReader` does not take) are scanned in O(n) rather than O(n²).
- On an image connection, `INDIImageReader` gets the received bytes before the scanner does. It decodes a `setBLOBVector` with one uncompressed `.fits` BLOB while it arrives, straight into the `byte[]` the camera gets. Read as text, an image allocates about 17 times its size; this way it allocates its size once. Everything else goes to `ProcessXmlMessage`: other elements, compressed images (`.fits.z`, `.fits.fz`), several BLOBs in one vector, and an image whose `size` attribute is missing or wrong. If that only shows in the middle of an image, the reader passes on the opening tags and encodes the decoded part as base64 again. The reader only runs while the scanner holds no unfinished element, so elements keep their wire order; whatever follows an element for the scanner in the same read is read as XML too.
- `ProcessElement` dispatches on element name: `defXxxVector` defines a new property, `setXxxVector` updates one, `delProperty` removes a property (or, with no `name`, an entire device), and `message` is a human-readable driver/server log line.
- `INDIProtocolParser` is the single place that converts between XML and the typed `INDIProperty` subclasses. Keep parsing/serialization here, not in the client or devices. `INDIImageReader` only parses the tags around an image and hands over the same `DecodedBlob` as `DecodeBlobs`.

Property objects are **mutated in place** and shared by reference between the global store and every registered device for that device name. A `set*` update therefore propagates to all observers automatically; outbound writes serialize the (already-mutated) object via `INDIProperty.ToXml()`.

## Global Property Store And The Control Panel

Beyond the devices NINA itself connects, `INDIClient` keeps a global store of **every** property of **every** device currently visible to indiserver:

- `_allProperties` (deviceName → name → property), guarded by `_lock`.
- A rolling buffer of `<message>` log lines (`_messages`, capped at `MaxMessages`).
- `GetDeviceSnapshots` / `GetMessages` produce immutable `INDISnapshot` DTOs that can be serialized off-thread.
- `SetProperty(device, name, elements, out error)` is a generic, type-aware write to any writable property, honoring switch rules.

This store is what powers the generic Touch-N-Stars **INDI control panel** (the pins UI is the Touch-N-Stars Vue app driving the backend through the `ninaAPI` plugin; see "Runtime Model (pins fork)" in [`../AGENTS.md`](../AGENTS.md)): it can inspect and modify devices NINA never connected (e.g. a guide camera owned by PHD2).

## Device Adapter Model

`INDIDevice` is the base for all device-type adapters and encapsulates the hard parts of driving INDI drivers:

- **Registration / routing** — registers with `INDIClient` so it receives `On{Number,Switch,Text,Light,Blob}PropertyUpdated` callbacks. Multiple adapters can share one INDI device name (a single driver like `indi_lx200generic` can expose both a telescope and a focuser); all registered instances get every update.
- **Connection classification** — distinguishes a direct-USB/SDK device (only `CONNECTION` present) from one needing transport config (`CONNECTION_MODE`/`DEVICE_PORT`/`DEVICE_ADDRESS`/`DEVICE_AUTO_SEARCH`), and is careful never to misclassify a non-responding driver. `OnPreConnect` applies serial/TCP/HTTP connection settings before sending `CONNECT`. Note that the transport properties themselves are **mode-dependent**: INDI's connection plugins define them in `Activated()` and delete them in `Deactivated()`, so a driver that started in serial mode has no `DEVICE_ADDRESS` until `CONNECTION_MODE` is switched (and vice versa for `DEVICE_PORT`). Their presence must therefore be re-checked against the live property table after the mode switch — `WaitForPropertyAsync` — never read from the constructor-time snapshot, which only classifies direct-USB devices.
- **Async set with acknowledgement** — `Set{Number,Switch,Text}ValueAsync` send a property and await the driver's state transition (Busy/Ok/Alert/Idle). These carry guards for INDI's quirks: 1-second timestamp resolution (stale Ok/Alert detection via a `DesiredReached` predicate), drivers that ack a successful disconnect with `state=Idle`, and shared drivers already connected via another interface.
- **Raw LX200 escape hatch** — `CommandBlind/Bool/String` open a persistent raw TCP socket to the mount for LX200 commands when the device is in TCP mode.

Subclasses override `GetRequiredConnectionProperties`, `OnPreConnect`, and the `On*PropertyUpdated` hooks to add device-specific behavior; they read/write INDI properties through the base helpers rather than touching the socket.

## Concurrency Notes

- `_lock` guards the global property store and routing tables (held while `ProcessElement` mutates state).
- `_driverLock` guards driver load/unload and the discovered-devices table.
- `_getDriversSemaphore` serializes `GetDevices` so concurrent enumerations can't race driver load/unload.
- `_operationLock` serializes socket writes; per-device `_asyncOperationsLock` guards the pending-async-operation map.
- `ProcessXmlMessage` processes elements strictly sequentially, in wire order. INDI is a stateful, ordered stream (a `defXxxVector` must be applied before the `setXxxVector` that follows it in the same batch; consecutive coordinate updates must apply oldest-first), so do not parallelize this loop.
- Camera images do not travel on the main connection. `EnableBLOB(device)` opens a connection of the camera's own that sends only `<enableBLOB device="…">Only</enableBLOB>` (indiserver keeps the BLOB mode per connection, and naming the device registers the connection's interest in it); the main connection stays at indiserver's default, Never. So guide-pulse states, exposure states and mount positions never wait behind a multi-megabyte image, and one camera's image never waits behind another's. Each connection runs its own receive loop and scanner state (`XmlScanState`, on an image connection also an `INDIImageReader`), still strictly in order. Every receive loop has a background thread of its own (`StartReceiveThread`: "INDI receive", "INDI image <device>") and reads its socket synchronously, so the end of a guide pulse or a guide frame is applied without waiting for a thread pool thread. The read takes no cancellation token: closing the connection ends it, so every path that cancels a session also closes its socket. Handlers run on that thread: one that blocks holds back every later update of its connection. `ProcessXmlMessage` and, for decoded images, `ProcessImage` catch what a handler throws, element by element; anything that still gets out of the loop is caught and logged by the thread's body, since an exception that leaves a thread ends the process. `Disconnect` and the closing of an image connection wait up to 2 s for the thread to end and log a warning when it has not (not when the wait is for the calling thread itself, which cannot succeed).
- Consequence: an image can be applied before or after the main-connection updates that surrounded it on the server. `INDICamera` completes an exposure on the image itself, not on `CCD_EXPOSURE`'s state; keep image handling independent of that order.
- `ProcessElement` decodes image payloads (`INDIProtocolParser.DecodeBlobs`) **before** taking `_lock` and only applies them under it, so the main connection's updates never wait for a decode. Images from `INDIImageReader` arrive there already decoded.
- An image connection the server closes is reopened; one closed within `BlobConnectionMinLifetime` of opening, or one that can't be opened, falls back to `enableBLOB Also` on the main connection (the pre-split behavior) so the camera keeps working. Unloading a driver closes its devices' image connections; `Disconnect` closes all of them.

When adding behavior, respect which lock owns which state; the comments in `INDIClient.cs` document several non-obvious invariants (e.g. why driver eviction is scoped per NINA device-type category even when two categories share an INDI interface bit, and why a category's previous driver is only unloaded once no other category still uses it).

## Dependency Position

`NINA.INDI` is a transport/protocol/device library, not a feature-composition layer:

- It references only `NINA.Core` and `NINA.Astrometry`.
- It is consumed only by `NINA.Equipment`.
- It has no WPF or `IProfileService` dependency; connection settings are passed in via `ConfigureConnectionProperties` rather than read from a profile here.

## Contribution Notes

- Keep XML parsing/serialization inside `Protocol/`; keep the shared `INDIProperty` model the single source of truth and pass the same property reference to store and devices.
- An image has to reach the camera with the same bytes whether `INDIImageReader` or the XML scanner reads it. `INDIImageReaderTest` compares `ReceiveLoop` with and without the reader for sample elements, split at every position; add a sample there when you change either of them.
- Maintain the `IINDIDevice` / per-type interfaces when adding capabilities; `NINA.Equipment` depends on them.
- Do not add WPF or profile-setting dependencies here — keep the project portable and headless-friendly.
- The server lifecycle assumes a Linux host with `indiserver`, `mkfifo`, and `/proc` available; treat that as a platform constraint.
- Tests never let `INDIClient.Instance` create the real client: its first access ends pins' running `indiserver` and starts one. They use `new INDIClient(port, startServer: false)` (whose `Dispose` leaves the machine's server alone) against `NINA.Test/INDI/FakeIndiServer`, swap it in with `INDIClient.SetInstanceForTests`, and on teardown restore the previous instance or keep the disposed test client, never null (`SetInstanceForTests` rejects null).
- Catalogue tests use `new IndiDriverCatalogue(new IndiCatalogueSources { … })` on temporary folders, never the machine's drivers.
- No code or data from INDI, KStars/Ekos or other GPL projects belongs here: the hint tables are written by hand, everything else is read on the machine.
- This project participates in the pins INDI control panel and INDI equipment integrations; cross-check the related pins project notes and `NINA.Equipment` when changing the property store or device adapters.
