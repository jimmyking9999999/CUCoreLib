using UnityEngine;

namespace CUCoreLib.Data
{

    public sealed class WoundViewIconDefinition
    {
        /// <summary>The icon sprite, 33.33 PPU</summary>
        public Sprite Icon { get; set; }

        /// <summary>Tint applied to the icon by severity.</summary>
        public Color Color { get; set; } = Color.white;

        /// <summary>Hover tooltip title. Leave empty for no tooltip, to match vanilla.</summary>
        public string TooltipName { get; set; }

        /// <summary>Hover tooltip body. Only shown when <see cref="TooltipName"/> is set.</summary>
        public string TooltipDescription { get; set; }
    }
}
