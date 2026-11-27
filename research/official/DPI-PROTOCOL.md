# X23 Pro / sensor 3311: complete six-stage DPI write

Static inspection of the supplied `GamingMS.exe`, image base `0x400000`.
No official executable or DLL was run, and this research made no hardware write.

## Confirmed scope

The executable provides a dedicated command (`report 06`, command `02`) for the
DPI table. It sends two independent axis reports. The command does not contain
button, lighting, polling-rate, debounce or sleep fields. It can therefore be
used as an explicit **replace all six DPI stages** operation without sending the
other configuration commands. This is not a merge with the device's old values.

`NativeProtocol.BuildDpi` applies the same six requested values to both X and Y
and enables all six stages. `NativeExtendedProtocol.BuildDpiExtended` accepts
independent six-value X/Y arrays and a nonzero six-bit enable mask containing
the active stage. The two unused slots and reserved bytes match the official
program's zero fill. Writes are restricted to sensor ID `0x11` (3311).

## Sensor range and encoding

- `0x408AAB`: load sensor identifier `0x3311`; `0x408AB0`: compare sensor.
- `0x408AF9`: set table length to `0x78` = 120.
- `0x408C70`–`0x408C85`: copy 120 UI table entries to `0x659F70`.
- `0x408CA0`–`0x408CAB`: wire table `word[0x6597A0 + 2*i] = i`.
- The extracted UI table yields 100, 200, ... 12000 DPI. Display conversion at
  `0x434DAB` multiplies the UI table element by 50. Extracted values and encoding
  are recorded in `dpi-3311-table.json`.
- Therefore for this sensor, `wire = dpi / 100 - 1`, uint16 little endian.

Accepted user range: integer 100–12000, in steps of 100. No assumption of a
3395/PAW sensor or support for other sensors is made.

## Active stage and enable mask

The official internal structure has:

- enabled stage mask at `profile + 0x9B5998`;
- eight X UI indices at `profile + 0x9B599A`;
- eight Y UI indices at `profile + 0x9B59AA`;
- current **zero-based** stage at `profile + 0x9B59BA`.

At `0x42DF10`–`0x42DFD6`, eight checkboxes accumulate bits `01,02,04,08,10,20,40,80`,
and `0x42DFE3` stores the result in `0x9B5998`; this proves mask semantics.
The passive report-04 byte 2 is copied to the current-stage field at `0x434656`–
`0x43467C`. UI display adds 1 at `0x434D92`.

`0x43704D`–`0x43708F` clears the 0x400-byte staging buffer, copies the active
stage to staging byte 0 and mask to staging byte 1. `0x437090`–`0x43713B` maps
exactly six X/Y values through `0x6597A0` and fills their little-endian pairs.
The remaining two slots stay zero.

## Exact write reports

All offsets below include the HID report ID. **Each logical report is 32 bytes
total.** Do not prepend another report ID or add payload bytes. `HidController`
separately places the logical report in its capability-sized transfer buffer;
that transport buffer does not change the packet builder's 32-byte contract.

| Offset | X report | Y report |
|---|---|---|
| 0 | `06` report ID | `06` |
| 1 | `02` command | `02` |
| 2 | sequence | `(sequence + 1) & FF` |
| 3 | `02` | `12` |
| 4 | checksum | checksum |
| 5 | requested zero-based active stage 0–5 | same |
| 6 | enable bitmask `01`–`3F`, containing the active stage; `3F` enables all | same |
| 7–18 | six uint16LE X encodings | six uint16LE Y encodings |
| 19–22 | `00 00 00 00`, unused stage slots 7/8 | same |
| 23–31 | zero | zero |

Checksum is `sum(report[0..31]) & 0xFF` with byte 4 set to zero first. It includes
the report ID. The sequence is copied then incremented in a byte; wrap is allowed.

X packet construction is `0x4373CE`–`0x4374EC`; checksum
`0x4374F2`–`0x43751C`; `HidD_SetFeature(..., 0x20)` at `0x43753A`–`0x43753E`.
Y construction is `0x4375D0`–`0x4376EE`; checksum
`0x4376F4`–`0x437726`; `SetFeature(..., 0x20)` at `0x437744`–`0x437748`.
Only the later command `06` has a 33-byte write (`0x437E31`); that length does not
apply to DPI command `02`.

Example: `[400,800,1600,3200,6400,10000]`, active stage index 2, starting seq 1:

```text
X: 06 02 01 02 26 02 3F 03 00 07 00 0F 00 1F 00 3F
   00 63 00 00 00 00 00 00 00 00 00 00 00 00 00 00
Y: 06 02 02 12 37 02 3F 03 00 07 00 0F 00 1F 00 3F
   00 63 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

## ACK and verification boundaries

After each axis write the official program waits 60 ms, zeroes its buffer,
sets byte 0 to 6, and performs `HidD_GetFeature(..., 0x20)`:

- X: wait `0x437540`, GetFeature `0x43758A`–`0x43758E`, ACK test `0x437594`.
- Y: wait `0x43774A`, GetFeature `0x437794`–`0x437798`, ACK test `0x43779E`.

The official ACK condition is only **byte 1 != 0**. It does not validate a
command/sequence echo. On a zero ACK, official code waits 150 ms then retries
that axis, at most four attempts with a fresh sequence each time. A replacement
can fail closed rather than retrying automatically; it must report a partial
failure if X was accepted but Y failed. Native SetFeature/GetFeature failures
are failures, not ACK acceptance.

Passive report `04` byte 2 can confirm the requested stage. The same report can
confirm polling rate and sensor remain unchanged. It contains no actual X/Y
table values and **does not verify all six DPI values**. No reliable complete
table readback was established from the official program. The native
`ApplyResult.Accepted` records complete ACK acceptance. Its message can report
an observed stage, but `Verified` remains false for the complete DPI table.
Do not call this a complete configuration readback.

Packet builders are `NativeProtocol.BuildDpi` and
`NativeExtendedProtocol.BuildDpiExtended`; the native `HidController` coordinates
the two writes. Hardware-free coverage is in `NativeProtocolTests.cs` and
`native/tests/NativeExtendedProtocolTests.cs`.

## Complete GetFeature-path audit

The normal-configuration GetFeature import is IAT `0x5E61E8`. Its direct calls
are `0x435A23`, `0x435E8D`, `0x436E29`, `0x43758E`, `0x437798`, `0x4379EB`,
`0x437B09`, `0x437C28`, `0x437D48`, `0x437E8B`, and `0x439B5C`: these follow
SetFeature writes, read report 06, and inspect only ACK byte 1. They do not parse
DPI table values out of the response.

The same import is loaded into EBX at `0x437FE8`/`0x4380EF` and
`0x43829B`/`0x4383C6`; the eventual indirect calls at `0x438137` and `0x43840E`
are also report-06 ACK reads following command-07 and command-08 writes.

The remaining normal read-only path, `0x439BC2`/`0x439C0B`/`0x439C50`, reads
report 05, 32 bytes. The parser `0x439C70` requires its `05 31 30 31 30` prefix,
uses bytes 5 and 8/9 for status/version state, and never copies a DPI table.

All later direct GetFeature calls (`0x452104`, `0x452849`, `0x452AED`,
`0x452E6A`, `0x453166`, `0x4538FA`, `0x453B06`, `0x454118`) are in a separate
report-BF, 136-byte maintenance region. Their corresponding request report-ID
assignments are respectively at `0x4520B6`, `0x4527E3`, `0x452A80`,
`0x452DFD`, `0x4530F9`, `0x45388D`, `0x453A8D`, `0x4540CA`. They are not an
established DPI readback protocol and must not be used by normal settings IO.

HID imports contain neither HidD_GetInputReport nor an IOCTL helper. The
established passive input report is 04. This audit finds **no complete DPI-table
readback implemented by this official program**; it is not a proof that the
firmware could never expose one. A future readback capability requires separate
protocol evidence rather than guessing a read flag or probing maintenance IO.
