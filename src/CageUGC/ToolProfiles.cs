namespace CageUGC;

// Selection only changes discovery and calls for this stdio connection.
// Input permission, active leases and the pause switch remain independent.
internal static class ToolProfiles
{
    internal static string Current => Parse(Environment.GetEnvironmentVariable("CAGE_TOOLSET"));
    internal static string Parse(string? label) => (label??"").Trim().ToLowerInvariant() switch
    {
        "" or "full"=>"full", "core"=>"core", "qx"=>"qx",
        _=>throw new CageException("CG113","CAGE_TOOLSET 支持 full、core 或 qx。")
    };

    internal static bool Allows(string profile,string name)
    {
        if(name==MediaCenter.Tool)return true;
        if(name==SetupCoach.Mas)return profile=="full";
        if(name is SetupCoach.Studio or SetupCoach.Editor or SetupCoach.Lens)return profile!="core";
        if(profile=="full"||SetupCoach.Handles(name)||name=="cage_shared")return true;
        if(name is "cage_status" or "cage_guard" or "cage_connection" or "cage_team" or "cage_tool_catalog" or
            "cage_windows" or "cage_window_switch" or "cage_window_view" or "cage_launch" or "cage_apps" or
            "cage_operate" or "cage_ui" or "cage_browser" or "cage_desktop_watch" or "cage_live" or "cage_timings" or
            "cage_key_list" or "cage_ocr" or "cage_input_mode" or "cage_checkpoint" or "cage_extension")return true;
        return profile=="qx" && name is "cage_simulator" or "cage_qx" or "cage_genshin_state" or "cage_genshin_open" or
            "cage_miliastra_state" or "cage_miliastra_open" or "cage_ugc_assets" or "cage_ugc_inspect" or
            "cage_page_state" or "cage_page_wait" or "cage_anchor_list" or "cage_anchor_save" or "cage_window_layout" or
            "cage_script" or "cage_shared" or "cage_shared_file" or "cage_audio_start" or "cage_audio_read" or
            "cage_audio_stop" or "cage_audio_status";
    }
}
