# CageUGC 0.8.2 分身键鼠操作

先调用 `cage_status` 检查 `desktopReady` 和 `inputAllowed`，再从 `cage_windows` 取得前台窗口的十六进制标识。把示例中的 `ABCD` 换成该标识。以下四个工具都使用分身桌面的物理像素，拖动起点、经过的采样点和终点必须属于同一个可见的前台窗口。

| 工具 | 参数示例 | 操作 |
| --- | --- | --- |
| `cage_key_hold` | `{"window":"ABCD","value":"Shift+W","durationMs":1200}` | 按下 Shift 和 W，保持 1.2 秒，逆序松开 |
| `cage_mouse_hold` | `{"window":"ABCD","x":340,"y":260,"button":"right","durationMs":800}` | 长按右键 800 毫秒 |
| `cage_drag` | `{"window":"ABCD","x":340,"y":260,"toX":600,"toY":310,"durationMs":400}` | 按下左键，直线拖动 400 毫秒后松开 |
| `cage_long_drag` | `{"window":"ABCD","x":340,"y":260,"toX":600,"toY":310,"holdMs":700,"durationMs":450,"releaseDelayMs":120}` | 先按住 700 毫秒，移动 450 毫秒，到达终点再停留 120 毫秒后松开 |

- 默认长按 600 毫秒，拖动过程默认 350 毫秒。普通拖动默认立即移动，长按拖动默认等待 600 毫秒。终点停留默认 0。时长用整数毫秒，长按和移动至少 1 毫秒，一次手势各段合计最多 10000 毫秒。计时受系统调度影响。返回的 `tookMs` 为实耗，`moves` 为拖动采样次数。
- 按键支持字母、数字、功能键、方向键、Space 等，以及 Ctrl、Shift、Alt 单键和修饰键组合。键盘长按只发一次按下及一次松开，应用是否连续响应取决于其输入处理。
- 鼠标手势的 `button` 可取 `left`、`right`、`middle`，默认左键。可传 `"modifiers":"Ctrl+Shift"` 等修饰键组合。先松开已按住的同名按键再调用。
- `cage_input` 也接受上表四种操作，按顺序加上 `action` 值 `keyhold`、`longpress`、`drag`、`longdrag`。另有 `doubleclick` 双击、`middleclick` 中键单击。原有单击、右击、移动、滚轮、文本和单独的按下与松开仍可用。

## 绑定画面或编排流程

`cage_desktop_action` 用 `cage_desktop_watch` 返回的 `frame`，鼠标位置改用窗口相对坐标 `point`、`toPoint`，范围 0–1。执行前复核起点与终点，返回 CG332 时重新观察。执行后获取新帧。

```json
{"frame":"替换成当前帧","action":"longdrag","point":[0.3,0.4],"toPoint":[0.7,0.4],"holdMs":800,"durationMs":500}
```

`cage_flow_run` 的步骤同样使用窗口相对坐标。下例先双击，再按住 Space。

```json
{"window":"ABCD","steps":[{"action":"doubleclick","point":[0.3,0.4]},{"action":"keyhold","value":"Space","durationMs":700}]}
```

整个手势共用一次桌面操作锁，多 AI 模式需持有租约。暂停、取消、失焦、权限撤销、租约失效或采样位置被遮挡时中断，并尝试释放本次已按下的键。中断前产生的界面变化可能保留，重试前应先观察。Windows 拒绝输入时会返回 CG306，程序异常退出或系统切换至安全桌面时无法保证释放成功。
