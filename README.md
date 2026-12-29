# LuaSTG Timeline

独立的 LuaSTG 弹幕采样和回放工具。选择一个攻击阶段，固定随机种子和自机位置，拖动时间轴查看每帧的弹幕、绘制结果和 Lua 变量。无需启动编辑器或游戏主程序。

[macOS 15+ · Apple Silicon](https://github.com/hophenby2/luastg-timeline/releases/latest/download/LuaSTG-Timeline-osx-arm64.zip) · [Windows x64](https://github.com/hophenby2/luastg-timeline/releases/latest/download/LuaSTG-Timeline-win-x64.zip) · [版本说明和 SHA-256](https://github.com/hophenby2/luastg-timeline/releases/latest)

两个包均包含 .NET、Avalonia、渲染库、LuaJIT 和 Zstandard 压缩库。macOS 解压后打开 `LuaSTG Timeline.app`，本地签名版未经过 Apple 公证。Windows 请解压整个目录后运行 `LuaSTGTimeline.exe`，保留旁边的 DLL 和 `Runtime`。Windows 包的采样和离线回放在 CrossOver 下验证，尚未在 Windows 真机验证桌面界面。

## 0.4.0 存储格式变更

本版仅支持 **LSTGTL02** 格式。旧文件保留在原 `Recordings` 目录，可使用 [0.3.0](https://github.com/hophenby2/luastg-timeline/releases/tag/v0.3.0) 查看。新版使用独立的 `Recordings-v2` 目录，不迁移、删除或自动加载旧回放。需要新格式时，请重新采样并保存。手动另存时请避免覆盖旧文件。

采样器直接生成压缩块，临时缓存、默认存档和另存为均使用同一格式。每块最多 32 帧，按对象、参数和绘制指令分别压缩。对象和绘制指令先按 32 位原始数据做可逆差分和字节重排，再使用 Zstandard 9 级压缩。Lua 参数按原始字节保存，包括已采集的帧内循环变量。不会因压缩而跳帧或降低坐标精度。

时间轴按块定位。查看轨迹时只需对象数据，关闭「真实贴图」可跳过绘制指令解压。未查看参数时无需解压参数流。程序缓存最近使用的块，切换阶段时释放解码缓存。索引和三条压缩流分别带有校验。

## 第一次采样

当前版本适配 **Boss Rush HD 的 Solo 工程结构**，需要自己的工程及资源。可以直接打开新版 `.lstgtimeline` 回放，离线查看无需原工程。

1. 将工程中的 `mod/GAME/solo/journeys/steam.lua` 拖进窗口，就能从该 Boss 的阶段中选一张。打开 `mod/GAME/solo.lua` 或点击「工程目录」选择根目录，可浏览全部阶段。
2. 设置种子、自机坐标和帧数。按住 Shift 点击场地也能设置自机位置。选择阶段时会自动填入该阶段的时长。
3. 点击「开始采样」。采样中可以拖动下方密度图或滑块。停止采样保留已收到的帧。
4. 在场地或对象列表里点选一颗子弹。右侧展示来源行、位置、逐帧位移、角度、判定范围和参数。点击「出生帧」查看第一次出现的位置，点父对象追溯发射者，点文件名查看采样时的源码。对象筛选支持名称和 `#编号`。
5. 例如选择 `921709`，跳到第 76 帧。在列车下方点选火星，查看创建参数。选中母弹后展开帧内循环，可检查该次发射的循环下标和局部变量。
6. 编辑脚本后，可用「重新采样」更新当前阶段。改过目录或时长时先点「重新加载」。需要长期保留的结果请点「保存」。

### 保存与自动恢复

- **保存**（⌘S / Ctrl+S）将当前列表中已采样的所有阶段写到默认目录，每张一个 `.lstgtimeline` 文件。再次保存时只写入新增或重新采样的阶段，同时记录正在查看的阶段、各阶段的帧号和选中对象。重新采样后再保存会替换同一编号的旧文件。
- **另存为…**（⌘⇧S / Ctrl+Shift+S）可以将当前阶段保存到指定位置。多张已采样时，也可在所选位置新建带时间的文件夹保存全部，默认存档不受影响。离线回放也支持另存为。
- **再次打开脚本**会自动查找同一工程下匹配的阶段。打开 `solo.lua` 或工程目录时保存的阶段也能在对应的 `steam.lua` 等脚本中直接使用。程序先读回放头，选中某个阶段才加载该阶段的帧索引和贴图。不同位置的同名工程独立存储。
- **脚本变化**会通过采样时记录的 Lua 文件内容校验。重开工程时会跳过不匹配的存档，并保留原文件，仍可手动打开。只替换贴图时请手动重新采样。移走整个工程后可手动打开原目录里的回放。
- **清空缓存**只移除未保存的临时记录。正常退出也会释放临时记录，默认目录的回放会保留。需要删除存档时可以在应用关闭后删除对应编号的回放文件。

| 平台 | 默认目录 |
| --- | --- |
| macOS | `~/Library/Application Support/LuaSTG Timeline/Recordings-v2/` |
| Windows | `%LOCALAPPDATA%\LuaSTG Timeline\Recordings-v2\` |

每个工程有独立的子目录。将鼠标悬停在「保存」上可查看完整路径。回放包含关联 Lua 源码和贴图，请谨慎分享。

### 一键采样全部

点击「一键采样全部」后，程序按左上角列表的顺序从第一张开始，逐张采样。打开 `steam.lua` 时只处理该文件的阶段。打开工程根目录时处理整个 Solo 列表。底部显示当前进度，采样期间可以随时切换阶段查看结果。

- **采集范围**沿用点击时的种子、自机位置和三个采样开关。「最多帧数」为当前阶段的默认时长时，每张按各自时长采集。改成其他数字（例如 180）则作为所有阶段的统一上限。
- **切换阶段**会恢复本次运行内该工程、该编号最近一次采样的参数、帧号和选中对象。✓ 表示已按设定帧数完成。「部分」表示提前停止或达到单阶段容量限制。切换到未采样阶段会显示空场地。
- **中断与继续**可以点「停止批量采样」。再点「一键采样全部」会复用配置一致的已完成阶段，未完成的阶段会从第一帧重新采。中途取消或重采失败时会优先保留原有的完整结果。
- **更新脚本**后，批量采样会重新检查涉及的脚本。目录、时长等有变化时请先点击「重新加载」。
- **空间占用**会显示在「清空缓存」按钮上。全时长采集 10 个蒸汽阶段，启用全部选项时实测 31,200 帧约 326 MiB。体积取决于工程和采样设置。采集整个工程可能需要更多空间。默认保存成功后，程序直接读取存档并释放对应的临时帧文件。

### 采样选项

| 选项 | 作用 |
| --- | --- |
| 采样参数 | 记录对象属性、发射参数、攻击函数局部变量和闭包。可展开 `self.solo_shot`、`self.solo_state` 和下属对象。 |
| 采样帧内循环变量 | 在攻击脚本的循环内记录迭代快照，保留帧末已离开作用域的变量。可独立开关。 |
| 采集绘制指令 | 记录项目的绘制调用，按实际使用收集图集。关闭可减少采样开销和文件体积。 |
| 真实贴图 | 在已有绘制记录和几何标记间切换，无需重新采样。可以同时显示判定框和运动轨迹。 |

前三项默认开启。深层、循环引用或很大的 Lua 表会以对象编号、引用或截断提示表示。轨迹和 ΔX / ΔY 按相邻帧实际位置计算。Solo 的手动位移可能对应零值的引擎 `self.vx` 和 `self.vy`。

### 操作

| 操作 | 快捷键 |
| --- | --- |
| 播放或暂停、前后逐帧、首尾帧 | 空格、← / →、Home / End |
| 缩放、平移 | 滚轮、拖动画布 |
| 打开、保存、重新加载 | ⌘O / S / R，Windows 使用 Ctrl |
| 复制选中参数、关闭源码 | ⌘C 或 Ctrl+C、Esc |

## 支持范围和数据

- 采样使用原工程的 `solo.lua`、`solo/catalog.lua`、`patterns.lua`、攻击模块和对应美术模块。需要工程内的 `THlib/bullet`、`THlib/misc` 和自机图集等资源。单独复制一个攻击文件无法还原工程。游戏脚本、图片和回放未随软件分发。
- 每次只运行所选阶段。60 Hz，从入场结束的 `card.init` 开始，第一帧记为 1。当前 Solo 版本的非符和符卡分别预备 30 和 60 帧，发射时钟从 0 开始。自机固定作为瞄准目标，不执行射击、受击、实战消弹、血量结算或音频。固定种子仅影响使用随机数的逻辑。
- 运行实际攻击、位置更新和 Solo 绘制代码。用 Skia 重放精灵、动画、色调、混合及几何图形。背景、Boss 的程序绘图沿用项目绘制指令，文字使用系统字体。引擎特效和整体画面会有差异。暂不支持任意 LuaSTG 模组、编辑器工程文件或完整引擎 API。
- **只打开可信工程**。读取目录和采样会在子进程里执行项目 Lua。程序限制了暴露的接口，但没有提供安全沙箱。探针写入临时副本，不改工程，不打包 mod。采样最多 36,000 帧，每阶段压缩后的帧数据上限 384 MiB，单次工作进程超时 180 秒。切换阶段会释放已解码的贴图，临时帧文件在清空缓存或正常退出时删除。
- 单个回放会将帧数据、相关 Lua 源码快照和使用的图集写入同一个文件。**分享回放会同时分享这些内容**。读取回放不会执行脚本。跨平台比较同一次采样可以直接传递回放文件。

## 从源码构建

使用 .NET 8 或更高版本 SDK，开发机使用 SDK 10。首次还原需要访问 NuGet。支持 `osx-arm64` 和 `win-x64`，各自的 LuaJIT 和许可证位于 `runtimes`。

```sh
dotnet run -c Release -- "/path/to/project/mod/GAME/solo/journeys/steam.lua"
# macOS 上构建两个自包含包，产物在 artifacts/
bash packaging/build.sh
# 只构建一个平台
bash packaging/build.sh macos
bash packaging/build.sh windows
```

Windows 上也可以使用 PowerShell 运行 `./packaging/build.ps1`。

仓库自带两平台的原生编解码库。需要从源码重建时，在安装 Clang 和 MinGW-w64 的 Mac 上运行 `bash native/build.sh`，脚本会下载并校验固定版本的 Zstandard 源码。也可以把本地 `zstd-1.6.0.tar.gz` 路径作为参数。

### 无界面校验

```sh
dotnet run -c Release -- --check "/path/to/project/mod/GAME/solo/journeys/steam.lua" \
  --id 921709 --seed 817 --x 0 --y -176 --frames 270 --inspect 76 --output ./artifacts/test
dotnet run -c Release -- --check ./artifacts/test/921709.lstgtimeline
```

省略 `--id` 遍历输入文件或工程中的阶段。默认上限 240 帧，`--frames 36000` 按各阶段时长截断。可用 `--no-params`、`--no-loops`、`--no-art` 独立关闭记录。指定输出目录会保存回放、在开启绘制时生成指定帧的 PNG，并重新读取核对数据。校验回放会遍历所有帧。输出中的 hash 是对象行的摘要，浮点表示可能因平台而异。

使用 `--check <脚本或工程> --saved` 检查默认存档能否重新加载。只有显式使用 `--batch --save-default` 才会把命令行批量采样写入默认目录，并覆盖该工程同编号的存档。

加上 `--batch` 可以验证顺序采样、逆序读回和第二轮复用。省略 `--frames` 会按每张的时长运行。界面回归检查单独依赖 Avalonia.Headless，不随应用发布。

```sh
dotnet run -c Release -- --check "/path/to/steam.lua" --batch --frames 120
dotnet run -c Release --project tests/TimelineChecks.csproj -- "/path/to/steam.lua"
```

## 项目结构

- `Services/SavedCaptures.cs` 管理默认目录、兼容性检查、增量保存和播放位置。
- `Services/CaptureSession.cs` 按列表顺序规划采样，管理进程内各个阶段的结果和临时文件。
- `Services/SoloProject.cs` 识别工程、准备采样副本、管理 LuaJIT 工作进程。
- `Runtime/` 实现 Solo 运行接口、变量采集、绘制记录和逐块输出。
- `Services/SpellTimeline.cs` 管理采样、保存及离线读取。
- `Services/FrameBlocks.cs` 管理块索引、按需解压和缓存。
- `native/timeline.c` 实现可逆差分、字节重排和 Zstandard 编解码。
- `Dialogs/` 提供桌面界面、Skia 画布、对象跟踪和参数检查。

本项目使用 [MIT 许可证](LICENSE)。部分界面和采样代码源自 [LuaSTG Editor Ava Timeline](https://github.com/hophenby2/luastg-editor-ava-timeline)。依赖说明见 [THIRD-PARTY.md](THIRD-PARTY.md)。
