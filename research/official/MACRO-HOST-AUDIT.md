# Macro execution and binding: independent static audit

Source: supplied `GamingMS.exe`, SHA-256 `4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`, ImageBase `0x00400000`. Static inspection only; no official binary/DLL was executed and no hardware report was written.

## Execution belongs to hardware

The main executable does not import `SendInput`, `keybd_event` or `mouse_event`, and those API names are absent from its strings. It imports `KeyboardHook.dll` constructor/destructor plus `StartHook` / `StopHook`, and Windows hooks/key-state/map functions used by recording. Absence of an API alone is not proof; the positive evidence is the complete hardware macro serializer and macro binding described below.

Report04 byte7 is a distinct host *launch* mechanism, not host playback of the macro event list. Wired handler `0x433892..0x4338DC`, BLE `0x43401C..0x434066`, and wireless `0x43481F..0x434869` read nonzero b7, suppress repeats of the same index, subtract one, and call `0x446960`. That accessor accepts only indices `<6` and returns the current profile's physical-key record (`profile+0xB8+20*index`). `0x4465C0` returns that record's string field at `+4`; the status handler passes this string to `SHELL32!ShellExecuteW` (IAT `0x5E653C`). No keyboard/mouse event loop is called there. Zero b7 resets its previous-index cache, allowing a subsequent trigger of the same button.

## Hardware macro binding

Profile key action type is `0x90`: `0x43526C`, `0x4356C7` and `0x435AB5` explicitly recognize it. The three-byte action serialized by the existing command01 button path is:

```
90 ((loopType << 4) | (slot & 0x0F)) count
```

Proof: `0x4355DE..0x435607`. `slot` is assigned from 1 upward in order of first distinct macro encountered among the six bindings (`0x4351C3`, `0x435452..0x435462`). Reuse of one macro reuses its allocated slot. Its internal macro pointer is stored at key-record `+0x10`; action bytes are at `+8..+10`.

Loop constants (not zero-based UI indices):

| Meaning | Wire/profile loop type | Binding example slot1 |
|---|---:|---|
| Cycle until key release | 1 | `90 11 00` |
| Cycle until key press | 4 | `90 41 00` |
| Specified cycle count | 2 | `90 21 NN` |

Language keys194/195/196 are read at `0x460BBB`, `0x460D61`, `0x460F07`. The sequential radio controls7EF/7F0/7F1 map to flags2000/4000/8000 at `0x44B9B6..0x44BA01`, which become types1/4/2 at `0x4641CE..0x4641F8`. Count is enabled only for type2 (`0x463350`, `0x46547D`, `0x466EC2`) and is clamped to1..255 (`0x466F1C..0x466F8A`). Binding byte3 is zero for the two continuous modes. Constructor `0x440ADB` defaults type2/count1.

## Limits and event layout

The raw macro object has a250-element four-byte action array (`0x440A90`, `0x440BA9..0x440BB5`, `0x440BF6..0x440C08`). Its raw action count is the DWORD at macro+8. The byte at macro+3FA is the number of non-delay commands, enforced at125: recording `0x46458D..0x464594` checks `count+1<=0x7D`; insertion of a keyboard press/release pair `0x467AB4..0x467AC1` checks `count+2<=0x7D`.

Each raw four-byte record is `[typeOrVK, flags, aux, value]`. Type03 is a delay whose following three bytes are a big-endian unsigned integer. During hardware serialization, delay is clamped to4095ms (`0x43579A..0x4357C5`). A non-delay event absorbs only its immediately following delay record; delay records are not separately emitted. Both serialization passes use the same algorithm (`0x435750..0x435848`, `0x435B40..0x435C3C`).

For a non-delay event, map the raw first byte through the256-byte table at `0x61A320`. A compressed three-byte event is:

```
[(flags & 0x80) | kind | ((delay >> 8) & 0x0F), delay & 0xFF, encodedValue]
```

| Mapped code | Kind | Encoded value |
|---|---:|---|
| `<0x91` | `0x30` | mapped code |
| `0x91..0xE7` | `0x20` | `1 << (mappedCode & 7)` |
| `0xF0..0xF4` | `0x10` | `1 << (mappedCode & 7)` |
| `0xF5` | `0x40` | raw fourth byte |
| `0xF6` | `0x50` | raw fourth byte |
| `0xF7` | `0x60` | raw fourth byte |

The raw **down flag is00; up/release flag is80**. This corrects an earlier audit error caused by reading insertion call order as final array order. `0x440BF0..0x440C72` inserts at the requested index and shifts the existing array right. The three calls at `0x467AD5..0x467B1E` all use the same `esi` index, so insertion of `00008041`, then `32000003`, then `00000041` produces the final array **`41 00 00 00` (A down), `03 00 00 32` (50ms delay), `41 80 00 00` (A up)**. The successful edit path independently writes raw41 at index `esi` (`0x467B5E..0x467B6B`) and raw8041 at index `esi+2` (`0x467B70..0x467B9D`). Do not use the earlier reversed flag interpretation.

Axis meanings are directly confirmed by the official event-list formatter, not inferred from HID conventions:

| Raw type | Mapped code / kind | Fourth byte, interpreted as signed8-bit | Direct formatter evidence |
|---|---|---|---|
| `E5` | `F5` / `40` | negative=left, positive=right (MoveX) | `0x47E298..0x47E2BA`; strings `0x624840`="Move Left %d", `0x62485C`="Move Right %d" |
| `E6` | `F6` / `50` | negative=up, positive=down (MoveY) | `0x47E2BC..0x47E2DE`; strings `0x624878`="Move Up %d", `0x624890`="Move Down %d" |
| `E7` | `F7` / `60` | negative=wheel up, positive=wheel down | `0x47E2E0..0x47E2FD`; strings `0x6248AC`="Wheel Up %d", `0x6248C4`="Wheel Down %d" |

The formatter tests raw fourth byte `>0x7F`, negates it for the displayed magnitude and selects the first direction; otherwise it selects the second. The cursor insertion handlers also confirm E5/E6 direction encoding (`0x467CC4..0x467CF5`): modes5/6 insert E5 -1/+1, modes7/8 insert E6 -1/+1. Cursor magnitude is clamped1..127 (`0x44EDD9..0x44EDEF`) before sign is applied (`0x44EDF5..0x44EE28`). **Wheel sign is opposite the usual Windows positive=up convention**; preserve the official raw/device sign when importing or serializing macros. Do not infer unsupported mapped codes as generic keyboard usages.

Official raw-code mapping, rows00..F0 (16 bytes each):

```
00: 00 00 00 00 00 00 00 00 2a 2b 00 00 00 28 58 00
10: 00 00 00 48 39 00 00 00 00 00 00 29 00 00 00 00
20: 2c 4b 4e 4d 4a 50 52 4f 51 00 00 00 46 49 4c 00
30: 27 1e 1f 20 21 22 23 24 25 26 00 29 00 00 00 00
40: 00 04 05 06 07 08 09 0a 0b 0c 0d 0e 0f 10 11 12
50: 13 14 15 16 17 18 19 1a 1b 1c 1d e3 e7 65 00 82
60: 62 59 5a 5b 5c 5d 5e 5f 60 61 55 57 00 56 63 54
70: 3a 3b 3c 3d 3e 3f 40 41 42 43 44 45 00 00 00 00
80: 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
90: 53 47 00 00 00 00 00 00 00 00 00 00 00 00 00 00
A0: e1 e5 e0 e4 e2 46 00 00 00 00 00 00 00 00 00 00
B0: 00 00 00 00 00 00 00 00 00 00 33 2e 36 2d 37 38
C0: 35 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
D0: 00 00 00 00 00 00 00 00 00 00 00 2f 31 30 34 00
E0: f0 f1 f2 f3 f4 f5 f6 f7 00 00 00 00 00 00 00 00
F0: 81 83 32 64 85 87 88 89 8a 8b 90 91 00 00 00 00
```

## Upload and destructive full refresh

Macro staging begins `09 90 slot commandCount`; compressed event bytes start at staging+4. slot comes from binding low nibble (`0x4356FE..0x43570F`); commandCount comes from macro+3FA (`0x435721`, `0x435B04`). The official changed-macro operation first sends command11 with b5=FF (`0x435973`, `0x435991`, SetFeature`0x4359E1`), clears its eleven macro-cache regions (`0x435A5E..0x435A84`), and redownloads every distinct bound macro. This is a full-refresh path; do not silently emit the command11 FF operation as a harmless single-macro update.

Actual data command10, logical32 bytes, at `0x435D53..0x435E4B`:

| Byte | Meaning |
|---|---|
|0|06|
|1|10|
|2|sequence, increment per packet|
|3|`(zeroBasedChunk << 4) | (totalChunks & 0x0F)`|
|4|common checksum over32 bytes with b4 zero|
|5|payload byte count plus slot byte: `min(remaining,25)+1`|
|6|macro slot|
|7..31|25 data bytes, final remainder padded with zeros|

Total data length is `3*commandCount`; chunk count is `max(1,ceil(length/25))` (`0x435CEB..0x435D4A`). Thus the125-command limit yields at most375bytes/15chunks, fitting both nibbles. The actual first25-byte data pointer is cache+4 (`0x435D44`), advancing25 each chunk (`0x435F0F..0x435F2C`). Header byte5 is computed at `0x435D9F..0x435DB8`; slot copied at `0x435DBE..0x435DC6`; data copied at `0x435DD0..0x435DDE`.

SetFeature uses the same preferred wired/BLE/wireless handle selection as other commands at `0x435E20..0x435E4B`, length32. Official code then waits120ms and requests Feature06 length32; only ACK byte1 nonzero is tested (`0x435E51..0x435E9A`). Retries use a new sequence. ACK does not establish macro memory readback. No complete macro readback was found in this audit.
