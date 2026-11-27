# X23 Pro official program: static HID findings

Analysis date: 2026-11-27. No official program, DLL, or embedded firmware was executed, and this analysis sent no device command. Virtual addresses below assume PE image base `0x00400000`.

## Evidence and identity

- Installer: `X23PRO三模鼠标驱动.exe`.
- Installer SHA-256: `73aa1a9b638d6956e4ad6f1c2d6b2fac15d0823953feedf9cd7d80d7654b6ca5`.
- `GamingMS.exe`: PE32, product `EWEADN X23 Pro`, product/file version `1.0.0.1`. Native Win32/MFC program.
- Direct imports from `HID.DLL`: `HidD_SetFeature`, `HidD_GetFeature`, `HidD_GetAttributes`, `HidD_GetPreparsedData`, `HidP_GetCaps`, `HidD_FreePreparsedData`, `HidD_GetHidGuid`.
- Device matching uses VID `0x04F3` and PIDs `0x026E`, `0x026F`, `0x026D` (VA `0x432D6E` onward; repeated in open/read functions).
- Mode mapping from connection flags and status-image controls: `026E` wired, `026F` wireless, `026D` BLE. Status controls `D51`/`D52`/`D50` load `Status_Wired.png`/`Status_Wireless.png`/`Status_BLE.png` at `0x40ADEC`, `0x40AF11`, `0x40B036`. Mode selection is at `0x43296C` onward.

## Read-only input status

The enum function (`0x432C30`) obtains `HIDP_CAPS`. For PID `026F`, it first selects the collection whose `InputReportByteLength == 0x20` (`0x432DEB`), and saves the enum index to object offset `0x224` (`0x432DFA`). The later status thread (`0x434400`) enumerates that index and reads `Caps.InputReportByteLength` bytes via `ReadFile` (`0x4345B8`–`0x4345CB`). It does not further filter a Usage value. The separate fallback test of `Caps.UsagePage == 0x0A` (`0x432E02`) identifies the companion interface. The current machine experimentally exposes the working 32-byte input stream at MI01/Col04; this was established by a separate read-only probe.

The thread accepts report ID `0x04` (`0x4345DF`) and decodes:

| Byte, including report ID | Meaning | Evidence |
| --- | --- | --- |
| 0 | `0x04` status report | `0x4345DF` |
| 1 | Wireless mouse online flag; 0 means offline | `0x434633`–`0x434647`, offline handling `0x434BD6` |
| 2 | Current DPI stage, zero-based | `0x434656`–`0x43467C`; display explicitly adds 1 at `0x434D92` |
| 3 | Polling-rate code | `0x4346FD`–`0x434739` |
| 4 | Battery percent | `0x434682`–`0x434686` |
| 5 | Charge status: 1 charging, 2 full; other => neutral | `0x43468C`–`0x4346B6`; full forces battery 100 at `0x4346AD` |
| 6 | Lighting-mode code: 2 breathing, 3 steady, 4 neon, other (including 0) off | `0x43477A` onward; language array resolution described below |
| 7 | Host app/action trigger index; nonzero becomes index minus 1 | `0x434819`–`0x43487C` |
| 8 | Device capability/transport-related value, known 8/4/1 | `0x4346CC`–`0x4346F3`; exact semantics not established |
| 9 | Sensor code | `0x43489B` onward |

Rate codes, confirmed by both decode and displayed strings (`0x434DC8` onward):

| Wire code | UI index | Label |
| --- | --- | --- |
| `08` | 0 | 125 Hz (`0x6196F4`) |
| `04` | 1 | 250 Hz (`0x619700`) |
| `02` | 2 | 500 Hz (`0x61970C`) |
| `01` | 3 | 1000 Hz (`0x619718`) |
| `11` | 4 | 2000 Hz (`0x619728`) |
| `12` | 5 | 4000 Hz (`0x619738`) |
| other | 6 | 8000 Hz (`0x619748`) |

The shared official binary having high-rate labels does **not** establish that the user's device supports those rates. Its supplied skin assets only contain 125/250/500/1000 Hz buttons. Expose those four rates for this adapter.

Lighting labels were resolved via the language array at `0x9B68A0`, initialized as 500 strings (`0x401450` onward) and filled by numeric localization index (`0x42C453`–`0x42C461`). Thus globals `0x9B6A34`, `0x9B6A38`, `0x9B6A3C`, `0x9B6A54` refer to language keys 101/102/103/109. The supplied `Lan_En.txt` has Breathing/Steady/Neon/None, and Chinese key 109 is 关闭. Input byte 6 branch logic selects keys 101/102/103 for codes 2/3/4, otherwise 109. A current byte of 0 may therefore be displayed as off, as the official UI does. This does not validate hardware light-setting writes.

Sensor code mapping (`0x4348A5`–`0x4349F4`): `04 -> 3104`, `11 -> 3311`, `25 -> 3325`, `27 -> 3327`, `12 -> 3212`, `35 -> 3335`, `60 -> 3360`, `70 -> 3370`, `89 -> 3389`, `95 -> 3395`, `50 -> 3950`, `99 -> 3399`. This evidence establishes the number `3311`, not a manufacturer prefix; do not infer `PAW` from this binary alone.

Separate read-only probe observed the following on the user's physical receiver:

```text
04 01 03 01 14 00 00 00 01 11 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

It indicates online, DPI stage 4, 1000 Hz, battery 20%, neutral charging status, lighting code 00, sensor 3311. It does not contain actual CPI/DPI values for each stage.

## Smallest independent write path: polling rate

The official program implements a discrete polling-rate command. It does not merge a large config structure or touch a DPI/button payload in this path.

`HidD_SetFeature` receives a **32-byte buffer including report ID**, with the exact format below:

| Byte | Value |
| --- | --- |
| 0 | `06` |
| 1 | `04` command |
| 2 | Sequence byte |
| 3 | `01` |
| 4 | Checksum, calculated with this byte zero |
| 5 | Rate code (`08`, `04`, `02`, `01`) |
| 6–31 | `00` |

Checksum is `sum(buffer[0:32]) & 0xff` with byte 4 initially zero. It includes the report ID. The official code initializes the sequence to `01` at `0x40A51C`, copies it to byte 2, then increments the byte (`0x437A49`–`0x437A56`), naturally wrapping modulo 256.

For example, sequence 1 and 1000 Hz:

```text
06 04 01 01 0D 01 00 00 00 00 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

Addresses: zero initialization `0x437A2D`–`0x437A35`; report ID `0x437A3A`; command `0x437A40`; rate `0x437A5E`–`0x437A65`; word at byte 3 set to 1, clearing checksum `0x437A71`; summation `0x437A81`–`0x437A97`; `SetFeature(..., 0x20)` at `0x437AB5`–`0x437AB9`.

After writing, the official program sleeps 60 ms (`0x437ABB`–`0x437AC7`), clears the buffer, puts `06` at byte 0 (`0x437AD5`–`0x437AEA`), and calls `GetFeature(..., 0x20)` (`0x437B05`–`0x437B09`). It checks **only that byte 1 is nonzero** (`0x437B0F`–`0x437B16`); it does not verify matching command, matching sequence, response checksum, or `HidD_GetFeature` success at this point. Therefore there is no static evidence that command/sequence fields must be echoed. An implementation may record the complete ACK bytes for diagnosis, but must not invent an echo contract.

On a zero byte-1 response the official code sleeps 150 ms, increments a retry count, and retries while count <= 3 (`0x437B18`–`0x437B30`), with a new sequence on each retry. A safer independent controller should serialize one operation, return an error on a failed native API call, and prefer the subsequently observed input report 04 byte 3 as independent verification. Do not claim a verified device change based on a successful SetFeature call alone.

Although the current interface's feature capability is larger, the official API call here explicitly passes 32. Match the library's native Windows length behavior; do not add report padding merely from `FeatureReportByteLength` without verifying library/API behavior. No hardware write was performed by this analysis.

## DPI writing: complete six-stage overwrite confirmed; readback not established

**Follow-up:** `DPI-PROTOCOL.md` now provides the complete independently confirmed
six-stage overwrite command, enable-mask semantics, ACK behavior, static tests,
and a complete GetFeature-path audit. The earlier analysis below still applies
to preserving unknown existing values: no reliable full-table readback is known.

The official DPI command uses report 06, command 02, sequence/checksum as above, and **two packets**:

- First byte 3 `02`; byte 5 current zero-based stage, byte 6 enabled-stage mask, bytes 7–22 eight little-endian 16-bit X values, rest zero. VA `0x4373CE`–`0x43753E`.
- Second byte 3 `12`; same bytes 5 and 6, bytes 7–22 Y values. VA `0x4375D0`–`0x437748`.

Only six stage values are populated in the application transfer-building loop (`0x437090`–`0x43713B`); the remaining slots come from the cleared buffer. The code maps UI indices through a sensor-specific encoding table at `0x6597A0` before placing each uint16 in the wire payload.

For sensor 3311, the binary builds 120 possible UI entries (`0x408AB9`–`0x408CAB`) with display DPI `(index+1)*100`, range 100–12000, and wire value equal to the zero-based UI index. Display multiplies the separate display table by 50 (`0x434DAB`). `dpi-3311-table.json` records the extracted table. A physical sensor input of `11` therefore does not imply the 26000 DPI range of a different sensor.

The bundled `default*.psf` files contain legacy single-byte names `XYSettingNValue`, while the executable's only matching serialized strings are `XYSettingNValueX` and `XYSettingNValueY` (`0x619ABE`, `0x619AF2`). Do not assume those old default indices establish the currently programmed hardware DPI values. A conditional interpretation of raw values 08/0E/16/1E/30/32 under the 3311 table would yield 900/1500/2300/3100/4900/5100, but that is **not** a verified active profile.

No full config readback command was established. `GetFeature(5, 32)` (`0x439B90` onward) reads a status/version-style response beginning `05 31 30 31 30`, not the DPI table. Consequently a safe read-modify-write of DPI slots is not established. Keep DPI hardware writes disabled until a reliable profile source or genuine full configuration readback is available, or the user explicitly chooses a whole new six-stage configuration with that behavior clear.

## Buttons and other commands

Report 06 command 01 packages key assignment data at `0x436D19`–`0x436DD8`. It copies 20 triples from an internal assignment structure. Some assignments depend on macro storage and multiple additional commands. The generic program supports more mappings than the physical six buttons. Full semantics and preservation are not validated, so do not enable hardware button writes based on this partial decoding.

Other observed report-06 commands include 03 DPI colors, 05 an advanced setting, 06 lighting, 07/08 further settings, 09 a further sensor setting, 0F pairing-related data and 10/11 macro operations. Avoid emitting them until their precise role is validated. Report `BF` paths elsewhere in the binary are firmware maintenance; they are outside normal configuration scope.

Focused static dumps in this directory: `disasm-hid.txt`, `disasm-dpi-table.txt`, `disasm-rate-labels.txt`, `disasm-mode.txt`, `disasm-status-icons.txt`, `disasm-dpi-defaults.txt`, `disasm-keymap.txt`. These are evidence only and should not be shipped as runtime assets.
