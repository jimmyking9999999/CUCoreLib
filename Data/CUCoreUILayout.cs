using System;
using System.Collections.Generic;

namespace CUCoreLib.Data
{

    [Serializable]
    public sealed class CUCoreUIDocument
    {
        public int version = 2;
        public string name = "MyMenu";
        public string target = "overlay";
        public float width = 1920f;
        public float height = 1080f;
        public int sortingOrder = 100;
        public bool closeOnEscape = true;
        public string backdrop = "game";
        public List<CUCoreUIElement> elements = new List<CUCoreUIElement>();
    }

    [Serializable]
    public sealed class CUCoreUITint
    {
        public string normal = "#FFFFFFFF";
        public string highlighted = "#B2B2B2FF";
        public string pressed = "#6C6C6CFF";
        public string disabled = "#C8C8C880";
    }

    [Serializable]
    public sealed class CUCoreUILayoutGroup
    {
        /// <summary>none, vertical, horizontal or grid.</summary>
        public string type = "none";
        /// <summary>Left, right, top, bottom.</summary>
        public float[] padding = { 0f, 0f, 0f, 0f };
        public float spacing;
        public float[] cellSize = { 100f, 100f };
        public float[] gridSpacing = { 0f, 0f };
        public int columns;
        public string childAlign = "TopLeft";
        public bool controlWidth = true;
        public bool controlHeight;
        public bool expandWidth = true;
        public bool expandHeight;
    }

    [Serializable]
    public sealed class CUCoreUILayoutElement
    {
        public bool ignore;
        public float preferredWidth = -1f;
        public float preferredHeight = -1f;
        public float flexibleWidth = -1f;
        public float flexibleHeight = -1f;
    }

    [Serializable]
    public sealed class CUCoreUITooltip
    {
        public string title = "";
        public string desc = "";
        public string titleLocaleKey = "";
        public string descLocaleKey = "";
    }

    [Serializable]
    public sealed class CUCoreUIElement
    {
        public string id;
        public string name;
        /// <summary>group, panel, image, text, button, toggle, slider, dropdown, input or scroll.</summary>
        public string type = "group";
        public bool active = true;

        public float[] anchorMin = { 0.5f, 0.5f };
        public float[] anchorMax = { 0.5f, 0.5f };
        public float[] pivot = { 0.5f, 0.5f };
        public float[] pos = { 0f, 0f };
        public float[] size = { 200f, 100f };
        public float[] scale = { 1f, 1f };
        public float rotation;
        /// <summary>CanvasGroup alpha (0-1)</summary>
        public float opacity = 1f;

        public string sprite = "";
        /// <summary>simple, sliced, tiled or filled.</summary>
        public string imageType = "sliced";
        public string color = "#FFFFFFFF";
        public float ppuMultiplier = 1f;
        public bool preserveAspect;
        public string fillMethod = "horizontal";
        public float fillAmount = 1f;
        public bool raycast = true;
        /// <summary>Custom image border left, bottom, right, top (source pixels).</summary>
        public float[] spriteBorder = { 0f, 0f, 0f, 0f };
        public float spritePpu = 100f;

        public string text = "";
        public string localeKey = "";
        /// <summary>pix (Retro GamingPix), sdf (Retro Gaming SDF) or liberation.</summary>
        public string font = "pix";
        public float fontSize = 20f;
        public string textColor = "#FFFFFFFF";
        public string align = "Center";
        public bool autoSize;
        public float minFontSize = 10f;
        public float maxFontSize = 20f;
        public bool wrap = true;
        public string overflow = "overflow";
        public float lineSpacing;
        /// <summary>Left, right, top, bottom.</summary>
        public float[] textPadding = { 0f, 0f, 0f, 0f };

        public bool interactable = true;
        public CUCoreUITint tint = new CUCoreUITint();
        public string onClick = "";
        public string action = "";
        public string onValueChanged = "";
        public string onSubmit = "";
        public string icon = "";
        public float[] iconSize = { 60f, 60f };
        public string iconColor = "#FFFFFFFF";
        public string tabGroup = "";
        public string tabPage = "";
        public bool tabSelected;
        public string selectedSprite = "";

        public bool isOn;
        public string boxSide = "right";
        public float boxSize = 32.4f;
        public string boxSprite = "uiBlockNano";
        public string boxColor = "#FFFFFFFF";
        public string checkSprite = "whitesquare";
        public float checkSize = 20f;
        public string checkColor = "#FFFFFFFF";
        public string toggleGroup = "";

        public float min;
        public float max = 1f;
        public float value = 0.5f;
        public bool wholeNumbers;
        public string trackSprite = "uiBlockNano";
        public string trackColor = "#939393FF";
        public string fillSprite = "uiBlockNano";
        public string fillColor = "#FFFFFFFF";
        public string handleSprite = "whitesquare";
        public string handleColor = "#FFFFFFFF";
        public float handleWidth = 20f;
        public string valueFormat = "0.##";
        public string valueLabel = "";

        public string[] options = new string[0];
        public int optionIndex;
        public string arrowSprite = "statusarrow";
        public float itemHeight = 50f;
        public float listHeight = 193.4f;
        public string listColor = "#FFFFFFFF";
        public string itemColor = "#FFFFFFFF";

        public string placeholder = "";
        public string placeholderColor = "#FFFFFF80";
        public string contentType = "standard";
        public int characterLimit;

        public bool vertical = true;
        public bool horizontal;
        public bool scrollbar = true;
        public float scrollbarWidth = 20f;
        public string scrollbarColor = "#6A6A6AFF";
        public string scrollHandleColor = "#FFFFFFFF";
        public float scrollSensitivity = 30f;
        /// <summary>Left, right, top, bottom.</summary>
        public float[] viewportPadding = { 0f, 0f, 0f, 0f };

        public CUCoreUILayoutGroup layout = new CUCoreUILayoutGroup();
        public string fitWidth = "none";
        public string fitHeight = "none";
        public CUCoreUILayoutElement layoutElement = new CUCoreUILayoutElement();
        public bool clip;

        public CUCoreUITooltip tooltip = new CUCoreUITooltip();
        public string drag = "";
        public bool template;
        public int previewCount = 3;
        public bool expose;

        public List<CUCoreUIElement> children = new List<CUCoreUIElement>();
    }
}
