# CageUGC 0.8.1 分身音频

## 开始使用

在主控制台的设置里打开「允许 AI 监听分身播放声音」。如果不想听到分身声音，保留「将分身声音播放到本机」关闭。更改后需要重新连接画面。若应用曾报告没有音频设备，请保存自己的工作，再重开该应用。新安装默认不授权监听。分身工作台可以单独关闭监听或点击「停止并清空」。工作台的「允许 AI 向分身前台窗口发送键鼠」单独管理。

| 本机播放 | 监听授权 | 连接结果 |
| --- | --- | --- |
| 关 | 关 | 沿用关闭声音的连接方式。应用可能没有音频输出设备。 |
| 关 | 开 | 创建远程播放设备，在连接前将查看器自身的播放会话静音。不能建立独立静音时连接会报错。 |
| 开 | 关 | 正常播放，拒绝监听。 |
| 开 | 开 | 既可播放又可监听，声音自检会有短提示音。 |

查看器只设置自己的进程播放会话，不修改系统主音量、其他应用或麦克风。RDP 麦克风重定向关闭。设备增减、默认输出切换或会话重连后请检查 `cage_connection` 的 `audioRoute` 和 `audioGuard`。静音监听模式应显示 `monitor` 和 `true`。未做所有声卡、驱动和热插拔组合的验证。首次使用须先完成应用的使用声明确认。已有安装可用 `CageUGC.exe --start-minimized` 请求最小化连接并启动分身工作台。

## 在 MCP 中操作

沿用 `CageUGC.exe mcp --auto`。新连接的 `tools/list` 应有 60 项，`cage_tool_catalog` 按「分身音频」可查到 6 项。如果客户端已缓存上一版的工具清单，只重连对应的 MCP 服务即可。背景监听从开始到读取、停止都应使用同一条 stdio 连接。

| 方法 | 可用参数 | 返回内容 |
| --- | --- | --- |
| `cage_audio_status` | 无 | 会话、授权、分身工作台 PID、采集状态与设备混音格式。不会开始录音。 |
| `cage_audio_test` | `includeAudio` | 在当前分身播放 823 Hz 短测试音，检测波形。检查 `testPassed`。 |
| `cage_audio_listen` | `durationMs`、`pid`、`includeAudio` | 接收接下来的 100 至 10,000 毫秒，默认两秒。 |
| `cage_audio_start` | `durationMs`、`pid` | 单 AI 开始限时缓冲。默认 30 秒，范围 100 至 120,000 毫秒，返回 `stream`。 |
| `cage_audio_read` | `stream` 必填，另有 `offset`、`durationMs`、`waitMs`、`includeAudio` | 从给定采样序号读取，默认从 0 开始、最长读三秒。每次可指定 1 至 10,000 毫秒。默认不等待，可最多等 10 秒。 |
| `cage_audio_stop` | `stream` 可选 | 取消当前调用方的任务，立即清除缓存。 |

例如检查技能按下和松开时的音效，可以依次调用以下工具。将示例中的 PID、流标识、后续采样序号换成实际返回值。

1. 调用 `cage_windows` 取分身应用 PID，然后调用 `cage_audio_status` 检查 `endpoint.available`、`enabled` 和 `allowed`。当 `pid` 省略时收听整个分身，包括分身中的其他应用。尽可能指定 PID，限定为该进程及子进程。
2. 调用 `cage_audio_start`，传入 `{"pid":1234,"durationMs":15000}`。再用获得授权的 MCP 输入或编辑器自身操作触发对应技能。
3. 调用 `cage_audio_read`，传入 `{"stream":"返回的标识","offset":0,"durationMs":1500,"waitMs":2200}`。让下一次的 `offset` 等于上一次的 `next`。当 `running` 为假且 `next` 已到 `available` 时，已取完所有可用数据。
4. 在完成或异常退出前调用 `cage_audio_stop`，传入 `{"stream":"返回的标识"}`。

## 解释回执

- 首块文本是 JSON。音频块是 MCP `audio` 类型的 Base64 WAV，单声道 48 kHz、有符号 PCM16。设 `includeAudio=false` 只取测量值。部分客户端不展示音频块，仍可读取文本。如果混音左右反相，单声道下混可能抵消信号。
- `frames` 是本次实收采样数，`available` 是已缓冲总采样数。以 `next` 续读，不要按经过时间猜位置。设备延迟或断流可能导致实收时长不足。不会在末尾补造采样。
- `peak` 是绝对峰值。每 100 毫秒的绝对峰值见 `peak100ms`，最后一格可以不足 100 毫秒。均方根电平见 `rmsDbfs`，全零时为空。无包为 `noPackets`，峰值不超过两个量化单位为 `silent`，其余为 `sound`。`discontinuities` 不计首包的起始标志。
- 单 AI 每个分身同时保留一个任务，缓冲在内存中。超时完成后最多保留 60 秒。停止、关闭授权、进入手动保护、会话中断和正常退出 MCP 会结束任务。多 AI 仅用租约内的单次监听，限制由工作台复查。处理端不会自动把音频写到磁盘，客户端自行保存的文件或消息不受清空影响。
- `CG360` 检查查看器输出设备，`CG361` 检查分身远程音频，`CG362` 检查授权及当前模式，`CG363` 核对 PID 或进程回环支持，`CG364` 核对占用、流标识及连接。进程回环要求 Windows 内部版本 20348 或更高。指定 PID 失败不会回退到整机混音。

## 自检和实现参考

在空闲、静音且已授权的分身上，使用 `node tests/audio-live.cjs "<CageUGC.exe 路径>" --silent-clone` 核对校准、进程隔离、音频分段和停止。该测试要求查看器已最小化，无其他出声应用。

Windows 的[音频重定向模式](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientsecuredsettings-autoredirectionmode)区分播放重定向与关闭声音。[麦克风重定向](https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclientadvancedsettings7-audiocaptureredirectionmode)是独立选项。按 PID 限定范围使用[进程回环接口](https://learn.microsoft.com/en-us/samples/microsoft/windows-classic-samples/applicationloopbackaudio-sample/)。
