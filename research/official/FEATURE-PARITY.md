# Official feature parity audit

This is a static audit of the supplied old X23 Pro official application,
`GamingMS.exe`, SHA-256
`4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`.
Addresses are PE virtual addresses, image base `0x400000`. The official EXE and
its DLLs were not executed. This extension task sent no hardware settings,
reset, macro-clear, or macro-upload commands.

The matching observed device is sensor 3311, Input04 sensor byte `0x11`.
Verified interface selection covers wired `04F3:026E` and 2.4G `04F3:026F`.
Shared application language strings alone are not proof that this old device
implements a setting. Bluetooth and firmware maintenance are not enabled.

## Device settings implemented by the native backend

| Official feature | Native support | Evidence and limit |
|---|---|---|
| Live battery and charging | Input04 b4/b5 | Periodic input, including wired; charging b5=1, full b5=2. Stale reports must be shown as unknown. |
| Six DPI stages | Two command02 reports | X has b3=02, Y b3=12, six uint16 LE indices `DPI/100-1`; 100–12000 in steps of100 for3311. |
| Independent X/Y DPI | `BuildDpiExtended` | Official dual-axis staging and send path, recorded in `DPI-PROTOCOL.md`, `disasm-dpi-staging-confirmed.txt`. |
| Enable/disable stages | b6 low six-bit mask | Mask must be nonzero and contain active b5 stage; see `disasm-dpi-mask-confirmed.txt`. |
| 125/250/500/1000Hz | command04 | Wire values8/4/2/1. Shared 2K/4K/8K labels are not offered by the old-device rate controls. |
| Six physical button bindings | command01 | Wire order left/right/middle/back/forward/DPI; six three-byte actions, nine FF trailer bytes. At least one exact left click is retained. |
| Fire and triple-click | action30 interval count | `45D89F`, `45D8C0`, `45D8E6`; interval5–255ms (`45D80D`), count0–255; zero means held-repeat. Triple-click table is30 32 03. |
| Combination key | action70 mask usage | `43E800..43E8BC`: low mask bits Ctrl1, Shift2, Alt4, Win8; official VK table61A420. Main modifier keys are excluded. |
| Media/office/window actions | 25 fixed actions | Exact three-table bytes below, not host shortcut simulation. |
| DPI lock | 200–1200, step100 | Menu labels473AA4..473C49;3311 selection473D4C, table61A5B7 indices1..11; action50 index 00. |
| Lighting cycle button | action60 04 00 | Official main action table. |
| Run APP button | action60 05 00 + Input04 b7 | Native backend exposes the action and passive trigger data; host file selection/launch remains separate. Exact action construction46E207/46E217. |
| Off/breathing/steady/neon | command06 modes0/2/3/4 | See `SETTINGS-STATIC.md`. Actual old-device mode interpretation is confirmed by Input04 parser. |
| Lighting brightness/speed | Four/three levels | Official sliders, packed `(brightness<<4)|speed`; command06 logical33 bytes, checksum first32. |
| Lighting direction | b8 boolean0/1 | `42E034..42E04D` uses SETE (not an arbitrary value);43734E..43735A packs selected direction in changed-setting report. |
| Debounce | command09,0–30ms | See `SETTINGS-STATIC.md`; command05 is not debounce. |
| Sleep/movement wakeup | command07 | Eight official minute values1/2/3/5/8/10/12/15; boolean wakeup b6. See `SLEEP-PROTOCOL.md`. |
| Angle snapping/MotionSync/RippleControl | command08,three booleans |3311 main UI exposes all three; b5/b6/b7, zero remainder;438322..43835F. Uses the shared60ms ACK path. |
| Hardware macros | command11 clear + command10 chunks | Separately reconstructed and tested by `NativeMacroProtocol`; binding90; see `MACRO-HOST-AUDIT.md`. Full-library replacement requires explicit acknowledgement. |

ACK proves a command was accepted, not that all configuration bytes can be read
back. Input04 contains active stage, rate, battery/charging, lighting mode,
host-launch index, capability byte, and sensor; it does not return X/Y tables,
mask, assignments, macro contents, brightness, speed, direction, debounce or
sleep. The UI must not describe those parameters as readback verified.

## Expanded action catalog

`NativeExtendedProtocol.ActionCatalog` contains48 fixed choices. It preserves
the prior15 IDs, adds triple-click, lighting-cycle,11 DPI-lock values, six
missing multimedia actions, seven office actions, six window actions and Run APP.

| Category | ID sequence | Official tables (first/second/third byte), index starts1 |
|---|---|---|
| Media | media-select, previous-track, next-track, stop, play-pause, mute, volume-up, volume-down, mail, calculator |61A5EB /61A5DF /61A5D3; selection47599C/4759AC/4759BC |
| Office | copy, paste, cut, select-all, new, save, print, open, undo |61A60F /61A603 /61A5F7;47649C/4764AC/4764BC |
| Window | my-computer, close-window, show-desktop, run-dialog, minimize-window, maximize-window |61A62F /61A627 /61A61F;477FBC/477FCC/477FDC |

Dynamic choices are parsed with strict numeric validation:

* `combo:<mask0..15>:<HID usage>` — only usages represented by the official
  keyboard map are accepted; modifier usages and private mouse opcodes excluded.
  `GetKeyboardUsage(VK)` rejects the official Right Alt A5→PrintScreen defect
  instead of silently generating another key.
* `fire:<interval5..255>:<count0..255>`.
* `macro:<slot1..6>:<mode1|2|4>:<count1..255>` — modes1/4 normalize UI count1
  to wire count0; mode2 sends the requested repeat count.

No API accepts arbitrary action-byte triples.

## Host-side features

Profiles, import/export, renaming and deleting are host configuration operations.
Their language entries85–93 and official profile serialization do not establish
a device profile-switch command. Windows pointer speed, enhanced precision,
scroll lines/page and double-click speed (language130–135) are Windows settings,
not HID configuration; a replacement should label their system-wide scope.

Run APP is a host-launch feature: main16 opens its dialog through472478..
472490→425440→425490→46D1C0. Its OK handler46E207 writes the little-endian
word0560, and46E217 writes trailing zero: action bytes60 05 00. Generic
assignment430A22..430A39 copies those three bytes into the selected key record.
The native action catalog now exposes `run-app`.

The wired433892..4338DC and wireless43481F..
434869 Input04 handlers inspect b7, suppress duplicate nonzero indices, resolve
one of six profile button records through446960, and call ShellExecuteW with
the saved string. It is independent of hardware macro execution. The matching
native `DeviceStatus.ApplicationButton` preserves raw b7 values1..6, with0
for no/invalid trigger; offline status never triggers. This backend only
publishes data and never starts a process.

**Trigger order differs from the command01 payload.** Accessor446960 indexes
the original profile records: left/right/middle/forward/back/DPI, established
by the defaults444F16/444FDA/44509E/445162/445226/4452EA and default0.psf.
Command01 swaps records3/4 at436B31..436B7A to obtain its wire order. Therefore
the host mapping from `ApplicationButton-1` to native `Profile.Buttons` index
must use `{0,1,2,4,3,5}`. Do not silently apply this swap inside status parsing.

The host should launch only a directly selected local executable while the
hardware stream is fresh/online and the current button action is `run-app`.
Duplicate nonzero requests need a latch, rearmed by a zero report; connection
or profile changes must not replay a cached request. A zero report must not be
discarded merely because it shares a UtcNow timestamp with an adjacent report.

## Features requiring more evidence

The supplied3311 branch explicitly disables the LOD header:4100F4..41010A sets
659738=0 and disables header659754. Command05 is LOD in shared code, but it is
not exposed for this device. Movement-light-off serialization remains unproven.

Advanced three-switch gating has now been independently established: the
Sensor Advanced Setting headerBC6/659748 is created with language285 at410365
and assigned at410471 without a3311 disable branch. ControlsDD4/DD5/DD6 are
in its188 vector and expanded at420EDB..420F99 without a sensor condition.
Their handlers41E18D/41E27D/41E36D save the three profile booleans;438322..
43835F packs those into command08 b5/b6/b7. The native backend now exposes
`IAdvancedHidController.ApplySensorAsync`; the previous `IExtendedHidController`
contract is unchanged for existing test fakes. These are statically verified
commands; no advanced-setting hardware write was made in this task.

The changed-lighting packet contains no custom RGB payload. Shared mode/color
serializers and twelve translated effect names do not establish working custom
color controls for this device; color must not be advertised as written.

The old-device main-menu constructor4712DA..4713EB selects language20..33,
then36(DPI Lock),39(Run APP),34(Disable), for17 items. Language35
SwitchPollingRate is not included. Main item15 is therefore DPI Lock and
item16 is Run APP; a polling-rate button action is not a parity gap for this
version. The previously suspicious4752FC/61A5CB values00..07 belong to the
macro-library context menu: constructor474820 copies language245..252
(new macro/folder, export/import, rename/delete, batch import/export). They are
host menu operation codes, never hardware action bytes. Direct polling-rate
setting uses the separately confirmed command04.

Pairing, restore/reset, firmware flashing and recovery are maintenance flows,
outside the current validated settings backend. Generic resource strings must
not produce clickable controls that merely pretend to perform those operations.

## Validation

`NativeExtendedProtocolTests` passed22,616 assertions under .NET Framework/C#5
on November27,2026. It compares all old15 button encodings, media/office/window
and DPI-lock bytes directly with the supplied PE tables, checks all enabled-DPI
masks/stages, sequence wrap, both axes, lighting direction/base-protocol agreement,
dynamic action rejection, macro-binding agreement and left-click retention.
This includes all8 advanced-switch boolean combinations across16 sequence
values, reserved-byte and checksum checks (22,472 assertions without the
optional official-PE argument). The backend library compiles with
the formal macro implementation. These tests did not start HID monitoring or
send hardware reports.

`NativeProtocolTests` embeds3,414 fixed protocol regression vectors and
adds11 native launch-status golden vectors: all six indices,zero,out-of-range,
offline and wrong-report-ID handling. It passes7,218 assertions. The expanded
suite additionally checks all256 possible b7 values,offline suppression,
action60 05 00 and status-copy preservation.

`NativeMacroRecorder` is installed only by explicit Start. Its dedicated
temporary keyboard/mouse low-level hooks capture down/up, five mouse buttons
and wheel; F8 stops without recording F8. Movement and injected input are
excluded. Pure recording-state tests passed22,433 assertions, including60s,
4095ms delay bounds,125 commands/250 raw steps, auto-repeat filtering, paired
release reservation and80 random sequences. A separate Windows install/stop
smoke completed in11ms with zero input events and no input persistence or HID
access. Ordered StepRecorded/Stopped delivery uses Start's synchronization
context; Stopped is the final completion signal after synthesized releases.
