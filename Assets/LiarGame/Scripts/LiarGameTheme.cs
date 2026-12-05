using UnityEngine;

namespace CampusCommons.LiarGame
{
    internal static class LiarGameTheme
    {
        internal static readonly Color Panel = Hex("#1F1713");
        internal static readonly Color PanelOverlay = Hex("#1F1713EB");
        internal static readonly Color Card = Hex("#2A201B");
        internal static readonly Color Field = Hex("#372A23");
        internal static readonly Color ButtonWood = Hex("#5A4638");
        internal static readonly Color Accent = Hex("#8B6A4E");
        internal static readonly Color Selected = Hex("#A37A55");
        internal static readonly Color Title = Hex("#F4E7D3");
        internal static readonly Color TextColor = Hex("#D8C8B5");
        internal static readonly Color Gold = Hex("#C9A46A");
        internal static readonly Color Muted = Hex("#B8A38E");
        internal static readonly Color Line = Hex("#6E5647");
        internal static readonly Color Negative = Hex("#E5A18D");
        internal static readonly Color Scrim = Hex("#140E0B85");

        private static Color Hex(string code)
        {
            ColorUtility.TryParseHtmlString(code, out var color);
            return color;
        }
    }
}
