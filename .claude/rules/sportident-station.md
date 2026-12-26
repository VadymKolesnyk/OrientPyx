---
paths:
  - "**/SportIdent/**"
  - "**/*SportIdent*"
  - "**/Hardware/**"
  - "**/*ReadoutFeed*"
  - "**/*StationReadout*"
  - "**/*ReadoutSource*"
---

## Read-out straight from a USB SPORTident station

**The station writes the read-out file; nothing else changes.** Every read-out watch (finish, «Чіпи», «Сканування
чіпів») goes through `IFileReadoutPoller` = `Presentation/Services/ReadoutFeed` (transient, one per page; the
chip-scan dialog makes its own; which page may start on the station — `StationUse`, `chips.md`): it polls the file as before and attaches the file to `StationReadoutService` (singleton).
While a watch is attached and this computer reads from the station (`ReadoutType.SportIdent` + `StationReadoutSettings
.FromStation` + a port — app.db `AppSettingsRow.ReadoutFromStation` / `StationPortName`), the port is open and each card is
appended to the **newest** attached watch's file as a Config+ row (`SportIdentConfigPlusRowWriter`, header
`SportIdentCsvReadoutParser.ConfigPlusHeader`), then `FileReadoutPoller.PollNow()`. The parser, import, rental/unknown
chips, printing and alerts are untouched — never add a second import path for station cards.

- **Protocol** (`BusinessLogic/Services/SportIdent/`, pure, tested with a fake port in `tests/.../SportIdentStationTests`):
  `SiProtocol` (extended frames, CRC 0x8005 seeded with the first word), `SiFrameReader`, `SiCardDecoder` +
  `SiCardLayout` (SI5 `B1`; SI6 `E1` blocks 0,6,7; SI8/SI9/pCard `EF` blocks 0–1; SI10/SI11/SIAC `EF` block 0 + only the
  punch blocks 4–7 the count needs; tCard/fCard unsupported), `SportIdentStationReader` (38400 then 4800 baud, `F0 4D`,
  `83 00 80` → refuse a station not in Readout / extended + handshake / no auto-send, then E5/E6/E8 → read → `onCard`
  → **ACK only after the card was written** (a failed write = no beep = the runner re-inserts), reconnect every 2 s).
- SI5 has no PM flag or weekday: the writer resolves it to the latest moment ≤ read-out. SI6+ times carry PM + weekday;
  the row's DOW lets the parser date a course across midnight.
- **Serial port** (`DataAccess/Hardware/SerialPortCatalog`, `System.IO.Ports`): on macOS the ports are `/dev/cu.*`
  (not `tty.*`) without Bluetooth/debug-console; reads run on a background thread with a 200 ms timeout feeding a channel
  (`SerialStream.ReadAsync` ignores cancellation on Windows). macOS needs the Silicon Labs CP210x DriverKit driver; the
  BSM8 enumerates as VID 10C4 / PID 800A → `/dev/cu.SLAB_USBtoUART`.
- **Port list = recognised stations only**: `ISerialPortCatalog.GetStationPortNames` tells a SPORTident device by its USB
  id without opening a port (opening a Bluetooth serial link can hang for seconds) — Windows: `HKLM\SYSTEM\CurrentControlSet
  \Enum\USB\VID_10C4&PID_800A\<serial>\Device Parameters\PortName` ∩ the present ports (the tree keeps phantoms);
  Linux: sysfs `idVendor/idProduct` above `/sys/class/tty/<port>`; macOS: `SLAB_USBtoUART` / `usbserial` names. None
  recognised → every port + the «AllPortsHint» line (a station behind a USB-RS232 adapter). The saved port stays listed
  even when unplugged; a recognised station replaces it only when it is gone, and no foreign port is ever auto-picked.
- **UI**: `Views/Pages/ReadoutSourcePanel` + singleton `ViewModels/Shared/ReadoutSourceViewModel` (radio «Файл / Станція»,
  port list, live status `ReadoutSource.Status.<SiStationState>`), shown only for SportIdent; pages hide «Інтервал» via
  `ShowAutoReadInterval`, and the finish skips the «no file yet» warning in station mode. A «Тип відмітки» change calls
  `StationReadoutService.RefreshAsync` (Settings page).
