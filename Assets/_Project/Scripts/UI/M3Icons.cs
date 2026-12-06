using System.Collections.Generic;

namespace CardboardXR.UI
{
    // The Material Icons (Round) the app uses, by name, with their codepoints from the font's
    // codepoints file. The icon font asset is made with exactly these glyphs (MaterialAssets).
    public static class M3Icons
    {
        public static readonly IReadOnlyDictionary<string, int> Codepoints = new Dictionary<string, int>
        {
            ["home"] = 0xe88a,
            ["my_location"] = 0xe55c,
            ["view_in_ar"] = 0xe9fe,
            ["visibility"] = 0xe8f4,
            ["radar"] = 0xf04e,
            ["pinch"] = 0xeb38,
            ["qr_code_scanner"] = 0xf206,
            ["smartphone"] = 0xe32c,
            ["view_agenda"] = 0xe8e9,
            ["replay_10"] = 0xe059,
            ["forward_10"] = 0xe056,
            ["play_arrow"] = 0xe037,
            ["pause"] = 0xe034,
            ["skip_next"] = 0xe044,
            ["movie"] = 0xe02c,
            ["cloud_download"] = 0xe2c0,
            ["undo"] = 0xe166,
            ["delete"] = 0xe872,
            ["brush"] = 0xe3ae,
            ["close"] = 0xe5cd,
            ["refresh"] = 0xe5d5,
            ["door_front"] = 0xeffd,
            ["video_library"] = 0xe04a,
            ["aspect_ratio"] = 0xe85b,
            ["check"] = 0xe5ca,
            ["replay"] = 0xe042,
            ["360"] = 0xe577,
            ["touch_app"] = 0xe913,
            ["auto_awesome"] = 0xe65f,
            ["palette"] = 0xe40a,
            ["edit"] = 0xe3c9,
            ["circle"] = 0xef4a,
            ["line_weight"] = 0xe91a,
            ["emoji_events"] = 0xea23,
            ["stop"] = 0xe047,
            ["timer"] = 0xe425,
            ["settings"] = 0xe8b8,
            ["chevron_left"] = 0xe5cb,
            ["chevron_right"] = 0xe5cc,
            ["open_with"] = 0xe89f,
            ["restart_alt"] = 0xf053,
            ["flag"] = 0xe153,
            ["front_hand"] = 0xe769,
            ["apps"] = 0xe5c3,
            ["bolt"] = 0xea0b,
            // Workshop's tool ring.
            ["redo"] = 0xe15a,
            ["content_copy"] = 0xe14d,
            ["grid_on"] = 0xe3ec,
            ["file_download"] = 0xe2c4,
            ["publish"] = 0xe255,
            ["check_box_outline_blank"] = 0xe835,
            ["radio_button_checked"] = 0xe837,
            ["radio_button_unchecked"] = 0xe836,
            ["change_history"] = 0xe86b,
            ["timeline"] = 0xe922,
            ["crop_square"] = 0xe3c6,
            ["layers_clear"] = 0xe53c,
            ["content_cut"] = 0xe14e,
            ["place"] = 0xe55f,
            ["crop_free"] = 0xe3c2,
            ["hexagon"] = 0xeb39,
            ["backspace"] = 0xe14a,
            ["remove_circle_outline"] = 0xe15d,
            ["border_outer"] = 0xe22f,
            ["vertical_align_bottom"] = 0xe258,
            ["height"] = 0xea16,
            ["adjust"] = 0xe39e,
            ["move_down"] = 0xeb61,
            ["extension"] = 0xe87b,
            ["add"] = 0xe145,
            ["arrow_back"] = 0xe5c4,
            ["arrow_forward"] = 0xe5c8,
            ["merge_type"] = 0xe252,
            ["cloud_upload"] = 0xe2c3,
            ["extension_off"] = 0xe4f5,
            ["save"] = 0xe161,
            ["folder_open"] = 0xe2c7,
        };

        // The icon's character, for a TMP text set in the icon font; empty for an unknown name.
        public static string Glyph(string name) =>
            name != null && Codepoints.TryGetValue(name, out var codepoint) ? char.ConvertFromUtf32(codepoint) : "";

        // Every icon's character, for building the font asset.
        public static string AllGlyphs()
        {
            var text = new System.Text.StringBuilder();
            foreach (var codepoint in Codepoints.Values)
                text.Append(char.ConvertFromUtf32(codepoint));
            return text.ToString();
        }
    }
}
