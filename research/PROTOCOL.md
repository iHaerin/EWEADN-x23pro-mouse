# X23 Pro 旧款协议调查

本文件汇总对官方安装包的静态分析和设备 HID 输入报告验证，并说明当前 C# / WPF 原生程序的实现边界。没有为分析运行官方安装器、主程序或其中的 DLL。协议静态证据与隔离测试不等于真实鼠标上的逐项行为验收。

纯报文构建与状态解析位于 `native/NativeProtocol.cs`、`native/NativeExtendedProtocol.cs` 和 `native/NativeMacroProtocol.cs`；`HidController` 负责原生 Windows HID 传输与串行化写入。应用在用户修改并应用设置时写入设备，启动、连接、读取电量与导入配置不会自动应用硬件设置。完整覆盖范围见 [FEATURE-PARITY.md](official/FEATURE-PARITY.md)。

## 来源与文件指纹

| 文件 | SHA-256 |
| --- | --- |
| `X23PRO三模鼠标驱动.exe` | `73aa1a9b638d6956e4ad6f1c2d6b2fac15d0823953feedf9cd7d80d7654b6ca5` |
| 解包出的 `GamingMS.exe` | `4a80a5aff2441640041fdd54f555a6ff829dcfdcfc08965046e9cce983be0489` |

安装包为 Inno Setup 6.1.0 Unicode，3,681,989 字节；使用 [innoextract 1.9 官方 GitHub 发行版](https://github.com/dscharrer/innoextract/releases/tag/1.9) 静态解包到 `official/extracted`。鼠标主程序为 x86 MFC，版本 1.0.0.1，8,950,784 字节，OriginalFilename 为 `EWEADN X23 Pro.exe`。它通过 Windows 原生 HID.DLL / SETUPAPI.dll 访问设备，未发现必须由替代界面安装的专用内核驱动。

分析时，官方网站 [驱动下载](https://www.eweadn.cn/driver) 将“X23系列（暂不包含远大芯版本）”列在新版 E HUB 支持列表，因此不能仅凭系列名称套用新版 Hub 协议。解包程序中存在 `GamingMouse_YDX` 和 `20241115 Mouse 33XX` 字符串，与旧款方案相符。

本地证据：

- `official/disasm-hid.txt`：HID 枚举、读取线程、配置通信反汇编，地址为 PE 虚拟地址，ImageBase `0x400000`。
- `official/input-report-04-evidence.json`：被动读取的真实输入报告。
- `official/hid-capabilities-evidence.json`：WinAPI `HidD_GetPreparsedData` / `HidP_GetCaps` 的真实设备能力；句柄以 desiredAccess=0 打开。
- `official/extracted/app/config/*.psf`：官方默认配置，UTF-16LE BOM 的 INI 式文本。
- `official/extracted/app/skins/mouse/mouse_nr.png`：该驱动内置的白色鼠标俯视图；顶部没有 DPI 键。

## 设备识别和接口

官方程序支持 VID `0x04F3`，PID `0x026D` / `0x026E` / `0x026F`。通过连接标志和 `Status_BLE/Wired/Wireless.png` 图标控件的静态关联确认，`026D` 是蓝牙、`026E` 是有线、`026F` 是2.4G。模式逻辑在 `0x43296C` 附近，图标初始化在 `0x40ADEC/0x40AF11/0x40B036`。下表记录已验证 `04F3:026F` 接收器的 collection 布局，产品字符串为 `2.4G Wireless Receiver`，bcdDevice 为 `0x0109`。每个连接模式都须独立检查实际能力，不能仅从 PID 假定接口布局。

| 接口 / Collection | UsagePage | Usage | Input 长度 | Feature 长度 | 用途/验证结果 |
| --- | ---: | ---: | ---: | ---: | --- |
| MI_00 | 1 | 2 | 8 | 0 | 系统鼠标输入，不用于管理界面 |
| MI_01 Col01 | 1 | 6 | 8 | 0 | 系统键盘输入 |
| MI_01 Col02 | 12 | 1 | 3 | 0 | Consumer Control |
| MI_01 Col03 | 1 | 128 | 2 | 0 | System Control |
| **MI_01 Col04** | **10 / 0xA** | **0** | **32** | **0** | **已验证的被动状态报告接口** |
| MI_01 Col05 | 10 / 0xA | 199 / 0xC7 | 0 | 136 | Feature 通信接口；不能用于 Input 监听 |

当前 `HidController` 通过 Windows SetupAPI 枚举，并检查 VID/PID、Usage Page、Usage、报告长度和 collection。状态输入与 Feature 通信使用不同 collection；仅靠 Usage Page `0xA` 会误选 Col05，不能将它用于状态监听。有线 `04F3:026E` 与 2.4G `04F3:026F` 均受当前原生控制器支持，蓝牙写入尚未开放。

静态证据：`0x432DEB` 对 PID `026F` 的 Caps.InputReportByteLength 比较 `0x20`，然后把枚举索引存入 object+0x224；`0x434400` 读取线程使用该索引，`0x434551–0x43455A` 再次验证 PID `026F`；`0x4345C1–0x4345CB` 按 Caps.InputReportByteLength 调用 ReadFile。

## 被动输入报告 0x04

`HidController` 维护独立的状态输入句柄，通过原生 `ReadFile` 读取并交给 `NativeProtocol.ParseStatus`。状态读取不调用配置写入。已观察到的完整报告长 **32 字节，包含首字节 Report ID=4**；解析器对最小长度、最大长度、ID 与字段范围另作检查。

观测到的报告：

```text
04 01 03 01 14 00 00 00 01 11 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

该报告在一次 12 秒监听中连续三次相同，间隔约 5,000ms；重新打开句柄后的另一轮监听，第一条在 2,537ms 到达。**1,800ms 的一次性读取超时不能可靠取得状态**。建议主进程维持一个只读监听句柄，缓存报告与接收时间；界面立即读缓存并显示等待/过期状态；首次采样如使用短连接应允许 6.5 秒左右。

| 偏移 | 含义 | 实机值 | 证据与展示边界 |
| --- | --- | --- | --- |
| 0 | Report ID | `04` | 仅接受长32且ID4的报告；`0x4345DF` |
| 1 | 鼠标在线 | `01` | 非零在线、零离线；`0x434633`；离线时其余配置/电量不应当作新鲜值 |
| 2 | 当前 DPI 档位，zero-based | `03` | 表示第4档；`0x434656` 存原索引，`0x434D92` 加1格式化 `DPI-%d`。**不包含实际 DPI 数值** |
| 3 | 回报率编码 | `01` | `8→125Hz, 4→250Hz, 2→500Hz, 1→1000Hz`；`0x434700–0x434739` 转UI索引，`0x434DC8–0x434DF3` 选文字。其他编码先保留 raw，不推断本机支持高档 |
| 4 | 电池百分比 | `14` / 20 | 直接百分比；`0x434682–0x434686`；检查范围0–100 |
| 5 | 充电状态 | `00` | `1`充电，`2`满电并将显示电量置100，其余为未充电；`0x43468C–0x4346B6` |
| 6 | 灯效编码 | `00` | `2`呼吸、`3`常亮、`4`霓虹、其他值（含0）关闭；分支 `0x43479B`，语言数组base `0x9B68A0` 对应key101/102/103/109，文本分别Breathing/Steady/Neon/None |
| 7 | 宏/按键索引 | `00` | 非零时减1检索宏；`0x43481F–0x43483F`。不用于显示完整当前按键映射 |
| 8 | 回报率能力码 | `01` | 官方只接受8/4/1更新能力字段；`0x4346CC–0x4346F3`。能力语义未完整核实 |
| 9 | 传感器编码 | `11` | `0x11→3311`，`0x4348C1–0x4348D2`。本机应显示**3311**，不能由X23 Pro型号推断为3395 |
| 10–31 | 其他/保留 | 全0 | 不解释，也不向设备回写 |

已观察到的真实状态为：**在线，电量20%，未充电，当前第4档，1000Hz，灯效关闭，3311传感器**。DPI具体数值、完整按键映射、固件版本不能从本条报告取得。传感器型号数值3311有明确证据，但制造商前缀没有证据，应只显示3311。

输入报告没有在上述官方处理代码中出现额外校验，界面仍应检查长度、ID和字段范围。时间过期与设备拔出分别处理，超时不等同于鼠标已关机。

## Feature 配置协议与确认边界

原程序在独立 Feature collection 上使用 Report ID `6` 和32字节报文，个别路径调用33字节。包中存在递增序号和模256加法校验，发送后等待60ms再以 GetFeature 获取响应，有最多数次重试。需要以每条命令的反汇编为准，不能从报告ID猜测包格式。

最小的独立配置命令为**回报率**。它的 payload 不含其他设置，不需要用默认配置覆盖设备当前DPI/按键：

| 偏移 | 值 |
| --- | --- |
| 0 | `06` Report ID |
| 1 | `04` 回报率命令 |
| 2 | sequence，官方初始化1，此后每次命令递增并按字节溢出 |
| 3 | `01` |
| 4 | checksum，先置0，然后计算全部32字节的和 `&0xFF`（包括Report ID） |
| 5 | `08/04/02/01`，分别为125/250/500/1000Hz |
| 6–31 | `00` |

sequence初始值证据为 `0x40A51C`；组包和发送证据为 `0x437A2D–0x437AB9`。sequence=1、1000Hz的完整逻辑报文是：

```text
06 04 01 01 0D 01 00 00 00 00 00 00 00 00 00 00
00 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00
```

发送后，原程序等待60ms，将32字节缓冲区清零并将首字节置6，再调用 `HidD_GetFeature(..., 32)`。它只检查响应byte1非零，**没有静态证据表明ACK必须回显cmd/seq，也没有校验响应checksum**。ACK=0时再等150ms，最多重新尝试数次（`0x437ABB–0x437B30`），每次重新取递增sequence。独立实现应该检查native API返回值、串行化单个设备操作，并只在之后新到达的被动 Input04[3] 显示目标回报率时报告“设备已确认”。单纯native调用成功或ACK非零均不足以声称生效。

### 当前原生传输

纯构建器返回含 Report ID 的逻辑包：普通配置为32字节，灯光为33字节。`HidController.SendAndAcknowledgeAsync` 将逻辑包复制到匹配能力的136字节 Feature 传输缓冲区，再调用 `HidD_SetFeature`；等待协议所需间隔后，以32字节缓冲区调用 `HidD_GetFeature` 读取 ACK。构建器长度与传输缓冲区长度是两个不同约束。

控制器检查原生 API 返回值、ACK Report ID 与 byte1 非零；不虚构命令或序号回显。全部设置与宏上传共用同一写入锁。发送前要求唯一匹配连接、最近12秒内在线报告和3311传感器。回报率可通过发起命令后收到的新 Input04 确认；多数其他参数没有完整读回，`ApplyResult.Accepted` 与 `Verified` 分别表达命令接收和可读回验证。

DPI设置已经发现 command `2`、selector `0x02` 与 `0x12` 两个包。两包byte5为当前zero-based档位，byte6为启用掩码，bytes7–22分别为8个little-endian uint16 X/Y值；原程序实际上填入6档，未用槽来自清零缓冲区。组包证据在 `0x4373CE–0x437748`。这是一整张档位表的覆盖，不是单个数值更新。

传感器3311的转换已从静态表确认：显示DPI为 `(UI index+1)*100`，wire值等于zero-based UI index，即100→0、800→7、1600→15；范围100–12000。证据为 `0x408AB9–0x408CAB` 和 `0x434DAB`；表保存为 `official/dpi-3311-table.json`。不要使用其它传感器的26000上限。

**完整DPI配置读回命令未找到。** `GetFeature(5, 32)` 在 `0x439B90` 附近读取 `05 31 30 31 30`（文本1010）开头的状态/版本式响应，不是DPI表。当前程序将用户本机方案中的六档 X/Y 与启用掩码作为完整目标表发送，不声称从鼠标读回或保留未知数值。状态报告只能确认当前档位。

官方默认 `.psf` 是通用模板，包含6档启用掩码 `3F`、当前索引 `02`、DPI raw `08/0E/16/1E/30/32`、默认500Hz，不能保证对应当前实机3311或当前设备配置。原程序还会依据传感器替换默认表；模板使用 `XYSettingNValue`，官方EXE序列化的是 `XYSettingNValueX/Y`。模板里出现的灯效/高回报率/宏条目不等于设备有相应能力。

按键写入为 Report6 command1，代码 `0x436D19–0x436DD8` 从内部映射复制动作三字节，实际发送32字节。当前 `NativeExtendedProtocol.BuildButtons` 校验全部六键，始终保留至少一个左键；动作表、侧键顺序与保留字段见 [BUTTONS-PROTOCOL.md](official/BUTTONS-PROTOCOL.md)。宏使用单独的完整库部署流程，见 [MACRO-PROTOCOL.md](official/MACRO-PROTOCOL.md)。

完整静态报告及逐项地址见 [HID-STATIC.md](official/HID-STATIC.md)。灯光、去抖与休眠见 [SETTINGS-STATIC.md](official/SETTINGS-STATIC.md)；传感器开关与应用触发见 [ADVANCED-GATING.md](official/ADVANCED-GATING.md)。固件、配对和恢复模式不属于当前设置协议支持范围。
