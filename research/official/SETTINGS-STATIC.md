# Section settings: static reconstruction

This note records static analysis of the user-supplied official `GamingMS.exe`.
It does not record a hardware test of these commands. Neither the official EXE
nor any bundled DLL was executed during this reconstruction. No device write
was sent for lighting, debounce, sleep or buttons.

Source SHA-256:
`4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`.
Addresses below are PE virtual addresses, image base `0x400000`.

## Common transport

The confirmed receiver transport is `04F3:026F`, MI01 Col05, Usage Page 0x0A,
Usage 0xC7, FeatureReportByteLength 136. The separate Col04 interface supplies
32-byte Input04 status. The builds here are restricted to the observed 3311
sensor ID `0x11`; shared official code is not evidence for other variants.

Logical Feature06 packets contain `b0=06`, `b1=command`, `b2=sequence`,
`b3=01`, `b4=checksum`. The checksum is the sum of b0 through b31 with b4 zero,
modulo 256. It is not a negative-sum checksum. The official code sleeps 60 ms,
then requests Feature06 length32 and tests only ACK byte1 != 0. No command or
sequence echo is established. ACK is acceptance evidence, not configuration
readback.

The native packet builders use the official logical lengths:32 for debounce
and buttons; **33 for lighting**. `HidController` separately places each
logical packet in its136-byte capability-sized transfer buffer and reads ACK
through `HidD_GetFeature` with32 bytes. Buffer padding does not add logical
payload fields.

## Lighting: command 06

The settings-difference path at `0x437308–0x43735A` clears its 1024-byte
lighting buffer and sets:

| Packet index | Contents |
| --- | --- |
| b5 | 0 |
| b6 | selected lighting mode |
| b7 | `(brightnessLevel << 4) | speedLevel` |
| b8 | direction byte (default 0) |
| b9..29 | 0 |
| b30..32 | 0 |

At `0x437D85–0x437E31`, command06 copies **25** lighting payload bytes into
b5..29, computes the common 32-byte checksum, then explicitly calls
HidD_SetFeature with length `0x21` (33). ACK reads 32 bytes at `0x437E8B`.

Lighting slider constructors provide the original native ranges:

* `0x415341`: speed control 0xC80 receives three positions, indices0..2.
* `0x414EA3`: brightness control 0xC94 receives four positions, indices0..3.
* `0x47EBF0–0x47ECE5`: slider stores position count and creates its positions.
* `0x42E002–0x42E02D`: selected position indices are stored directly in profile.
* `0x43732F–0x437343`: both indices increment before being packed.

Thus transmitted speed is1..3 and brightness is1..4. The native UI and
`NativeProtocol.BuildLighting` use these integer levels directly. Only the off
mode turns light off.

Supported mode mapping:

| App mode | Value | Evidence |
| --- | --- | --- |
| off | 0 | constructor takes translated None at `0x44536E–0x445399`, then sets mode word0 at `0x4453B9`; speed is disabled for mode0 at `0x43127F–0x431297` |
| breathing | 2 | Input04 parser selects translated Breathing at `0x43380E–0x433818` |
| static | 3 | parser selects Steady at `0x43381A–0x433824` |
| spectrum | 4 | parser selects Neon at `0x433826–0x433830` |

The actual translation values are `101=Breathing`, `102=Steady`, `103=Neon`,
`109=None` in the supplied `config/Lan_En.txt`. The Input04 path copies the
reported mode directly into the same profile mode field at `0x433849`.

The changed-setting packet contains no custom RGB payload. The official
program also has a more complex initial buffer serializer with color data,
but it is not the command06 changed-setting path reconstructed above. The
native application does not provide a custom RGB write control.
`NativeProtocol.BuildLighting` uses direction0;
`NativeExtendedProtocol.BuildLightingExtended` accepts direction0 or1.

Input04 byte6 can confirm the mode. It cannot confirm brightness, speed,
direction or any color. `HidController` may report an observed mode in its
message, but `ApplyResult.Verified` remains false for the complete lighting
section.

## Debounce: command 09

Profile structure base is `0x9B5630 + profileIndex*0x3B0`. The constructor
`0x444A70...` associates profile offset0x94 (`0x9B56C4` for profile0) with
`KeyDebounce`, default text `2`. It is **not** command05: command05 is
LiftDetectionHeight.

* `0x41AA7F–0x41AA96`: debounce control0xDCA receives 31 slider positions.
* `0x47EBF0–0x47ECE5`: positions are indices0..30.
* `0x42D299–0x42D310`: value is used directly and formatted as `%dms`.
* UTF-16LE literal `0x619808` is `%dms`.
* `0x42E08C–0x42E0A7`: current index is passed to the debounce setter.
* `0x436FF0–0x43702F`: profile text is parsed in decimal into the write value.
* `0x437C78–0x437CB8`: b1=9 and b5=debounce, other payload bytes zero.
* `0x437CF8`: HidD_SetFeature length32.
* `0x437D48`: Feature06 ACK length32.

The validated range is integer0..30 milliseconds. This command changes only
the one debounce value. Input04 has no debounce field. A valid ACK plus a
healthy subsequent status may be reported as accepted, never as a readback of
the actual debounce value. The native `ApplyResult.Verified` remains false and
its message explains the ACK-only acceptance boundary.

## Sleep and movement wakeup: command 07

The constructor establishes profile keys:

| Profile value pointer | Key |
| --- | --- |
| 0x9B56AC | MoveLightingOnOffMode |
| 0x9B56B4 | PowerDownTime |
| 0x9B56BC | LiftDetectionHeight |
| 0x9B56C4 | KeyDebounce |
| 0x9B56CC | MotionWakeup |
| 0x9B56D4 | AngleSnap |
| 0x9B56DC | MotionSync |
| 0x9B56E4 | RippleControl |

The function at `0x437EC0` reads PowerDownTime (`0x437F31`) **and MotionWakeup**
(`0x437FA6`). Command07 b5=PowerDownTime and b6=MotionWakeup at `0x438030...`;
write length32 at `0x4380D7`, ACK at `0x438137`. This is not a sleep-only command
and the second byte is not movement-lighting. `NativeProtocol.BuildSleep`
requires **both** explicit typed arguments `(int minutes, bool motionWakeup)`.
The application sends the complete user-selected pair rather than treating
an unobserved device value as known.

The source contains power slider values `[1,2,3,5,8,10,12,15]` at `0x61A520`.
An independent static audit confirmed these are **minutes**, with no scaling:
the display at `0x42D6D0/0x42D6DE` joins the raw integer with localization
key267 (`minutes`), and the slider save path carries its raw minute value.
MotionWakeup permits0/1, where1 enables wakeup through movement. Profile
defaults are10 minutes andfalse; these are not the connected mouse's current
values.

The builder sends cmd7 as one logical32-byte report, with b5=minutes,
b6=motionWakeup?1:0, and b7..31=0. Both settings have no Input04 readback,
so `ApplyResult.Verified` remains false and the result reports ACK acceptance
only. See `SLEEP-PROTOCOL.md` for the full units, allowed-choice,
Boolean, serialization and ACK evidence.

## Buttons: command 01

The physical order and action tables were independently corroborated by a
second static audit. See `BUTTONS-PROTOCOL.md` for its complete table/handler
evidence. `NativeProtocol.BuildButtons` covers the15 base actions listed
below. The application uses `NativeExtendedProtocol.BuildButtons` for the
full validated action catalog and typed combination/fire/macro definitions;
it does not accept arbitrary raw action bytes. The extended catalog and
binding evidence are documented in `FEATURE-PARITY.md` and `MACRO-PROTOCOL.md`.

At `0x435F7B–0x435F8C`, the initial key cache (object+0xD7AE0) is filled with
0xFF. Six action triples are placed at cache+2 through cache+19. At
`0x4360CE–0x436101`, profile slots3 and4 are swapped for wire serialization.

The changed-setting path `0x4369A0...` fills a temporary buffer with 0xFF,
writes two internal header bytes followed by the same six profile triples,
and swaps slots3/4 at `0x436B31–0x436B7A`. It copies only 20 total cache bytes
(header2 + six triples18) at `0x436C3B–0x436CFC`. Unused cached tail remains FF.

At `0x436D60–0x436D84`, the serializer copies **20 triples** into a cleared
Feature06 buffer from cache+2. However, the actual HidD_SetFeature call at
`0x436DD4–0x436DD8` passes **32 bytes**, not65. Therefore only b5..31 (27 payload
bytes, or nine triples) are transmitted. First six triples occupy b5..22;
b23..31 are FF. A compatible builder must match that exact32-byte shape.

The supplied official default0.psf labels profile slots and literal triples:
Key0 Left100100, Key1 Right100200, Key2 Middle100400, Key3 Forward101000,
Key4 Back100800, Key5 DPI-cycle400100. These literals are profile data, not
evidence for arbitrary keyboard, macro or consumer-control encodings. Their
default construction at `0x444F16`, `0x444FDA`, `0x44509E`, `0x445162`,
`0x445226`, and `0x4452EA` independently confirms those meanings. After the
explicit3/4 swap, wire order is **left, right, middle, back, forward, dpi**.

| App action | Literal bytes |
| --- | --- |
| left-click | 10 01 00 |
| right-click | 10 02 00 |
| middle-click | 10 04 00 |
| back | 10 08 00 |
| forward | 10 10 00 |
| dpi-cycle | 40 01 00 |
| dpi-up | 40 02 00 |
| dpi-down | 40 03 00 |
| play-pause | 80 CD 00 |
| mute | 80 E2 00 |
| volume-up | 80 E9 00 |
| volume-down | 80 EA 00 |
| copy | 70 01 06 |
| paste | 70 01 19 |
| disabled | 00 00 00 |

These are literal official table bytes, including the **70** prefix for
copy/paste. Do not substitute another keyboard HID report encoding.

* Basic menu table reads: `0x472393/0x4723AB/0x4723BB`, tables
  `0x61A57F/0x61A56B/0x61A557`.
* DPI menu reads: `0x474788/0x47479E`, tables `0x61A5C7/0x61A5C3`.
* Media reads: `0x47599C/0x4759AC/0x4759BC`, tables
  `0x61A5EB/0x61A5DF/0x61A5D3` (relevant indices5..8).
* Copy/paste reads: `0x47649C/0x4764AC/0x4764BC`, tables
  `0x61A60F/0x61A603/0x61A5F7`.
* Disabled index17 is all-zero in the basic tables and is directly assigned
  zero at `0x425257–0x425276`.

The official app preserves a left-click assignment: `0x4223AB–0x4223DA`
counts records with bytes10 01; if none remain, `0x422410–0x422431` restores
one. Our validator requires at least one left-click and reports an actionable
error instead of silently rewriting a choice. It permits moving left-click
to another physical button.

Input04 contains no assignment triples. ACK plus healthy subsequent status
does not establish that a key's action was read back;
`ApplyResult.Verified` therefore remains false for button writes.
