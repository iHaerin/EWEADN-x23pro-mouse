# Old X23 Pro advanced controls and Run APP audit

Static evidence from the supplied `GamingMS.exe`, SHA-256
`4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`.
Addresses below are x86 PE virtual addresses with image base `0x400000`.
The executable and its DLLs were not executed. No experimental HID reports
were sent. Checked on November 27, 2026.

The conclusions apply to this supplied application build and its sensor3311
branch. Shared translations alone are not evidence that a control is enabled.

## Sensor3311: LOD is disabled; three advanced switches are exposed

The sensor word is at `0x65979C`. Initializer `0x408980` branches on3311 at
`0x408AAB`; `0x408AC9` clears capability DWORD `0x659738`, and `0x408AE1`
also clears `0x659734`.

The LOD header uses language19, `Mouse LOD Height`, global `0x9B68EC`:

* `0x40FFDE` supplies that label, and `0x40FFF3` supplies control ID `0xBC3`.
* `0x4100EA` stores the header at `0x659754`.
* `0x4100F4..0x41010A` reads capability `0x659738` and calls vtable+`0x24`
  with0 when it is zero.
* Checkbox vtable `0x61ECD8` resolves +`0x24` to `0x440150`, which writes
  control+`0x1C` (enabled). Its +`0x20` resolves to `0x440180`, which instead
  writes control+`0x18` (visible). Thus the3311 LOD header is disabled.

The advanced accordion uses language285, `Sensor Advanced Setting`, global
`0x9B6D14`: `0x410365` supplies the label, `0x41037A` control ID `0xBC6`,
and `0x410471` stores the header at `0x659748`. There is no3311 disable
afterward, unlike the LOD header directly before it.

Its three checkboxes are created visible and enabled:

| Control | Meaning | Creation | Added to main+`0x188` child vector | Click handler |
|---|---|---|---|---|
| `DD4` | Angle snap | `0x41ACB5` | `0x41ADD7..0x41ADE1` | `0x41E18D` |
| `DD5` | Motion Sync | `0x41AF96` | `0x41B0B8..0x41B0C2` | `0x41E27D` |
| `DD6` | Ripple Control | `0x41B277` | `0x41B399..0x41B3A3` | `0x41E36D` |

The labels are languages286/287/288. Accordion visibility routine
`0x420EDB..0x420F99` reads header+`0x58`, then toggles every child of the188
vector through vtable+`0x20`; it contains no sensor comparison. The layout
routine `0x42AB13..0x42B0A4` likewise depends on presence/expanded state.
All code references to header global `0x659748` were inspected:
`410471,420EDB,4210E4,421214,421344,421474,4215B4,4216F4,421845,421860,`
`421984,421AC5,42AB13,42AC2D,42AC4D,42B154`; none adds a3311 gate.

Click handlers call profile setters `0x446380`, `0x446440`, `0x446500` and
mark pending flag main+`0xDF2F0`. Profile names reside at globals `0x9B56D4`,
`0x9B56DC`, `0x9B56E4`. `0x42D4F9..0x42D604` loads checkbox values;
`0x42DDF1..0x42DE5B` saves them.

The independent changed-setting writer is command08:

| Report byte | Value | Evidence |
|---|---|---|
|0|`06`|`0x438322`|
|1|`08`|`0x438325`|
|2|sequence|increment at `0x43833F`|
|3|`01`|`0x43836E`|
|4|8-bit sum of32 bytes with byte4zero|`0x438377..0x438387`|
|5|Angle snap boolean0/1|`0x43834C`|
|6|Motion Sync boolean0/1|`0x438359`|
|7|Ripple Control boolean0/1|`0x438366`|
|8–31|zero|zero-initialized packet|

`0x4383AA..0x4383AE` sends SetFeature32; `0x4383B4` sleeps60ms before
the ACK path. This confirms official UI exposure and exact serialization;
it does not establish successful physical behavior on an untested mouse.

## Button-menu polling-rate false lead

Main button-menu constructor `0x4710D0` selects17 labels at
`0x4712DA..0x4713EB`: languages20–33, then36 (`DPI Lock`),39 (`Run APP`),
34 (`Disable`). Specifically `0x4713C6` uses `0x9B6930`, `0x4713D6` uses
`0x9B693C`, and `0x4713E6` uses `0x9B6928`.

Consequently item15 (`0x471CD4..0x471CF9`) is DPI Lock, item16
(`0x471CFE..0x471D23`) Run APP, and item17 Disable. Language35
(`Switch Polling Rate`, global `0x9B692C`) is not selected. Static xref of
`0x9B692C` returned no instruction references. This does not prove firmware
cannot switch rate with a button; it means that this build does not expose
such a menu action, so no unproven binding is needed for UI parity.

The apparent rate submenu `0x474820 / 0x4752FC / 0x61A5CB` is a macro-library
context menu. Its sole constructor caller is `0x465105` in the macro editor.
`0x474A0A..0x474A24` copies languages245–252: new macro, new folder,
export/import, rename/delete, batch import/export. `0x475090..0x47526D`
builds items1–8, and `0x4752FC` maps them to host operation codes0–7.
Those codes are not hardware button-action bytes. The historical file
`disasm-rate-action-menu.txt` was named before this correction.

Similarly `0x474720` uses languages40/41/42 (`DPI+`, `DPI-`, `DPI Loop`),
and table `0x61A5B7` reached at `0x473D4C` is3311 DPI Lock, not rate.
Direct polling-rate configuration remains separately confirmed command04.

## Run APP is action `60 05 00` with six physical-button host records

The exact UI path is Key Assignment → one physical button → Run APP → an
executable path → OK. Main item16 dispatches message`0x40D` at
`0x472478..0x472490`. The message-map entry at `0x61B088` points to
`0x425440`, which retains the selected button and posts`0x40E`.
Handler `0x425490` opens dialog constructor `0x46D1C0`.

The dialog OK handler `0x46E1E0` writes word`0x0560` at dialog+`0x1DC`
(`0x46E207`) and byte0 at+`0x1DE` (`0x46E217`): little-endian bytes
**`60 05 00`**. It sends message`0x40F` with pointers to the action and path
at `0x46E21F..0x46E225`. Main handler `0x425510` passes them to
`0x4308E0`; `0x430A22..0x430A39` copies the three bytes into the selected
physical-key record+8..A. This proves the binding independently of the
device-input dispatcher.

Report04 byte7 dispatch is distinct from macro execution:

| Transport handler | Last-index cache | Nonzero compare/store | Reset cache on zero | ShellExecuteW |
|---|---|---|---|---|
|Wired `0x433892`|main+`DF3AC`|`43389C/4338A4`|`4338EF`|`4338DC`|
|2.4G `0x43481F`|main+`DF3B0`|`434829/434831`|`43487C`|`434869`|
|BLE `0x43401C`|main+`DF3B4`|`434026/43402E`|`434079`|`434066`|

A repeated same nonzero index is suppressed indefinitely until a zero or a
different index is observed. No timer re-arms it. Physical pulse/zero timing
cannot be proved statically. The official code would process an initial
nonzero report when its cache is zero; a replacement may deliberately require
an observed zero after connection before arming launches to avoid stale input.

For nonzero b7, the handler subtracts1 and calls `0x446960`. That accessor
accepts only index<6 and returns `profile+0xB8+20*index` (`446960..44697B`).
`0x4465C0` retrieves that record's saved string at+4. The dispatcher passes it
to `ShellExecuteW`, without a keyboard/mouse macro-playback loop. Thus b7=1–6
select six physical button records, not six arbitrary launch-program slots.

The b7 index uses **profile record order**: left, right, middle, forward,
back, DPI. `BUTTONS-PROTOCOL.md` records the profile-default assignments;
`0x435FD2..0x4360C8` stages those six records and `0x4360CE..0x436101`
swaps records3/4 for command01 wire order (left, right, middle, back,
forward, DPI). A host UI using wire order must therefore map b7=4 to UI
index4 (forward) and b7=5 to UI index3 (back); other values use b7-1.

## Remaining host-library distinctions and Restore meaning

Official macro-library context menu has an explicit empty-folder operation and
batch import/export in addition to individual import/export and whole-library
serialization. A flat replacement library with folder metadata can preserve
macro execution while differing in these host-only organization operations.

Official Restore is a current-profile defaults flow. Handler `0x41B860`
opens confirmation dialog `0x45DD50`; only return1 proceeds. It calls
`0x444A70` at `0x41B9EC` to initialize the current profile, preserves its name,
serializes with `0x42F910`, sends the resulting configuration through
`0x435F70`, and refreshes UI with `0x42CF20`. This is sufficient evidence for
a “Restore current profile defaults” UI; it is not evidence for a distinct
firmware factory-reset command.

No pairing/firmware-maintenance implementation, custom RGB color write,
movement-light-off write, or3311 LOD control is established by this audit.
