using System.Text.Json;

namespace CageUGC;

// Single naming/metadata registry for all MCP tools: canonical cage_* name, Chinese title,
// category, legacy aliases and one-line purpose. The catalog is embedded in tool annotations and
// exposed through cage_tool_catalog so humans and AI clients see a consistent, searchable view.
internal static class McpCatalog
{
    internal sealed record Meta(string Name, string Title, string Category, string[] Aliases, string Purpose);

    internal static readonly Meta[] Entries =
    [
        new("cage_status", "会话状态", "会话与监测", [], "查看当前分身会话、输入许可、屏幕、采样与版本。"),
        new("cage_connection", "连接管理", "会话与监测", [], "查看/控制 CageUGC 连接窗口：status/connect/disconnect/workspace/migrate/watch/control。"),
        new("cage_guard", "保护状态", "会话与监测", [], "查看会话保护、暂停、连接与协作占用状态。"),
        new("cage_startup", "启动保护", "会话与监测", [], "查看分身启动保护清单、登记匹配及本次启动处理结果。"),
        new("cage_diagnostics", "诊断", "会话与监测", [], "检查 CageUGC 配置、组件与运行状态。"),
        new("cage_logs", "活动日志", "会话与监测", [], "读取最近 CageUGC 结构化日志。"),
        new("cage_runtimes", "运行库", "会话与监测", [], "检测已安装的运行库与常用工具。"),
        new("cage_windows", "窗口列表", "窗口与画面", ["cage_window_list"], "列出当前分身的可见窗口、句柄、进程、标题和焦点。"),
        new("cage_audio_status", "分身音频状态", "分身音频", [], "检查输出设备、授权、实际混音格式和当前监听状态。"),
        new("cage_audio_listen", "听取分身声音", "分身音频", [], "听取接下来的分身输出，默认 2 秒，返回 WAV 和电平。可传本分身 pid 限定进程树，includeAudio=false 仅取数值。"),
        new("cage_audio_start", "开始分身监听", "分身音频", [], "在单 AI 模式启动限时缓冲，可传本分身 pid。可边操作边读取，结束后保留 60 秒。"),
        new("cage_audio_read", "读取分身音频", "分身音频", [], "用 stream 和上次 next 作为 offset 分段读取 WAV，offset 是 48 kHz 采样序号。includeAudio=false 只看电平。"),
        new("cage_audio_stop", "结束分身监听", "分身音频", [], "停止本连接的监听并立即清空缓存。传 stream 核对任务。"),
        new("cage_audio_test", "分身声音自检", "分身音频", [], "在分身内播放短测试音并校验回环。若开启本机外放将听到提示音。"),
        new("cage_desktop_watch", "观察桌面变化", "窗口与画面", [], "按帧等画面变化；仅变化时传图，返回可供下一次动作引用的帧。"),
        new("cage_desktop_action", "按画面执行", "输入与 UI 自动化", [], "将键鼠动作绑定到刚观察的画面，核对窗口和像素目标后执行。"),
        new("cage_window_view", "窗口视图", "窗口与画面", [], "查看指定窗口的 frame/area/client 几何、前台与遮挡状态。"),
        new("cage_window_capture", "窗口捕获", "窗口与画面", ["cage_screenshot_window", "cage_window_screenshot"], "用 WGC 捕获指定窗口自身内容（不要求前台，可被遮挡）并返回 backend/occluded/坐标。"),
        new("cage_screenshot", "前台截图", "窗口与画面", [], "截取分身主屏或指定前台窗口，返回 JPEG 与物理坐标。"),
        new("cage_ocr", "OCR 识别", "窗口与画面", [], "识别画面文本并返回识别坐标到物理坐标的映射（可指定 region 提速）。"),
        new("cage_window_layout", "整理窗口", "窗口与画面", [], "把分身前台窗口移入工作区；action=fit 或 status。"),
        new("cage_window_switch", "切换窗口", "窗口与画面", [], "把指定窗口激活到前台并返回是否成功（带线程输入/SwitchToThisWindow 回退）。"),
        new("cage_ui", "结构化 UI 自动化", "输入与 UI 自动化", ["cage_ui_action"], "UIA 控件树：observe 返回 rev/ref/role/name/value/bounds；action invoke/toggle/set_value/focus/select/expand/collapse/scroll_into_view/click/wait。"),
        new("cage_key_list", "支持的键名", "输入与 UI 自动化", [], "离线查看按键、别名及组合写法。"),
        new("cage_input_combo", "键鼠同步", "输入与 UI 自动化", [], "持续按住多个键，同时移动鼠标、按鼠标键或短按其他键。"),
        new("cage_key_hold", "键盘长按", "输入与 UI 自动化", [], "按住单键或多个普通键指定时长，自动松开。"),
        new("cage_mouse_hold", "鼠标长按", "输入与 UI 自动化", [], "在指定位置长按左、右或中键，支持修饰键。"),
        new("cage_drag", "鼠标拖动", "输入与 UI 自动化", [], "连续拖动至目标，再松开鼠标。"),
        new("cage_long_drag", "长按后拖动", "输入与 UI 自动化", [], "先按住，再拖动并在目标处释放。"),
        new("cage_input", "键鼠输入", "输入与 UI 自动化", [], "前台按键、文本、单击、双击、中键、长按、拖动、移动或滚轮。需要 MCP 键鼠许可。"),
        new("cage_input_mode", "键鼠许可开关", "输入与 UI 自动化", [], "临时开启或关闭 MCP 键鼠输入许可（需工作台预授权）。"),
        new("cage_anchor_save", "保存页面锚点", "页面状态与流程", [], "从指定窗口的 region 相对坐标保存像素锚点（name），用于约 6–15ms 的页面识别。"),
        new("cage_anchor_list", "锚点列表", "页面状态与流程", [], "列出已保存的页面锚点与相对区域。"),
        new("cage_anchor_delete", "删除锚点", "页面状态与流程", [], "删除已保存的页面锚点。"),
        new("cage_page_state", "页面状态", "页面状态与流程", ["cage_state"], "匹配窗口现有锚点，返回最可能的 page、score、pages 列表（无 OCR/无模型）。"),
        new("cage_page_wait", "等待页面", "页面状态与流程", ["cage_wait_page"], "轮询锚点直到页面 anchors 命中或超时，返回 waitedMs 与 state。"),
        new("cage_flow_run", "运行步骤流程", "页面状态与流程", [], "校验并执行一个 steps 数组（focus/key/text/click/clickAnchor/ocrClick/scroll/sleep/waitPage/assertPage/capture）。"),
        new("cage_workflow_list", "工作流列表", "页面状态与流程", [], "列出内置与 Data/Workflows/*.json 的工作流及步骤数。"),
        new("cage_workflow_run", "运行工作流", "页面状态与流程", [], "按 name 运行内置/自定义工作流（会按定义解析 process/title 窗口）。"),
        new("cage_tool_catalog", "工具目录", "页面状态与流程", [], "返回全部 MCP 工具的规范名、中文标题、分类、别名与用途说明。"),
        new("cage_genshin_state", "原神页面状态", "原神（千星奇域）", [], "按随包及本地锚点识别原神当前页面，返回候选、分数和截图后端。"),
        new("cage_genshin_open", "原神打开页面", "原神（千星奇域）", [], "验证后导航到存档列表、编辑器、抽屉、外部系统或成就；可核对目标档名或显式保存退出。"),
        new("cage_miliastra_state", "离编辑器页面状态", "千星奇域离线编辑器", [], "识别离线编辑器 BetterUGC 窗口的当前锚点页面。"),
        new("cage_miliastra_open", "离编辑器打开页面", "千星奇域离线编辑器", [], "在离线编辑器切换页面（focus/classic_archives/sandbox/resources/main_editor）。"),
        new("cage_apps", "应用启动项", "启动与项目", [], "列出工作台启动项与索引。"),
        new("cage_launch", "启动应用", "启动与项目", [], "在分身内启动 game/browser/files/resources/notepad/project。"),
        new("cage_ugc_assets", "UGC 资产列表", "启动与项目", ["ugc_assets"], "枚举工作区项目目录内的 GIL/GIA/Lua/JSON/TS 资产。"),
        new("cage_ugc_inspect", "UGC 资产详情", "启动与项目", ["ugc_inspect"], "只读查看项目文件元数据、小型 JSON 顶层键。"),
        new("cage_settings", "读取设置", "设置与诊断", [], "读取 CageUGC 当前设置。"),
        new("cage_settings_set", "更新设置", "设置与诊断", [], "更新分辨率/采样/OCR/代理/抓包过滤/自动最小化等设置。"),
        new("cage_repair_settings", "修复设置", "设置与诊断", [], "恢复损坏的 CageUGC 设置并保留原文件。"),
        new("cage_transfer_list", "收件箱列表", "文件传输", [], "列出主桌面与分身专用收件箱。"),
        new("cage_transfer", "文件传输", "文件传输", [], "在收件箱与 UGC 项目目录之间复制文件（receive/send）。"),
        new("cage_network", "网络快照", "网络与抓包", [], "查看当前会话 TCP/UDP 套接字、网卡、网关、DNS。"),
        new("cage_network_interfaces", "网卡列表", "网络与抓包", [], "枚举 Npcap 可用网卡。"),
        new("cage_capture_start", "开始抓包", "网络与抓包", [], "在预设专用网卡启动限时/限大小抓包。"),
        new("cage_capture_status", "抓包状态", "网络与抓包", [], "查看进行中的抓包与已保存记录。"),
        new("cage_capture_analyze", "抓包分析", "网络与抓包", [], "分析抓包文件，支持 TShark 显示过滤。"),
        new("cage_capture_open", "打开抓包", "网络与抓包", [], "在分身内用 Wireshark 打开抓包记录。"),
        new("cage_team", "多 AI 协作", "多 AI 协作", [], "查看在线角色与租期规则，申请/批准/拒绝/释放/撤销/续期/保存自定义规则。"),
        new("cage_shared", "共享工作区", "多 AI 协作", [], "读写/轮询共享工作区文档（write 需上次 revision）。"),
        new("cage_shared_file", "共享文件", "多 AI 协作", [], "在共享区 Files 与 UGC 项目间复制文件，或查看小型文本材料。"),
        new("cage_history", "操作历史", "自动化与回退", [], "list/undo/redo/clear；自动回退仅覆盖可逆 cage_ui 编辑；其余用应用内撤销。"),
        new("cage_record", "操作录制", "自动化与回退", [], "start/stop/cancel/status/list/delete/learn：录制成功 MCP 调用为学习脚本。"),
        new("cage_script", "自动化脚本", "自动化与回退", [], "list/run/delete：基础窗口、OCR、千星研究和已录制脚本。"),
        new("cage_assistant", "内置助手", "自动化与回退", [], "程序内置任务执行器：用‘然后’连接最多三个受支持任务。"),
    ];

    internal static readonly string[] Categories = Entries.Select(e => e.Category).Distinct().ToArray();

    internal static readonly System.Collections.Generic.Dictionary<string, Meta> ByName =
        Entries.ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);

    internal static readonly System.Collections.Generic.Dictionary<string, string> AliasToName = BuildAliasMap();

    private static System.Collections.Generic.Dictionary<string, string> BuildAliasMap()
    {
        var map = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries) foreach (var alias in entry.Aliases) map[alias] = entry.Name;
        return map;
    }

    internal static string ResolveAlias(string? name) => name is not null && AliasToName.TryGetValue(name, out var canonical) ? canonical : name ?? "";
    internal static string TitleOf(string name) => ByName.TryGetValue(name, out var meta) ? meta.Title : name;
    internal static string CategoryOf(string name) => ByName.TryGetValue(name, out var meta) ? meta.Category : "其他";

    internal static object Describe(JsonElement args, object[] tools)
    {
        string? category = Mcp.Str(args, "category");
        string? query = Mcp.Str(args, "query");
        var list = new List<object>();
        foreach (var tool in tools)
        {
            var type = tool.GetType();
            string name = (string)(type.GetProperty("Name")?.GetValue(tool) ?? "");
            string description = (string)(type.GetProperty("Description")?.GetValue(tool) ?? "");
            if (!ByName.TryGetValue(name, out var meta)) continue;
            if (!string.IsNullOrWhiteSpace(category) && !meta.Category.Contains(category, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrWhiteSpace(query) && !(name + " " + meta.Title + " " + meta.Purpose + " " + description).Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new { name, title = meta.Title, category = meta.Category, aliases = meta.Aliases, purpose = meta.Purpose, description,
                readOnly = (bool)(type.GetProperty("Annotations")?.GetValue(tool)?.GetType().GetProperty("readOnlyHint")?.GetValue(
                    type.GetProperty("Annotations")?.GetValue(tool)) ?? false) });
        }
        return new
        {
            convention = "工具统一以 cage_ 开头：cage_<领域>_<动作> 或 cage_<对象>_<动作>；旧名作为 alias 仍可调用。分类见 categories。",
            categories = Categories, count = list.Count, tools = list,
            hint = "cage_tool_catalog {category:'页面状态与流程'} 或 {query:'窗口'} 可过滤。"
        };
    }
}
