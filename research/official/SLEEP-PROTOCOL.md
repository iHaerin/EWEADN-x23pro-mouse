# Sleep and motion wakeup: static reconstruction

This note records static analysis of the user-supplied official `GamingMS.exe`.
Neither that executable nor a bundled DLL was executed for this research, and
no hardware I/O was performed by this researcher. It establishes the official
UI choices and packet construction; it is not a hardware validation result.

Source SHA-256:
`4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`.
Addresses are PE virtual addresses, image base `0x400000`.

## Complete setting and supported values

Command `07` writes **both** of these fields together:

| Field | Official UI values | Official profile default |
| --- | --- | --- |
| PowerDownTime | 1, 2, 3, 5, 8, 10, 12, 15 **minutes** | 10 minutes |
| MotionWakeup | 0 = disabled, 1 = enabled | 0 = disabled |

Expose a complete, explicit two-field operation. A profile default is not
evidence of a connected mouse's current value, so a write must not silently
fill an unobserved companion field with its default. The allowed minute values
above are the official UI's supported choices; this analysis does not claim
that arbitrary byte values are safe or supported.

`MotionWakeup` means waking the mouse through movement. It is distinct from
the separate `MoveLightingOnOffMode` field controlling lighting while moving.

## Exact Feature06 command07 packet

The logical report is **32 bytes including report ID**:

| Index | Value |
| --- | --- |
| b0 | `06` report ID |
| b1 | `07` command |
| b2 | sequence byte, incremented modulo 256 |
| b3 | `01` |
| b4 | sum of b0..b31 modulo 256, with b4 zero during calculation |
| b5 | sleep time in minutes, from the official choices above |
| b6 | motion wakeup Boolean, exactly 0 or 1 |
| b7..b31 | zero |

For example, sequence `01`, 10 minutes, motion wakeup disabled yields prefix
`06 07 01 01 19 0A 00` followed by 25 zero bytes. Enabling motion wakeup with
the same sequence changes the prefix to `06 07 01 01 1A 0A 01`.

The official native call uses length32. `NativeProtocol.BuildSleep` therefore
returns32 logical bytes. `HidController` places that packet in its
capability-sized transfer buffer without changing the logical packet format.
Do not create a65-byte or137-byte logical packet.

After sending, the official program waits 60 ms, clears a buffer, requests
Feature06 length32, and accepts an ACK when response byte1 is nonzero. It does
not establish command or sequence echo. Its failure path delays 150 ms and
retries with a fresh sequence, for at most four attempts. Native transport
failure must still be treated as failure.

There is no full sleep/motion-wakeup readback in the known passive Input04
status. An ACK supports “device accepted the command”; it does not support
“read back and verified.” The native `ApplyResult.Verified` remains false for
this section.

## Evidence for units and minute choices

The supplied localization resources are under
`extracted/userappdata/GamingMouseData20241122A/config/`:

| Key | Lan_En.txt | Lan.txt |
| --- | --- | --- |
| 266 | `power down time:` | `睡眠时间：` |
| 267 | `minutes` | `分钟` |
| 268 | `lighting off while mouse move` | `移动关闭灯效` |
| 274 | `Motion wake up` | `移动唤醒` |

The localization pointer array starts at `0x9B68A0`, with four bytes per key.
Consequently, key266 is at `0x9B6CC8` and key267 at `0x9B6CCC`.

* `0x42D60A` reads the `PowerDownTime` string pointer at `0x9B56B4`.
* `0x42D624` parses it in base10. `0x42D652` places the parsed integer in ESI.
* `0x42D659` stores that integer as the slider's value at control offset `+84`.
* `0x42D661–0x42D672` searches the eight-choice array to find only the visual
  slider index at `+88`; it does not convert the underlying value.
* `0x42D6B0–0x42D6C1` formats the parsed integer through the UTF-16 `%d`
  string at `0x61A768`.
* `0x42D6D0` and `0x42D6DE` concatenate the sleep label, numeric text, and
  minutes label. The raw profile integer is therefore displayed in minutes.

The DWORD array at `0x61A520` is exactly
`[1, 2, 3, 5, 8, 10, 12, 15]`. The slider click handler at `0x44B230` loops
over eight positions. `0x44B285` reads this array; `0x44B293` stores the selected
index at `+88`, while `0x44B29C` stores the **minute value** at `+84`.

The save handler at `0x42DE60–0x42DE78` reads control `0xDAC`'s `+84` value
and passes it unchanged to `0x4460B0`. That setter pushes the integer at
`0x4460FF`, formats it with `%d` at `0x44610C–0x446112`, and saves the result
to profile offset `+84` at `0x44611D–0x446124`. There is no scaling in either
direction.

## Evidence for defaults and Boolean semantics

Profile constructor `0x444A70` creates these key/value pairs:

* `0x444D63–0x444D82`: key `PowerDownTime` at `0x61EC0C`, profile offset
  `+80`, and default UTF-16 string `10` at `0x61EC28`, offset `+84`.
* `0x444DCF–0x444DEE`: key `MotionWakeup` at `0x61EC70`, profile offset
  `+98`, and default UTF-16 string `0` at `0x61BDB0`, offset `+9C`.

The shared profile base is `0x9B5630`, placing value string pointers at
`0x9B56B4` and `0x9B56CC` respectively.

* `0x42D49E–0x42D4B8` reads and parses `MotionWakeup`.
* `0x42D4DA` gets checkbox `0xDB0`; `0x42D4EC–0x42D4F3` checks it only
  when the parsed value equals1.
* `0x42DDCC–0x42DDEC` reads that checkbox and calls setter `0x4462C0`.
* `0x4462E7–0x4462EC` normalizes input greater than0 to1, otherwise0.
* `0x446316–0x446327` formats the Boolean as `%d`, and
  `0x446332–0x446339` stores it at profile offset `+9C`.

## Evidence for serialization and acknowledgement

* `0x437F31` parses the `PowerDownTime` value into `[ebp-8]`.
* `0x437FA6` parses `MotionWakeup` into `[ebp-4]`.
* `0x437FDD–0x437FF9` copies the low byte of those two values to staging
  offsets `0xDAEE0` and `0xDAEE1`.
* `0x438038–0x438046` clears the report buffer.
* `0x438051–0x438054` sets report ID6 and command7.
* `0x43805A–0x43806C` copies and increments the sequence byte.
* `0x438072–0x438086` writes the two staged values to b5 and b6.
* `0x43808E` writes word1 at b3, making b3=1 and b4=0.
* `0x4380A0–0x4380B0` sums32 bytes and stores the checksum at b4.
* `0x4380D3–0x4380D7` calls `HidD_SetFeature` with length32.
* `0x4380DD–0x4380E9` waits60 ms.
* `0x4380FD–0x438118` clears the reply buffer and sets report ID6.
* `0x438133–0x438137` calls `HidD_GetFeature` with length32.
* `0x438139–0x438140` accepts nonzero byte1; the retry delay begins at
  `0x438142`.
