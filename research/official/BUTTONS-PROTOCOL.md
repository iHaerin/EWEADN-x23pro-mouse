# X23 Pro six physical buttons: order and official action triples

Static-only analysis of the supplied `GamingMS.exe`, image base `0x400000`.
No official program or DLL was executed; no hardware IO was performed.

## Physical order in command 01

The executable's six internal key records are 20 bytes apart at:

| Record index | Action bytes address | Default function |
|---|---|---|
| 0 | `0x9B56F0`–`F2` | left |
| 1 | `0x9B5704`–`06` | right |
| 2 | `0x9B5718`–`1A` | middle |
| 3 | `0x9B572C`–`2E` | forward |
| 4 | `0x9B5740`–`42` | back |
| 5 | `0x9B5754`–`56` | DPI cycle |

The default profile constructor at `0x444A70` loads language labels and assigns
the corresponding defaults: left `word=0110` at `0x444F16`, right `0210` at
`0x444FDA`, middle `0410` at `0x44509E`, forward `1010` at `0x445162`, back
`0810` at `0x445226`, DPI cycle `0140` at `0x4452EA`; each third byte is zero.
The supplied `default0.psf` independently identifies Key0 left, Key1 right,
Key2 middle, Key3 forward, Key4 back, Key5 DPI cycle with those same triples.

`0x435FD2`–`0x4360C8` copies the six records into cache slots in that order.
`0x4360CE`–`0x436101` then swaps zero-based slots 3 and 4. The active write
path repeats the same swap at `0x436B31`–`0x436B7A`.

Therefore the **physical wire order** for command-01 payload bytes 5–22 is:

```text
left, right, middle, back, forward, dpi
```

This matches the replacement UI's `BUTTONS` order. The six groups of three
bytes start at report offsets 5, 8, 11, 14, 17, and 20 respectively. Do not
swap back/forward a second time when the builder already uses this wire order.

## Exact official action triples

Values below are bytes in wire order, not a host-endian integer. They were
read from the official action tables and their assignment handlers, not
inferred from another vendor or a generic HID key table.

| Replacement action | Official label | Official menu index | Triple |
|---|---|---:|---|
| left-click | Left Button (020) | main 1 | `10 01 00` |
| right-click | Right Button (021) | main 2 | `10 02 00` |
| middle-click | Middle Button (022) | main 3 | `10 04 00` |
| forward | Forward (023) | main 4 | `10 10 00` |
| back | Backward (024) | main 5 | `10 08 00` |
| dpi-up | DPI+ (040) | DPI 1 | `40 02 00` |
| dpi-down | DPI- (041) | DPI 2 | `40 03 00` |
| dpi-cycle | DPI Loop (042) | DPI 3 | `40 01 00` |
| play-pause | Play/Pause (049) | media 5 | `80 CD 00` |
| mute | Mute (050) | media 6 | `80 E2 00` |
| volume-up | Volume+ (051) | media 7 | `80 E9 00` |
| volume-down | Volume- (052) | media 8 | `80 EA 00` |
| copy | Copy (060) | office 1 | `70 01 06` |
| paste | Paste (061) | office 2 | `70 01 19` |
| disabled | Disable (034) | main 17 | `00 00 00` |

`70` for the office operations is intentional. Do not replace it with an
assumed generic keyboard-action type. The official source has `70`.

### Main-menu table evidence

- Labels 020–025 are assigned in `0x4712DA`–`0x47133B`; Disable (034) is
  assigned at `0x4713E0`–`0x4713EB`.
- `0x471A80` onward constructs main items with index 1 for label at object
  `+C8`, index 2 for `+CC`, and so on. Disable gets index 17 at `0x471D28`–
  `0x471D4D`.
- Handler `0x472393` reads first byte from `0x61A57F + index`, `0x4723AB`
  reads the second from `0x61A56B + index`, and `0x4723BB` reads the third
  from `0x61A557 + index`. It stores them at object `+C4/+C5/+C6` before
  passing the selected action onward.
- Disabled is also explicitly constructed as word zero and byte zero at
  `0x425257`–`0x425276`.

### DPI-menu table evidence

- `0x474013`–`0x47402C` copies language labels 040–042 to its three labels.
- `0x474788`/`0x47479E` read first/second action bytes from
  `0x61A5C7 + index` and `0x61A5C3 + index`; third byte is set zero at
  `0x474798`. Items use indices 1, 2, 3.

### Media-menu table evidence

- `0x475553`–`0x47556C` copies language labels 045–054, starting at the
  localization slot `0x9B6954`; `0x475770`–`0x475917` explicitly constructs
  those items with indices 1–10.
- `0x47599C`/`0x4759AC`/`0x4759BC` read the three bytes from tables at
  `0x61A5EB`, `0x61A5DF`, and `0x61A5D3`, respectively, plus item index.
- Other table values, if later needed: media-select=`80 83 01`, previous=
  `80 B6 00`, next=`80 B5 00`, stop=`80 B7 00`, mail=`80 8A 01`,
  calculator=`80 92 01`. These are not required by the current UI.

### Office-menu table evidence

- `0x475C23`–`0x475C3C` copies labels 060–068 starting at `0x9B6990`.
- `0x47649C`/`0x4764AC`/`0x4764BC` read first/second/third bytes from
  `0x61A60F`, `0x61A603`, and `0x61A5F7`, respectively, plus menu index.
- The generic assignment routine `0x430A1F`–`0x430A39` copies those three
  bytes unchanged into the selected internal key record at `+8/+9/+A`.

All labels are directly supported by the supplied `config/Lan_En.txt` and
`config/Lan.txt` resources; localization slot base is `0x9B68A0 + 4*labelId`.

## Report header, payload tail, and ACK

The other research agent independently audited the full report builder. Its
key facts agree with this analysis:

```text
b0  = 06     HID report ID
b1  = 01     key command
b2  = seq    byte sequence
b3  = 01
b4  = checksum(sum32 with b4 initially zero)
b5..22 = six action triples in the physical wire order above
b23..31 = FF, nine bytes (official cache's unused key slots)
```

The original temporary key buffer/cache is filled with `FF` at `0x435F7B`–
`0x435F8C` and `0x4369CD`–`0x4369E1`. It has a two-byte internal header and
six triples. The command builder clears its report buffer at `0x436D19`, sets
ID/command/seq/header at `0x436D26`–`0x436D4E`, then copies triples starting
from cache byte 2 at `0x436D60`–`0x436D84`. Although that loop copies beyond
the final report, `0x436DD4`–`0x436DD8` sends **32 bytes total**, so the unused
report tail is `FF`. Do not send a 65-byte packet or zero that tail.

The standard sum32 loop is `0x436D8C`–`0x436DB6`. After 60 ms, report06
GetFeature(32) occurs at `0x436E25`–`0x436E29`; ACK test at `0x436E2F` is
only byte1 nonzero. There is no mapping readback in passive report04, so a
successful write is ACK accepted, not fully verified.

## Preserve at least one left button

The official UI explicitly prevents losing every left-click assignment.
`0x4223AB`–`0x4223DA` traverses the six internal records and counts an action
with first byte `10`, second byte `01`. If the count is zero, it constructs
`10 01 00` at `0x42242A`–`0x422431` and applies it through `0x4308E0`.

The replacement should likewise reject a complete map with no `left-click`.
It may allow moving left-click to another physical button; the requirement is
at least one reachable left-click action, not a ban on editing physical left.
