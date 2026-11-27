# X23 Pro / 3311 hardware macro protocol

Audit date: 2026-11-27. Source: `X23PRO三模鼠标驱动.exe`, safely extracted `GamingMS.exe`, SHA-256 `4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489`. PE32, image base `0x00400000`. All addresses below are executable virtual addresses.

This reconstruction used static PE inspection and hardware-free tests. It did **not** execute the official EXE/DLLs, send a macro packet, clear the mouse's macro memory, or claim hardware verification. Controller acknowledgements indicate transport acceptance; they do not prove macro memory or execution correctness. No confirmed macro-library readback was found.

The independently traced host/loop/event evidence is in `MACRO-HOST-AUDIT.md`.

## Execution and binding

Macros are compiled into device memory and bound as action type `90`. Report04 byte7 instead selects one of the six physical button records and launches that record's host string with `ShellExecuteW`; it is not a host keyboard/mouse macro playback request. Evidence: `4338DC`, `434066`, `434869`, accessor `446960`, string accessor `4465C0`.

Three-byte button binding, constructed at `4355DE..435607`:

```
90 ((loopMode << 4) | slot) repeatCount
```

| Loop mode | Value | Repeat byte |
|---|---:|---|
| While physically held | 1 | 0 |
| Repeat specified count | 2 | 1..255 |
| Until next press | 4 | 0 |

Loop assignments: `4641CE..4641F8`; count clamp: `466F1C..466F8A`. Macro constructor defaults to mode2/count1 (`440ADB`). Slot allocation starts at1 and reuses a slot for repeated references to the same macro among six physical key bindings (`4351C3`, `435452..435462`). Although internal caches cover more indices, only **slots1..6** are exposed by the new implementation because that is the statically proven binding allocation range.

## Editor actions and safe public model

Official macro objects occupy `0x3FC` bytes:

| Offset | Meaning |
|---|---|
| `+0` | Name/string |
| `+4` | Library index |
| `+8` | Raw action count |
| `+0xC` | 250 raw four-byte actions |
| `+0x3F8` | Loop type |
| `+0x3F9` | Repeat count |
| `+0x3FA` | Non-delay device command count |

Raw capacity250 is enforced by `440BF6..440C08`. Non-delay capacity125 is explicitly enforced during recording (`46458D..464594`) and two-event insertion (`467AB4..467AC1`). New protocol validation rejects excess counts, empty deployment macros, unrecognized keyboard mappings, invalid ranges and unknown enum values.

Raw actions are `[VK_or_type, flags, aux, value]`:

| Raw type | Meaning |
|---|---|
| `03` | Delay, next three bytes unsigned big endian |
| Windows VK | Keyboard event, remaining payload zero |
| `E0..E4` | Mouse buttons left/right/middle/back/forward |
| `E5` | X movement, negative left / positive right |
| `E6` | Y movement, negative up / positive down |
| `E7` | Wheel, **negative up / positive down** |

For keyboard and mouse buttons `flags=00` is **Down**, `flags=80` is **Up**. `467AD5..467B1E` inserts three records at the *same* index; `440BF0` shifts existing elements right. The final order is A-down `41 00 00 00`, delay50 `03 00 00 32`, A-up `41 80 00 00`. `467B5E..467B9D` independently writes that final order during editing. Reading the initial insert call sequence without accounting for shifts reverses this conclusion.

Mouse axis and wheel identities/signs are explicit in the formatter `47E298..47E2FD`, using “Move Left/Right”, “Move Up/Down”, “Wheel Up/Down” strings at `624840..6248C4`. The wheel sign follows the official editor, which is opposite to the usual Windows wheel-delta convention. Public movement/wheel values are signed nonzero `-127..127`; `Code` is zero. Public keyboard codes are Windows VK; public mouse button codes are1..5. Unused model fields must be zero.

The VK-to-HID table is the 256 bytes at `61A320..61A41F`, duplicated at `61A420`. Neither the Windows VK nor a text character can be put directly into the compressed stream. Generic Shift/Ctrl/Alt VKs10/11/12 have zero mappings; explicit left/right variants are needed. **Official VK A5 (right Alt) incorrectly maps to HID46 (PrintScreen)**, so the new encoder rejects that key instead of silently emitting the wrong event. Unmapped and invalid pseudo-key keyboard inputs are also rejected. Valid PrintScreen VK2C remains supported. This is an explicit compatibility limitation, not a claim that right Alt was tested on hardware.

## Three-byte device commands

Serializer: `435750..435848` and repeated send staging `435B40..435C3C`.

Each non-delay action absorbs only its immediately following delay. Standalone delays produce no command in the official program; the delay is clamped to4095ms. The new compiler instead requires0..4095ms and rejects leading/consecutive delays on deployment to avoid silent timing loss. Official text import keeps such bounded delays available for editing, then deployment validation explains the limitation.

```
b0 = eventKind | (up ? 80 : 00) | ((delay >> 8) & 0F)
b1 = delay & FF
b2 = eventValue
```

| Kind | `eventKind` | `eventValue` |
|---|---:|---|
| Regular keyboard | `30` | Mapped HID usage |
| Keyboard modifier | `20` | `1 << (usage & 7)` |
| Mouse button | `10` | `1 << (buttonCode - 1)` |
| MoveX | `40` | Signed byte |
| MoveY | `50` | Signed byte |
| Wheel | `60` | Signed byte |

Examples: A-down+delay50 = `30 32 04`; A-up = `B0 00 04`; left Ctrl-down = `20 00 01`; left button-up = `90 00 01`; moveX-left1 = `40 00 FF`; wheel-up1 = `60 00 FF`.

## Complete library replacement

The official path validates/stages active macros, clears **all hardware macro slots**, then rewrites the active macros. A write of a single slot through that sequence also removes other slots. The new API is deliberately named `BuildReplacementPlan` and requires `acknowledgeFullReplacement=true`. It validates and snapshots the entire enumerable before constructing any report. It refuses an empty replacement; no standalone clearing API is exposed.

All reports are32 bytes including report ID06. Byte4 is an unsigned eight-bit sum of all32 bytes with byte4 zero. The caller-supplied sequence is used on the first report, then increments modulo256 on every packet.

First packet (`435973..435A23`):

```
b0=06 b1=11 b2=seq b3=01 b4=sum b5=FF b6..31=0
```

This **clears the complete macro memory**. Official delay before ACK GetFeature06 is60ms.

For each active macro, compile a stream of `commandCount*3` bytes. Divide it into25-byte chunks, including splits across command boundaries. The count is `ceil(streamLength/25)`, maximum15 because of the125-command limit. Write (`435CEB..435F2C`):

```
b0=06 b1=10 b2=seq
b3=(zeroBasedChunkIndex << 4) | totalChunks
b4=sum
b5=numberOfStreamBytesInThisChunk + 1
b6=slot
b7..31=up to25 stream bytes, zero-padded
```

Official ACK delay is120ms per upload chunk. ACK acceptance only checks returned byte1 nonzero. The original retries with another sequence; the pure builder provides no I/O or retry and the controller must serialize the entire plan under its write gate. Failures can leave the hardware library partially replaced and must be reported rather than declared successful. Changing a local macro, selecting it or importing a file never executes this plan automatically.

## Official text formats

The `.mlf`, `.mkf` and `.mbf` extensions use the same `MacroLibrary` text grammar. File-dialog/export/import references: `468650..468772`, `4688B0`; library writer `465EC0`. The supplied default `.mlf` contains only an empty header, so populated compatibility is based on the writer's positive static evidence and independent test fixtures, not a populated vendor sample.

```
[MacroLibrary]
MacroKeyIndex=2
Select Locaton:stage=-1;stage0Index=0;stage1Index=0;stage2Index=0;
++++++++MacroItemName=Example
MacroItemLocation:stage=0;stage0Index=0;stage1Index=0;stage2Index=0;
MacroItemIsFolder=0
MacroItemFolderIsOpen=0
MacroKeyIndex=1
MacroKeyLoopType=2
MacroKeyLoopNum=1
MacroActionNum=3
MacroCommandActionNum=2
AllAction=410000000300003241800000[zero-filled remaining raw records]
```

The actual `AllAction` line has **no spaces, brackets or separators**. Each raw record is exactly eight uppercase hex characters (`%.2X%.2X%.2X%.2X` at `61A09C`). The official writer always emits250 raw records (`466187..466249`), zero-filling unused records. Keys and format strings are at `6215A0..621878`; tab-indented equivalents represent nested folders. Top-level indices range0..59 (`466274..466277`); flat export is therefore limited to60 macros. The MFC text writer `43F290..43F344` has Unicode/BOM and narrow conversion branches; the codec takes a .NET string and leaves explicit byte encoding selection to the file layer.

`ParseOfficialText(string)` returns up to100 local definitions with new IDs and Slot0. It flattens folder hierarchy, preserves macro names/actions, checks duplicate/unknown fields, declared raw/command counts, hex, flags, padding, ranges and supported mappings. It accepts active-record-only or fully padded action lines, refuses nonzero hidden trailing records, and preserves bounded leading/consecutive delays for editing. Unused repeat values for non-count modes normalize to at least1 for local store compatibility; the binding byte remains0. It does not preserve original item IDs, folder layout or selection metadata. Imported names longer than48 characters are rejected explicitly.

`SerializeOfficialText(IEnumerable<NativeMacroDefinition>)` exports validated nonempty macros as flat top-level entries; Slot0 is permitted for local export. This API never writes a file and does not claim full original folder-layout fidelity. The app's own versioned JSON format remains the lossless storage format for its IDs/folders.

## Verification

`native/tests/NativeMacroProtocolTests.cs` compiles with system .NET Framework C#5 and runs without HID access. Current result: **9 suites, 580 assertions pass**. Independent golden cases cover raw A press/release ordering, modifiers, all mouse buttons, all movement kinds/signs, modes/binding,4095ms, the destructive clear packet, upload checksum,25-byte splitting,125commands/250raw/15chunks, sequence wrap, six slots, defensive snapshots, malformed/unknown file fields, hex/padding/count attacks and official text round trips.

The production additions are pure `native/NativeMacroProtocol.cs`; no official binary was loaded and no macro was written to the physical mouse during this audit.
