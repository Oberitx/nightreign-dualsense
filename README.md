# 黑夜君临 DualSense

## 快速开始（免安装便携版）

**仅限明确获准、离线且未启用 EAC 的环境。** 伴侣从外部只读采样，不注入 DLL，不改游戏内存。只读仍有风险，请自行确认授权。仅支持 Windows x64 原版 1.3.3.0。

1. 从 [GitHub Releases](https://github.com/Oberitx/nightreign-dualsense/releases) 下载 v0.2.1 的 win-x64 便携包，完整解压。无需安装 .NET SDK。
2. 连接 DualSense，先打开 [DSZ 0.4.28](https://github.com/MaximumFreak/dsz/releases/tag/v0.4.28)，启用 UDP 6969。旧版 DualSenseX 1.4.9 无法查询设备身份，推荐使用 DSZ。
3. 双击 `启动-Start.cmd` 或 `NightreignDualSense.exe`。向导会查找游戏并校验文件，等待你自行启动游戏。多台手柄时按提示选序号。松开扳机，切回游戏。退出优先按 Ctrl+C，强制结束进程无法保证卸力。

找不到文件时可拖入对应程序，选填的路径只保存在 `%LOCALAPPDATA%\NightreignDualSense\nightreign-dualsense.json`。版本或指纹不符会停止连接。请勿分享个人配置。

原版 1.3.3.0 支持 40 类基础武器、特大武器震动扳机、P2 蓄力法术与 L2 战技。近战跟随 b12 挥砍发力帧，支持双持多段 L1。全部 10 位渡夜者分别适配 △+L2 技艺与 △+R2 绝招。挥空也会触发，尚未识别真实命中顿帧。蓝牙与 USB 的逐档对比、冷却拒发及部分特殊绝招仍待补测。

## v0.2.1 更新

在原版 40 类之外，另识别 7 个扩展 `WEP_TYPE`，分别为 88（handToHand）、89（perfumeBottle）、90（thrustingShield）、92（backhandBlade）、93（lightGreatsword）、94（greatKatana）和 95（beastClaw）。[各档位与验证范围](docs/vanilla.md#扩展武器分类)

- 调香瓶（89）目前只提供分类和扳机阻力。实测攻击信号是 `b46`，本版暂未接入对应的攻击脉冲。
- 突刺盾（90）暂用 `Medium` 档保留主手攻击手感，副手 L1 格挡待采集。91、96 仍缺实测依据，保持未映射。
- 伴侣不调用 `GetHeroId` 或 `ParamFile` 的删除析构函数。仅在运行时允许前者的函数体（Anchor 130）和后者的槽位（`FileType+8`）在限定条件下有差异。磁盘校验、核心锚点、对象和参数表一致性检查仍严格执行。
- `ReadExternal` 以最多 64 KiB 分块读取大型参数表，进程权限仍为只读（`0x1010`）。`ParamIndex` 读取失败时会区分索引顺序表、行描述符和单条索引复核，诊断不输出内存地址。
- `companion` 现在转发输出子进程的两行摘要。启动时显示后端信息，结束时的 `Output: ... rumble=<N>.` 显示震动脉冲计数。若 120 Hz 预检仅因采样数略低于门槛而失败，建议以 60 Hz 重测。

本项目开放伴侣源码与合成测试。便携包自带 .NET 运行时，不含游戏、第三方手柄后端或个人记录。

> **非官方粉丝项目，与 FromSoftware、Bandai Namco、Sony Interactive Entertainment 无关。仅限明确获准、离线且未启用 EAC 的环境。** 对游戏仅从外部使用 `ReadProcessMemory` 只读采样，不注入 DLL，不修改游戏内存。只读访问也不保证符合游戏条款或免受处罚。请自行确认授权并承担使用风险。

仅支持 Windows x64 原版 NIGHTREIGN 1.3.3.0。[装备对照和验证边界](docs/vanilla.md)

## 实机验证范围

原版 1.3.3.0 圆桌训练场已验证以下反馈。

- 特大档（Colossal）的 `Vibration(6,5,60)` 和增强震感。
- 通用蓄力法术和祷告的三档持续震动、扣蓝释放。蓄力时一般无法翻滚。百智权杖（11110000）属于锤类（21），不能施法。
- L2 直放战技、架势及派生、盾弹反挥出。近战反馈对齐 b12（0x1000）挥砍发力帧，挥空也会触发。
- L1 同类双持共同攻击、不同武器的副手轻击，以及左右手在多个时机先后出招时的异步反馈。

**待补采**　包括特大档在内的全部档位仍需分别对比蓝牙 PCM 和 USB 双马达的实际听感与手感。空蓝（`insufficientFp`）、无战技盾透传、红法术自损及真实战斗掉血与耗体仍需补采。

渡夜者技艺（△+L2）和绝招（△+R2）已按两轮实采适配全部 10 名渡夜者。仍需补测关闭无限技艺后的 b16 冷却拒发、绝招槽自然升至 100% 的瞬间，以及送葬者的免费绝招和强化恍惚。HID △ 只预选扳机，未就绪时卸力，增力仍需松指。游戏请求位 16/17 负责识别动作，技艺由扣层或对应动作确认，绝招由 ActionFlag +0x58 的 b59 上升沿确认。键鼠直绑也可触发震感。

尚未支持基于 `CSChrHitStopModule` 的真命中顿帧反馈。

## 从源码构建

安装 .NET SDK 8.0.425（win-x64）。离线测试无需手柄。实机伴侣请安装 [DSZ 0.4.28](https://github.com/MaximumFreak/dsz/releases/tag/v0.4.28)，连接 DualSense，在后端设置中启用 UDP 并确认监听 `127.0.0.1:6969`。仅做旧版台架测试也可安装 [免费 DualSenseX 1.4.9](https://github.com/Paliverse/DualSenseX)，开启同一 UDP 端口。一次只运行一个后端。

自定义安装位置时，实时命令用 `--exe` 指定游戏 EXE 绝对路径，DSZ 后端命令用 `--dsz-path` 指定 dsz.exe 绝对路径。详见下方端口说明。

在项目根目录执行命令。离线验证只需构建、测试、模拟或夹具。连接游戏或设备的命令仅供后续人工验收，限明确获准的离线环境。遇到保护、权限不明或联网场景时停止，不绕过保护。

## 构建和验证

使用 x64 .NET SDK 8.0.425。第一次构建会从 NuGet 还原测试依赖。

~~~powershell
dotnet build NightreignDualSense.sln
dotnet test NightreignDualSense.sln
dotnet run --project src/NightreignDualSense --no-build -- verify-mock
dotnet run --project src/NightreignDualSense --no-build -- verify-companion-mock
~~~

`verify-mock` 使用进程自身独占的临时回环 UDP 端口。它强杀 DSZ 和旧版后端的样本生产进程，由独立输出进程卸力，还检查心跳停止、静默接收器、状态异常、监听身份变化和设备断连。时间从强杀调用前或最后一条有效心跳量到 mock UDP 收包。`0` 表示命令通过，`2` 表示无法完成该命令或需要检查参数。

`probe` 默认检查 `127.0.0.1:6969`。匹配 DSZ 时只发一次无动作状态请求，匹配免费 DualSenseX 时只检查 Windows 端口归属。关闭、未知、多条候选监听记录或无法验证的端点保持静默。`status=Replied` 表示 DSZ 服务回了状态，实体响应需另行验收。状态输出包含索引、连接方式和数值诊断，省去控制器地址与原始回包。

### Release 打包

~~~powershell
dotnet publish src/NightreignDualSense -c Release -r win-x64 --self-contained false
~~~

部署整个发布目录，目标电脑需安装 .NET 8 x64 运行时。

### 可选的私有回放

公开仓库不含私人日志。默认测试运行合成用例，跳过四项依赖私有日志的回放。仅在本地具备匹配日志时运行以下命令。不要强制添加日志。

~~~powershell
$env:NIGHTREIGN_REPLAY_CAPTURES = '1'
try { dotnet test NightreignDualSense.sln } finally { Remove-Item Env:NIGHTREIGN_REPLAY_CAPTURES }
~~~

## P1 圆桌训练记录

### 五秒预检

在允许的原版离线圆桌训练环境中可做以下基础采集检查。武器分类另用下方五秒扩展预检。

~~~powershell
dotnet build NightreignDualSense.sln
$log = Join-Path $env:TEMP ('nightreign-preflight-' + [guid]::NewGuid() + '.jsonl')
dotnet run --project src/NightreignDualSense --no-build -- telemetry-log --seconds 5 | Out-File -Encoding utf8 -NoClobber $log
$log
$LASTEXITCODE
~~~

正常完成时退出码为 `0`，JSONL 有 `start`、至少一条 `sample`，以及 `validSamples` 大于零的 `end`。`start.mappedModuleSize` 是 Toolhelp 报告的长度，`start.image.imageSize` 是磁盘 PE 的声明值。`mappedHeaderBase` 说明内存头保留了首选基址（`diskPreferred`）还是记录了已核对的模块基址（`moduleBase`）。

若退出 `2`，在本地检查诊断并仅分享脱敏摘要。映像门禁在启动时失败会写入一条 `diagnostic`，它的 `details` 可定位头部读取、格式、具体字段、代码锚点或 vtable 槽。采样中映像失效时保留带详情的 `discontinuity` 和 `end`。

### 正式录像

五秒预检通过后开始录像，然后执行以下命令。日志采用 UTF-8 JSONL，每行一条记录。示例采集 90 秒，Ctrl+C 可提前结束。再次录制时换一个文件名。

~~~powershell
dotnet build NightreignDualSense.sln
$log = Join-Path $env:TEMP ('nightreign-equipment-' + [guid]::NewGuid() + '.jsonl')
dotnet run --project src/NightreignDualSense --no-build -- telemetry-log --seconds 90 | Out-File -Encoding utf8 -NoClobber $log
$log
~~~

默认目标 60 Hz。`--rate-hz` 接受 5–120，`--seconds` 接受 1–1800，省略时采集 120 秒。默认匹配系统 Program Files (x86) 下 Steam 默认库的 `nightreign.exe`。其他游戏库可用 `--exe` 指定同一指纹的本机 EXE 绝对路径，多进程时可用 `--pid` 指定仍须匹配路径和指纹的 PID。找不到可信进程或 PE、指纹、映像检查失败时，命令退出并提供 JSON 诊断。

用 `start.startedUtc` 与录像时间轴对齐，`elapsedUs` 是从该时刻起的单调微秒数，`seq` 按记录递增。可在录像开头保留一次明显的体力消耗作为对照。断链、对象变更和读取冲突产生 `discontinuity`，恢复后的第一份有效样本重新建立基线。兼容字段 `launcher` 固定为空。

HP、FP、耐力、当前右手/左手的武器 ID 和持握均为 `staticCandidate`，已有原版圆桌单次录像对照。`equipment.mainHandId` 对应右手，`offHandId` 对应左手，`stance` 可为 `oneHanded`、`twoHandedMain` 或 `twoHandedOff`。各字段的 `*Status` 标明 `present`、`empty` 或 `unknown`。手的 `selectedSlot` 是从 0 开始的槽序号。武器 ID 为 `null` 时，请用对应状态区分已读到的空槽和读不到的值。原始日志的具名弓、盾、翻滚、喝血字段仍为 `unknown`，原始请求掩码单独记录。

圆桌录像保留快捷栏和武器名称。先逐一切换右手槽，再逐一切换左手槽，每次切换后停两秒，另一手保持原位。条件允许时覆盖同一手的三个槽，并录下卸掉武器再装备的过程。随后保持两手所选槽固定，依次录下单手、右手双手持握、恢复单手、左手双手持握、恢复单手。成对武器可单独录一段，以便区分持握变化和武器自身的动作表现。对照 `changes` 时以同一 `epoch` 内的样本为准，并保留 `discontinuity` 供定位。

以下示例仅用合成数据。夹具覆盖左右手切换、持握、空槽、未知字段、动作状态、断链和更换玩家。

~~~powershell
$log = Join-Path $env:TEMP ('nightreign-fixture-' + [guid]::NewGuid() + '.jsonl')
dotnet run --project src/NightreignDualSense --no-build -- telemetry-log --fixture --samples 12 --weapon-classes --action-candidates --diagnose-file-type | Out-File -Encoding utf8 -NoClobber $log
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log
dotnet run --project src/NightreignDualSense --no-build -- preflight --offline $log
# 预期 STOP，退出码 3。夹具不能放行原版采集。
~~~

## 武器类别与动作录像

需要定位分类映像失配时，在实时或夹具命令的 `--weapon-classes` 后加 `--diagnose-file-type`。仅 FileType 槽失败时追加 slotObservation，缺失时原因仍未知。保留原有校验和失败降级。

普通 `telemetry-log` 可独立加 `--weapon-classes` 或 `--action-candidates`。前者读取游戏当前加载的武器参数，后者记录请求、动作标志、Throw、血瓶余量、两手装填位和脚本的动画结束掩码。两种扩展也支持 `--fixture` 和 `--check-image`。菜单校准使用其原有独立命令。

- `actionCandidates.flask` 的 `goodsId` 是已核对的血瓶行，`remaining` 取自血瓶专用槽当前指向的库存条目。可信条目可以给出 `0`，缺槽、其他行或读到变化时 `remaining` 为 `null`。HUD 可以辅助辨认消耗、自动补充和空瓶。
- `actionCandidates.boltLoading.mainHand` 对应右手，`offHand` 对应左手。`loaded` 读取该手当前装备槽的原始装填位。录制时按画面上的弩类装备解释这个值。剩余弩矢和命中仍需画面对齐。
- actionCandidates.animationEnd.mask220Hex 仅记录候选位组，具体动画名、命中、格挡、处决和喝瓶结果待原版画面对齐。

### 五秒扩展预检

项目根目录先执行 `dotnet build`。进入原版离线圆桌，主手和副手各实装一件可辨认的武器和盾。无需录屏，运行下面一条命令后切回游戏，静止、切换一次持握、再静止。

~~~powershell
dotnet run --project src/NightreignDualSense --no-build -- preflight --live
~~~

默认 120 Hz，固定五秒，自动开启武器分类、动作和 FileType 诊断。其他库或多进程可附加原有 `--exe`、`--pid`。命令打印临时目录下本次独有的 JSONL 路径，同名前缀另有 `.report.txt` 和 `.stderr.txt`。原始 JSONL 和诊断文件留在本机，仅分享脱敏摘要。不要附内存、绝对地址或原始字节。

- 只有首行 `PASS classification-dependent capture` 才考虑依赖分类的长录。报告中的 `telemetryExit` 是采集子进程的真实退出码，须为 0。`Process=PASS` 还要求起止、序号、会话、计数一致，正常到时且无断点。外层命令通过返回 0，判定停止返回 3，参数或执行错误返回 2。
- `Timing` 跳过开头两个间隔及前两个样本的处理时间。120 Hz 要求有效样本至少 552，间隔 P95 / P99 / 最大值 ≤ 12.5 / 16.7 / 33.4 ms，处理 P95 ≤ 4.2 ms。仅节拍不合格时可加 `--rate-hz 60` 重测，对应至少 276 条、25 / 33.4 / 66.7 ms 和 8.4 ms。报告时间单位为微秒。
- 两手分类分别以全部有效样本为分母，present 均须 ≥ 95%。`equipment=present` 且 `class=unknown` 表示装备可读但分类不可用，真实空槽另计。时序通过而分类失败时停止依赖分类的长录，保留报告，无需降频。七项动作按各自 staticCandidate 覆盖率 ≥ 95% 选择，未通过的项目不能用于该段对齐。
- 历史文件用同一命令将 `--live` 换为 `--offline 文件路径.jsonl`。只读分析整个文件，未记录真实进程退出码时显示 `exit=Unknown` 并停止放行。旧日志缺 `slotObservation` 时不能推断具体越界类型。

### 一次连续录制

先按下表备好装备和消耗品。开始录像后在同一个 PowerShell 会话执行命令，回到游戏并保持录像覆盖快捷栏、瓶数、HP／FP／耐力、武器名和游戏音效。录像用按键画面或口述标出按下、松开和失败点。时间从 JSONL 的 `start.startedUtc` 起算。表内时间供排练，无法复现的动作口述后直接进入下一项。完成后保留末尾 HUD 并用 Ctrl+C 结束采集，再停止录像。

~~~powershell
$nrRate = 120 # 按通过的预检档位填写
$nrIdentity = @() # 与预检使用相同的 --exe 和 --pid（如有）
$nrFlags = @('--weapon-classes', '--action-candidates')
New-Item -ItemType Directory -Force -Path .\captures | Out-Null
$nrSeconds = 180
$nrTrace = Join-Path .\captures ("weapon-action-$nrRate-" + [guid]::NewGuid().ToString('N') + '.jsonl')
dotnet run --project src/NightreignDualSense --no-build -- telemetry-log @nrFlags @nrIdentity --rate-hz $nrRate --seconds $nrSeconds |
    Out-File -Encoding utf8 -NoClobber -LiteralPath $nrTrace
$nrExit = $LASTEXITCODE
Write-Output $nrTrace
Write-Output "Exit $nrExit"
~~~

- 预备轻弓、长弓、大弓、弩、法杖、圣印记、小／中／大盾，以及一把适合处决的近战武器。备两个媒介各自可瞬发和可蓄力的法术、可消耗的血瓶及需要的物资。若场景允许，预放同一把武器的 +0、+1、+2 版本或在升级台前备齐锻造石。录制时以画面稀有度／强化级别为准。
- 静止靶可录命中、射击与施法反馈。需要受击、格挡、防反、弹反和喝瓶打断时，唤醒训练建筑旁倒地的士兵。正面处决等敌人出现可处决硬直，背刺需要目标允许背后处决。仅可见双人动作或对应反馈的片段标为成功。木桩的空挥保留为负样本。 [官方训练说明](https://en.bandainamcoent.eu/elden-ring/news/elden-ring-nightreign-the-official-starter-guide) · [圆桌实战练习说明](https://en.bandainamcoent.eu/elden-ring/news/beginner-tips-elden-ring-nightreign) · [训练场处决用例](https://nightreign-calculator.netlify.app/)
- 原版弓通常无限弹药。现场只能打出普通射击时，把空箭标为当前场景不可复现。弩射后未装填与真的无弩矢分别标注。若训练场没有强化入口或同武器 +1/+2，标明缺项。要把升级纳入这一次录像，可在事先备好武器与锻造石的出击场景用同一节拍和预检。血瓶自动恢复或无限消耗的场景也可能无法录到空瓶，FP 自动恢复时以 HUD 是否确实不足为准。 [官方强化说明](https://en.bandainamcoent.eu/elden-ring/news/elden-ring-nightreign-gameplay-guide)

| 录制秒数 | 动作和对照 |
| --- | --- |
| 0–12 | 切回游戏、显示装备和 HUD，静止两秒后做一次明显消耗耐力的翻滚作时间标记。再静止两秒。 |
| 12–38 | 依次显示同武器 +0、+1、+2，保持另一手不动。换轻弓、长弓、大弓，并切换小／中／大盾，各保留清楚名称、手位和停顿。 |
| 38–65 | 用可单手开弓的组合录单手、双手切换。每种状态做按住约两秒后射出，以及按住后取消各一次。能制造空箭时再录一次，清楚显示失败反馈。 |
| 65–82 | 显示弩在哪只手。对准靶录射出、未装填再按、装填完成后再射，保留装填动作、箭矢和音效。确认 HUD 显示无弩矢时追加空发。 |
| 82–114 | 法杖和圣印记各录瞬发、按住再释放与 FP 不足各一轮。先拍充足 FP 的成功样本，再耗至不足。 |
| 114–138 | 先拍瓶数和士兵造成的掉血。分别录成功喝瓶和起手后受击，保留前后瓶数、回血画面和音效。HUD 确实为零时录一次按键与空瓶反馈。若场景自动补瓶，拍一次补充并标明空瓶缺项。 |
| 138–157 | 先录单纯举盾，再挡住士兵一次攻击并接防反。将格挡声、耗耐和反击画面保留在同一段。 |
| 157–178 | 空弹一次，再对士兵弹反成功，等其可处决后录正面处决。复位敌人后贴背录背刺。没出现可处决状态或双人动画时口头标明缺项。 |
| 178–180 | 松开按键并停手，保留最后一个 HUD 状态与采集尾部。 |

同一段内相似的尝试尽量间隔两秒，以便辨认。录像、日志、预检和错误输出仅在本地对齐。

## P2 伴侣与离线回放

百智权杖（11110000）在原版是锤（wepType=21），不是法杖，不能施法。蓄力期间一般无法翻滚，bit 19 仅作防御性取消。

实时伴侣核对进程和磁盘、Core 及 Menu 的映像证据，稳定读取 Menu 单例并确认游戏窗口前台。仅 `byte42=1` 且 `flags48=0` 判为可操作；任意非零标志、失焦、未知或读取异常都会卸力。Pause 锚点不作为伴侣前提。原版门禁语义仍待核实。

伴侣按 NightreignBuild.CompanionTrace 核对 Core 和 Menu，并独立检查武器参数。分类失败时禁用相应装备阻力。详见[原版装备核对](docs/vanilla.md)。

P2 通过触媒、按键组合、动作族与扣蓝识别施法。确认长按 220 ms 后分三档续震，扣蓝当帧清队列并发释放脉冲。L2 支持直放战技、架势维持、R1/R2 派生和盾弹反挥出。派生期间屏蔽普通攻击提示。普通近战轻击和重击（含蓄力 R2）在挥砍发力帧提示。详见[圆桌 P2 回放](docs/vanilla.md#圆桌-p2-回放)。空蓝、无战技盾、百智权杖 L2、蓄力受击取消、红法术及战斗掉血、耗体、HitStop 仍需补采。

同手参数行与持握通过检查后，按 `wepType` 自动匹配极轻、轻、中、重、特大五档近战武器，轻弓、普通弓、大弓，弩和弩炮，辉石法杖、圣印记，以及小、中、大盾。徒手、火把、弹药和未知类别保持 Normal。特殊动作模组可在 `Loadout.SpecialWeaponOverrides` 按基础行覆盖，当前为空。各子类验证范围见装备对照。匕首、刺剑、拳套和钩爪使用分段扳机 Weapon(2, 5, 2)。特大剑和特大武器使用 Vibration(6, 5, 60)，从第 6 区开始以振幅 5、60 Hz 震动。特大轻击和重击的蓝牙 PCM、USB 双马达脉冲分别持续 96 和 128 ms。具体扳机效果与动作证据见[大类配置](docs/vanilla.md#大类配置)。

近战轻击、重击各有五档出招震感，按大类平均冲击力调节蓝牙 PCM 和 USB 双马达脉冲。徒手和火把用极轻档，软鞭待机阻力低但出招用重档。正耐力下按下普通 R1、R2 或近战 L1 后，等待 ActionFlag +0x58 的 b12（0x1000）上升沿发震。同一 selector 的多段挥砍按各自冷却分别反馈。单手持握（OneHanded）时，副手 L1 按副手档位轻击，同类武器双持共同攻击复用同档重击（火把、徒手除外）。挥空也会触发，真命中仍需野外战斗补采 HitStop。

### 首次实机体验

第一阶段在游戏停止时做零发力自检。设备与 DSZ 0.4.28 已连接且 UDP 监听已开启后，先执行：

```powershell
dotnet build NightreignDualSense.sln
dotnet run --project src/NightreignDualSense --no-build -- probe
```

用 `probe` 显示的目标 DSZ 设备索引设置 `$deviceIndex`。下面以索引 `0` 为例。运行自检后先松开两边，再分别按下并松开 L2 和 R2，最后保持双侧松开直到自检结束。

```powershell
$deviceIndex = 0
dotnet run --project src/NightreignDualSense --no-build -- input-check --backend dsz --device-index $deviceIndex --seconds 20
$LASTEXITCODE
```

观察 `pairing=Matched`、左右轴各自显示松开时 `Released`、超过 12 时 `Pressed`，以及最终双侧再次显示 `Released`。报告值为 0–255，12 和 13 分别是松开与按下的边界。Ctrl+C 可提前结束。退出 `0` 表示已观测到配对的报告且结束时读数有效。手动各按松一次仍是实机验收的一部分。退出 `2` 时查看 `reason`。`AccessDenied` 表示程序打不开实体 HID，`NoPhysicalDevice` 或 `MultiplePhysicalDevices` 表示无法唯一确定实体设备，`IdentityMismatch` 表示选定的物理控制器和后端地址未对上。所有未知状态都显示 `L2=null R2=null`。`probe` 和 `input-check` 只读取状态和输入。

第二阶段仅在输入自检和原版门禁验证通过后进行。进入原版离线圆桌训练，关掉菜单，松开双侧扳机。沿用同一索引启动伴侣，再切回游戏。

```powershell
dotnet run --project src/NightreignDualSense --no-build -- companion --backend dsz --seconds 120 --device-index $deviceIndex
$LASTEXITCODE
```

命令使用 `127.0.0.1:6969`。若不是默认安装位置，附加 `--exe '本机可信 nightreign.exe 的绝对路径'`。多个匹配进程时再附加 `--pid 实际PID`。游戏前台且门禁有效时预期先 `Baseline` 再 `Active`。在圆桌观察双侧按松、打开与关闭游戏内菜单、详情、淡出和 Alt+Tab 失焦。重新聚焦后应先建立基线，按住扳机时不应增加强度或切换到更强的效果。输入 Unknown 时两侧重新积累松开证据，初次升级至少要 30 ms 的新鲜松开样本。输出覆盖期间可观察到正常卸力及同形状减力。

按 Ctrl+C 结束并等待终止清理。退出 `2` 表示未获得活动样本、校验终止或后端输出结束异常。Esc 暂停弹窗、死亡、加载、退出圆桌和其他场景的门禁语义还待现场验证。离开训练场景前先结束伴侣。记录输入、手感、档案交还和设备断连表现。

免费 DualSenseX 1.4.9 缺少可核对的目标身份，扳机输入为 Unknown。XInput 槽位不参与配对。

### 圆桌菜单校准记录

构建后进入原版离线圆桌训练。以下只读采集用于校准，保留已有文件。

~~~powershell
dotnet build NightreignDualSense.sln
$log = Join-Path $env:TEMP ('nightreign-menu-' + [guid]::NewGuid() + '.jsonl')
dotnet run --project src/NightreignDualSense --no-build -- telemetry-log --calibrate-menu --seconds 30 --rate-hz 20 | Out-File -Encoding utf8 -NoClobber $log
$log
$LASTEXITCODE
~~~

| 采集时间约 | 画面与操作 |
| --- | --- |
| 0–4 秒 | 切回游戏，确认录到圆桌和当前窗口 |
| 4–8 秒 | 普通闲置，关闭游戏内菜单 |
| 8–12 秒 | 打开一个常用游戏内菜单，保持同一页 |
| 12–16 秒 | 关闭菜单，保持闲置 |
| 16–20 秒 | 若已知当前模式支持独立暂停，进入并退出暂停。否则保持闲置，备注本段未暂停 |
| 20–24 秒 | 切到其他窗口，保持几秒 |
| 24–30 秒 | 回到圆桌，关闭菜单，保持闲置 |

录下首次打开、关闭和失焦返回的时点。用 `start.startedUtc` 加上样本的 `elapsedUs` 微秒，与录像开始时间或画面时钟对齐。每条样本有会话、PID、单调时间、`focus` 和四个原始候选 `pause.byte08`、`pause.byte09`、`menu.byte42`、`menu.flags48`。

校准独立核对 Pause 和 Menu。某组映像校验失败时，该对象的候选值为 `null`，`issue` 为 `mappedAnchorMismatch`，`failures` 列出该组的全部失败。启动即发现的单组失败也会出现在 `start` 的对应对象中。另一组仍可随 `focus` 和时间一起采样。映像通过后的缺根或短读会给出 `rootUnavailable`、`memoryReadFailed` 等对象级 `issue`。

要确认 Pause 报错时 Menu 仍有读数，查看同一条 `kind=sample` 中的 `pause.issue=mappedAnchorMismatch`、`menu.issue=none` 和 `menu.byte42`、`menu.flags48`，再核对末行 `menuSamples` 大于 `0`。Core 门禁失败或同一次两组映像都失败时退出 `2`。启动时看 `diagnostic`，采样中看终止的 `discontinuity`，双组失败分别列在 `details.pauseFailures` 和 `details.menuFailures`。到期时两对象都没有稳定候选也退出 `2`，末行为 `reason=noCandidateSamples`。至少一组产出稳定候选且采集健康到期时退出 `0`。

伴侣要求 Core 和 Menu 映像校验通过。仅 Pause 映射失配仍可通过伴侣门禁。

菜单与前台切换用上述校准核对。L2/R2 配对和按松请单独用 input-check 验证。

### 隔离回放

先执行前文的合成夹具命令生成 $log。默认门禁未知。--assume-roundtable 和 --mock-released 仅模拟可操作状态和松开输入，回放在内存中生成模拟包。实机拒绝这些选项。

~~~powershell
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log --assume-roundtable --mock-released --backend dsz --mock-route bt
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log --assume-roundtable --mock-released --backend dsz --mock-route usb
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log --assume-roundtable --mock-released --backend dsz --mock-route bt-inactive
dotnet run --project src/NightreignDualSense --no-build -- companion --replay $log --assume-roundtable --mock-released --backend legacy
~~~

汇总的 `availableCues` 是按录制内容可配对的候选，`eligibleCues` 是通过所选回放门禁的候选。`output` 报告模拟包和释放计数。缺少同手可信参数时，回放也不会按装备 ID 补发阻力。12 月 12 日原版录像已覆盖黑弓、士兵弩、法杖、圣印记、喝瓶、小盾格挡和防御反击，详见[原版回放与手测边界](docs/vanilla.md)。按住扳机时不加力。三类弓在松手时预装原生 Bow，已对齐的射出动作触发约 85 ms 卸力，松开防抖后恢复。实际手感待测。

## 人工手感验收

先单独运行对应后端，打开该应用的 UDP 服务，再运行 `probe`。启动前及切换模式时松开双侧扳机，台架输入由脚本模拟。确认后运行适合当前后端的一条命令。按 Ctrl+C 可提前结束，输出进程会走终止清理。

~~~powershell
# DSZ 0.4.28，蓝牙或 USB，各跑一次
dotnet run --project src/NightreignDualSense --no-build -- bench --backend dsz --confirm-released

# 免费 DualSenseX 1.4.9
dotnet run --project src/NightreignDualSense --no-build -- bench --backend legacy --confirm-released

# 单独演示两段持续 1500 ms 的低力度扳机手感
dotnet run --project src/NightreignDualSense --no-build -- bench --backend dsz --confirm-released --hold-ms 1500
~~~

- 两套后端依次试双侧 Normal、左侧 Resistance 和右侧 Bow。Resistance 与 Bow 强度为 2，默认单段 220 ms。`--hold-ms` 接受 100–3000，只调整这两段，保持原来的心跳、脉冲时长和卸力。
- DSZ 再试短高频弹反、长低频重击、单侧弓弦释放和两拍心跳。启用且状态确认蓝牙 PCM 时发送 type 100。USB 或 PCM 未确认时发送 type 101，依靠双马达强度和时长区分。启动提示显示当时的路由，退出报告给出两种脉冲的实发计数。
- `cleanup=Sent` 表示本机 UDP 发送成功。DSZ 终止用 type 7 交还给用户或游戏档案，应以当前档案的扳机手感为准。免费版终止会发双侧 Normal，UDP 无法恢复它原来的自定义扳机。游戏原本的震动继续由现有输入链处理。

## 端口、程序路径和设备索引

- `--port 6970` 可指定后端已配置的 UDP 端口。`--legacy-port-file` 读取 `%SystemDrive%\Temp\DualSenseX\DualSenseX_PortNumber.txt`，与 `--port` 二选一。目的地址始终为 `127.0.0.1`。
- DSZ 默认信任 `%ProgramFiles%\DSZ\dsz.exe`。免费版默认从 `%SystemDrive%\Temp\DualSenseX\DualSenseXLocation.txt` 取安装目录或 EXE 路径。`--dsz-path` 和 `--legacy-path` 可指定本机固定磁盘上已确认的 EXE 绝对路径，版本校验仍生效。Steam DSX 不在支持范围。自定义 DSZ 位置时，`probe` 仅传入 `--dsz-path "已确认的 dsz.exe 绝对路径"`，不接受 `--backend`。`bench`、`input-check` 和 `companion` 命令中均传入 `--backend dsz --dsz-path "已确认的 dsz.exe 绝对路径"`，使用同一文件。`--legacy-path` 仅用于 `probe` 和 `bench`。
- DSZ 枚举多只设备时，先通过 `probe` 查看索引，再显式指定 `--device-index`。选中的设备必须可验证且声明支持自适应扳机。换服务、设备断开或所选索引换了设备后，重新运行台架。

~~~powershell
dotnet run --project src/NightreignDualSense --no-build -- probe --port 6970 --device-index 0
dotnet run --project src/NightreignDualSense --no-build -- bench --backend dsz --confirm-released --port 6970 --device-index 0
dotnet run --project src/NightreignDualSense --no-build -- bench --backend legacy --confirm-released --legacy-port-file --legacy-path "$env:ProgramFiles\DualSenseX\DualSenseX.exe"
~~~

输出进程和样本进程用当前用户的本机命名管道连接。台架在最后一条有效心跳后约 250 ms 结束租约。伴侣活动租约为 135 ms，为设备确认和清理留余量。输出端只对仍匹配的监听与设备清理。DSZ 已经接收的脉冲按时长结束。系统调度、UDP 丢包、后端失联或设备不可用都会影响实际卸力。

协议和平台依据见 [DSZ 当前支持版本的 UDP 实现](https://github.com/MaximumFreak/dsz/blob/6d60e23d0bdeaa38808ff74e4648463f4d6e3f64/crates/dsz/src/udp.rs)、[DualSenseX 1.4.9 示例](https://github.com/Paliverse/DualSenseX/blob/1.4.9/UDPExample.zip) 与 [Windows IPv4 UDP 归属表](https://learn.microsoft.com/en-us/windows/win32/api/iphlpapi/nf-iphlpapi-getextendedudptable)。

## 来源与许可

本项目采用 [MIT 许可](LICENSE)。感谢 DSZ v0.4.28 和 DualSenseX v1.4.9 提供协议实现与示例。武器字段参照 [fromsoftware-rs 的 EQUIP_PARAM_WEAPON_ST（8f76807）](https://github.com/vswarte/fromsoftware-rs/blob/8f76807d4bb5df9e71cedf35592a12cb11c7888c/crates/nightreign/src/param.rs#L17575-L17657)。[BiliGame 冲击力](https://wiki.biligame.com/eldenring/%E5%86%B2%E5%87%BB%E5%8A%9B) 仅作分类参考，未随库分发受版权保护的数据。第三方材料遵循各自许可。
