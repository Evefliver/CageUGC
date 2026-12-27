# CageUGC 1.1.0 键鼠操作与专注预览

## 专注预览

普通预览启用自动最小化后，MCP 键鼠或窗口操作开始时会收起查看器，显示「保持最小化」和「进入专注模式」。连续操作间隔不足 12 秒时不重复提示。操作期间手动还原会再次提示。弹窗不阻塞操作，7 秒后自动关闭。选择保持最小化时，操作结束仍按原设置恢复。

在主桌面查看器点击「专注预览」，导航栏收起，窗口置顶。MCP 操作期间画面持续可见。手动最小化后，下一次操作也不会自动展开。手动还原后仍保持置顶。点击「退出专注」或按 Esc，恢复普通窗口和原先的自动最小化设置。专注预览不改变键鼠许可，也不会反复激活窗口抢键盘焦点。

`cage_connection` 的 `status` 回执包含 `focusedPreview`、`topmost`、`minimized` 和当前有效的 `autoMinimize`。置顶针对普通桌面窗口。其他置顶窗口、系统安全桌面和独占全屏仍可能挡住画面。

## 多键长按

调用 `cage_status` 检查 `desktopReady` 和 `inputAllowed`，在 `cage_windows` 找到前台目标，用返回的窗口标识替换示例里的 `ABCD`。

`cage_key_hold` 让 W、D 和空格同时保持按下 900 毫秒，再按相反顺序松开。

```json
{"window":"ABCD","value":"W+D+Space","durationMs":900}
```

`cage_input` 的 `key` 快速按下再松开，`keyhold` 等同于定时长按。用加号连接，按书写顺序依次按下，最多 12 个不同的键，可包含多个普通键。修饰键建议写在最前。不能混用通用修饰键和同组的左右键，例如 Ctrl+RCtrl。单独的 `keydown`、`keyup` 各收一个键，使用这两个动作时须自行配对。需要自动释放请用定时长按。

## 键鼠同步

`cage_input_combo` 在同一个请求内按住 W+A 共 1200 毫秒，同时移动鼠标。第 300 毫秒开始按空格 180 毫秒，第 380 毫秒开始按左键 90 毫秒。

```json
{"window":"ABCD","value":"W+A","durationMs":1200,"x":460,"y":340,"toX":650,"toY":380,"tap":"Space","tapDelayMs":300,"tapDurationMs":180,"button":"left","mouseDelayMs":380,"mouseDurationMs":90}
```

- `value` 为全程持续的按键。可选的 `tap` 是另一组短按键，不能与持续按键重叠。可选的 `button` 是 left、right 或 middle。省略 button 时只移动，不按鼠标。
- 鼠标位置用分身物理像素 x、y，传入 toX、toY 后用整个持续时间直线移动到终点。只传起点可原地点击。相对移动改传 `dx`、`dy`，从当前位置开始，单轴范围 -4096 到 4096，不可与绝对坐标混用。相对输入量可能受系统设置和目标程序影响。
- 两组可选动作的延时均从持续按键按下后计时，默认 0。默认按住 80 毫秒，剩余时间不足时默认值缩短。显式时长不能越过总时长。时长为整数毫秒，持续 1–10000 毫秒，默认 600。实际调度存在误差。

例如向前移动同时转动视角，具体响应取决于目标应用。

```json
{"window":"ABCD","value":"W","durationMs":800,"dx":90,"dy":-10}
```

`cage_input` 也支持 `action:"combo"`。按帧操作 `cage_desktop_action` 和 `cage_flow_run` 的 combo 步骤使用 0–1 的 `point`、`toPoint`，不使用 dx、dy。

## 键名速查

调用只读工具 `cage_key_list` 获取当前版本的完整键名、别名和示例。无需启动分身。键名不区分大小写。

| 类别 | 示例 |
| --- | --- |
| 普通键 | A–Z、0–9、F1–F24、Esc、Tab、Space、Enter、Backspace |
| 修饰键 | Ctrl、Shift、Alt、LCtrl、RCtrl、LShift、RShift、LAlt、RAlt、Win、LWin、RWin |
| 导航与编辑 | Up、Down、Left、Right、Home、End、PageUp、PageDown、Insert、Delete |
| 小键盘 | NumPad0–NumPad9、NumPadEnter、NumPadAdd、NumPadSubtract、NumPadMultiply、NumPadDivide、NumPadDecimal、NumPadSeparator |
| 标点物理键 | Minus、Equal、BracketLeft、BracketRight、Semicolon、Quote、Backslash、Backquote、Comma、Period、Slash、IntlBackslash |
| 系统键 | Apps、CapsLock、NumLock、ScrollLock、PrintScreen、Pause、Break、Clear |

标点也可使用键帽的未移位符号。Plus 和 Equal 指同一物理键。美式布局上输入加号可按 Shift+Equal。直接输入字符可用 `text`。键盘布局、NumLock 和系统快捷键会影响结果。锁定键的切换状态不会在松开时自动复原。系统保留的组合不保证有效。

## 鼠标长按与拖动

| 工具 | 用法 |
| --- | --- |
| `cage_mouse_hold` | 在 x、y 长按鼠标，durationMs 默认 600 |
| `cage_drag` | 从 x、y 拖至 toX、toY，durationMs 默认 350，拖前 holdMs 默认 0 |
| `cage_long_drag` | 先长按再拖动，holdMs 默认 600，releaseDelayMs 控制终点停留 |

例如按住 Shift 与 W 再长按拖动。原有 modifiers 接受修饰键，keys 可同时指定普通键。双击用 `cage_input` 的 doubleclick，中键用 middleclick。

```json
{"window":"ABCD","x":340,"y":260,"toX":600,"toY":310,"keys":"LShift+W","holdMs":700,"durationMs":450,"releaseDelayMs":120}
```

同一手势占用一次桌面操作锁。需要有效输入授权和前台窗口，多 AI 模式还需有效租约。窗口改变、采样点被遮挡、暂停或断线时中断，尝试松开本次按下的键。CG304 表示参数或已按下的键冲突，CG306 表示 Windows 拒绝事件。中断前产生的效果可能保留，系统拒绝释放或程序异常退出时请检查按键状态。
