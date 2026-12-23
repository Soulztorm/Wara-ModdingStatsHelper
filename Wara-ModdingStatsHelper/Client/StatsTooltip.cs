// Stats in the tooltip of weapon parts, on the weapon modding and build screens.
// Based on Modding Stats Helper by wara.
//
// The same file is used by Trader Modding and Modding Stats Helper, for SPT 4.1 and 5.0 each.
// Change it in one place, then copy it over the others.
#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
#if NET // SPT 5.0, IL2CPP
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.InteropTypes;
using SPTushonka.Reflection.Patching;
#else // SPT 4.1, Mono
using BepInEx.Bootstrap;
using SPT.Reflection.Patching;
#endif

namespace ModdingStats
{
    // Stats that are there, but would clog up the tooltip for most people
    [Flags]
    public enum EExtraStats
    {
        None = 0,
        Weight = 1,
        DurabilityBurn = 2,
        HeatAndCooling = 4,
        Malfunctions = 8,
        SightingRange = 16,
        MagazineSpeeds = 32
    }

    internal static class StatsTooltip
    {
        public const string HelperGuid = "com.moddingstatshelper.spt";
        public const string TraderModdingGuid = "com.choochoo.tradermodding";

        static ConfigEntry<bool> enabled;
        static ConfigEntry<KeyCode> switchKey;
        static ConfigEntry<EExtraStats> extraStats;

        static Action<string> logError;
        static Func<bool> someoneElseDraws;
        static bool loggedError;

        // The part under the mouse and the game's own text for it, to redo the tooltip when the key is pressed
        static ModdingSelectableItemView hovered;
        static SimpleTooltip tooltip;
        static string vanillaText;
        static bool showsPlainStats;
        static StatsTooltipKey helper;

        // someoneElse: both mods can be installed together, only one of them should do this. Asked on every hover, so the load order doesn't matter.
        public static void Init(ConfigFile config, string section, Action<string> error, Func<bool> someoneElse)
        {
            logError = error;
            someoneElseDraws = someoneElse;

            enabled = config.Bind(section, "Show stats in tooltips", true,
                "Hover a part on the weapon modding or build screen to see its stats. Parts in an open dropdown get compared to the one on the gun");
            switchKey = config.Bind(section, "Key to switch to plain stats", KeyCode.LeftControl,
                "Hold it to see a part's own stats instead of the comparison");
            extraStats = config.Bind(section, "Extra stats", EExtraStats.None,
                "Stats that are usually hidden to keep the tooltip short");

            new ShowTooltipPatch().Enable();
            new HideTooltipPatch().Enable();
        }

        // Is another mod there, with at least / below this major version?
        public static bool IsInstalled(string guid, int minMajor, int belowMajor = int.MaxValue)
        {
#if NET
            var plugins = IL2CPPChainloader.Instance.Plugins;
#else
            var plugins = Chainloader.PluginInfos;
#endif
            return plugins.TryGetValue(guid, out var info) && info.Metadata.Version.Major >= minMajor && info.Metadata.Version.Major < belowMajor;
        }

#if NET
        static T As<T>(Il2CppObjectBase o) where T : Il2CppObjectBase => o?.TryCast<T>();
#else
        static T As<T>(object o) where T : class => o as T;
#endif

        static bool PlainKeyHeld()
        {
            KeyCode key = switchKey.Value;
            return key != KeyCode.None && Input.GetKey(key) || key == KeyCode.LeftControl && Input.GetKey(KeyCode.RightControl);
        }

        static void Forget()
        {
            if (helper != null) helper.Clear();
            hovered = null;
            tooltip = null;
            vanillaText = null;
        }

        static void Guarded(Action action)
        {
            try { action(); }
            catch (Exception e)
            {
                // Once is enough, this can run every frame
                Forget();
                if (loggedError) return;
                loggedError = true;
                logError?.Invoke("Stats tooltip failed: " + e);
            }
        }

        static void OnShow(GridItemView view)
        {
            Forget();
            if (!enabled.Value) return;

            // Only the modding screens use this kind of view
            ModdingSelectableItemView partView = As<ModdingSelectableItemView>(view);
            if (partView == null || partView.Item == null || !partView.Examined || someoneElseDraws()) return;

            SimpleTooltip shown = ItemUiContext.Instance != null ? ItemUiContext.Instance.Tooltip : null;
            if (shown == null || !shown.Displayed || shown._label == null) return;

            hovered = partView;
            tooltip = shown;
            vanillaText = shown._label.text;

            if (helper == null)
                helper = shown.gameObject.AddComponent<StatsTooltipKey>();
            if (!UpdateText()) { Forget(); return; }

            // The game waits for more than half a second, too long to go through a list of parts
            ((Tooltip)tooltip).Show(new Vector2(10f, 10f), 0.1f);
        }

        internal static void CheckKey()
        {
            if (hovered == null || tooltip == null || PlainKeyHeld() == showsPlainStats) return;
            Guarded(() => UpdateText());
        }

        // false = nothing to add
        static bool UpdateText()
        {
            showsPlainStats = PlainKeyHeld();

            Item part = hovered.Item;
            // Parts in the dropdown can be selected, the ones in the slots can't
            Item onGun = null;
            if (hovered.CanSelect)
            {
                Slot slot = As<ModdingSelectableItemContext>(hovered.ItemContext)?.Slot;
                onGun = slot?.ContainedItem;
            }

            string stats = Build(part, onGun, showsPlainStats, out int rows, out int linesBelow);
            if (stats.Length == 0) return false;

            string text = vanillaText + "<br>" + gap + stats;
            helper.Fit(tooltip, text, rows, linesBelow, showsPlainStats ? statsColor : comparisonColor);
            tooltip.SetText(text);
            return true;
        }

        // ---------------------------------------------------------------- text

        // A short empty line
        const string gap = "<size=45%><br></size>";
        const string good = "#54c1ff";
        const string bad = "#e0453a";
        const string neutral = "#ffffff";
        const string comparisonColor = "#fc7b03";
        const string statsColor = "#52ffd9";

        class Stat
        {
            public string name;
            public string text;             // as the game shows it
            public bool isNumber;
            public float value;
            public int decimals;
            public string unit = "";
            public bool lessIsGood;
            public bool colored;
        }

        static string Build(Item part, Item onGun, bool plain, out int rows, out int linesBelow)
        {
            var lines = new List<(EItemAttributeId id, string name, string value, string color)>();
            Dictionary<EItemAttributeId, Stat> stats = GetStats(part);

            if (onGun == null || plain)
            {
                foreach (EItemAttributeId id in Sorted(stats.Keys))
                {
                    Stat stat = stats[id];
                    // MOA and weight are not a bonus or a penalty, only the difference to another part is
                    bool colored = stat.colored && id != EItemAttributeId.CenterOfImpact && id != EItemAttributeId.Weight;
                    lines.Add((id, stat.name, stat.isNumber ? Format(stat, stat.value, colored) : stat.text, colored ? Color(stat, stat.value) : neutral));
                }
            }
            else
            {
                Dictionary<EItemAttributeId, Stat> old = GetStats(onGun);
                foreach (EItemAttributeId id in Sorted(old.Keys.Union(stats.Keys)))
                {
                    old.TryGetValue(id, out Stat before);
                    stats.TryGetValue(id, out Stat after);
                    Stat any = after ?? before;

                    if ((before == null || before.isNumber) && (after == null || after.isNumber))
                    {
                        // The game leaves out stats that are zero
                        float change = (after?.value ?? 0f) - (before?.value ?? 0f);
                        any.decimals = Math.Max(before?.decimals ?? 0, after?.decimals ?? 0);
                        if (Math.Abs(change) >= 0.5f * Mathf.Pow(10f, -any.decimals))
                            lines.Add((id, any.name, Format(any, change, true), any.colored ? Color(any, change) : neutral));
                    }
                    else if (before?.text != after?.text)
                        lines.Add((id, any.name, (before?.text ?? "-") + " → " + (after?.text ?? "-"), neutral));
                }
            }

            rows = lines.Count;
            linesBelow = 0;
            if (rows == 0 && onGun == null)
                return "";

            var text = new StringBuilder();
            if (rows == 0)
                text.Append(plain ? "<color=#9a9a9a>NONE</color>" : "<color=#39ff2b>SAME STATS</color>");
            else
            {
                // All values start behind the longest name
                float column = lines.Max(line => tooltip._label.GetPreferredValues(line.name + ":").x) + 0.8f * tooltip._label.fontSize;
                string pos = column.ToString("0.#", CultureInfo.InvariantCulture);
                text.Append("<line-height=120%>").Append(string.Join("<br>", lines.Select(line =>
                    $"<color={NameColor(line.id)}>{line.name}:</color><pos={pos}><color={line.color}>{line.value}</color>"))).Append("</line-height>");
            }

            // What it shows right now, and the key for the other one
            if (onGun != null)
            {
                string key = switchKey.Value == KeyCode.LeftControl ? "CTRL" : switchKey.Value.ToString().ToUpperInvariant();
                // Both words stay where they are, the active one lights up
                text.Append($"<br>{gap}{gap}<size=80%>{Mode("COMPARISON", comparisonColor, !plain)}");
                if (switchKey.Value != KeyCode.None)
                    text.Append($"<color=#5c5c5c>  /  </color>{Mode("STATS", statsColor, plain)}<color=#8a8a8a>    {key}</color>");
                text.Append("</size>");
                linesBelow = 3;
            }
            return text.ToString();
        }

        static readonly EItemAttributeId[] first =
        {
            EItemAttributeId.Recoil, EItemAttributeId.Ergonomics, EItemAttributeId.Accuracy, EItemAttributeId.CenterOfImpact
        };

        // Always the same order, so the lines don't jump around when switching with the key
        static IEnumerable<EItemAttributeId> Sorted(IEnumerable<EItemAttributeId> ids)
        {
            return ids.OrderBy(id => Array.IndexOf(first, id) is var i && i >= 0 ? i : first.Length).ThenBy(id => id);
        }

        // The same colors Trader Modding uses for its price tags and sorting
        static string NameColor(EItemAttributeId id)
        {
            switch (id)
            {
                case EItemAttributeId.Recoil: return "#c58bff";
                case EItemAttributeId.Ergonomics: return "#ffb347";
                case EItemAttributeId.Weight: return "#ffffff";
                case EItemAttributeId.Accuracy:
                case EItemAttributeId.CenterOfImpact: return "#7fd88f";
                default: return "#b8b8b8";
            }
        }

        static string Mode(string name, string color, bool active)
        {
            return active ? $"<b><color={color}>{name}</color></b>" : $"<color=#5c5c5c>{name}</color>";
        }

        static string Color(Stat stat, float value)
        {
            return value == 0f ? neutral : value < 0f == stat.lessIsGood ? good : bad;
        }

        static string Format(Stat stat, float value, bool sign)
        {
            return (sign && value > 0f ? "+" : "") + value.ToString("0." + new string('#', stat.decimals), CultureInfo.InvariantCulture) + stat.unit;
        }

        static readonly Regex tags = new Regex("<[^>]*>");
        static readonly Regex number = new Regex(@"^\s*([-+]?\d+(?:[.,](\d+))?)(\D*)$");

        static Dictionary<EItemAttributeId, Stat> GetStats(Item item)
        {
            var stats = new Dictionary<EItemAttributeId, Stat>();
            if (item.Attributes != null)
                foreach (ItemAttribute attribute in item.Attributes)
                {
                    if (attribute?.Id == null || !Enum.TryParse(attribute.Id.ToString(), out EItemAttributeId id) || !IsWanted(id) || stats.ContainsKey(id))
                        continue;
                    if (attribute.Base == null || attribute.StringValue == null || attribute.Base.Invoke() == 0f)
                        continue;

                    // What the game shows is what gets compared: the raw values are fractions for some stats, percents for others
                    string text = tags.Replace(attribute.StringValue.Invoke() ?? "", "").Trim();
                    if (text.Length == 0) continue;

                    Match match = number.Match(text);
                    stats[id] = new Stat
                    {
                        name = attribute.DisplayName.Trim(),
                        text = text,
                        isNumber = match.Success,
                        value = match.Success ? float.Parse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture) : 0f,
                        decimals = match.Success ? Math.Min(match.Groups[2].Length, 2) : 0,
                        unit = match.Success ? match.Groups[3].Value.TrimEnd().Replace(" %", "%") : "", // with and without space, depending on the stat
                        lessIsGood = attribute.LessIsGood,
                        // The game leaves the accuracy of barrels white, but it's what you compare barrels for
                        colored = attribute.LabelVariations == EItemAttributeLabelVariations.Colored || id == EItemAttributeId.CenterOfImpact
                    };

                    // The game calls this one accuracy as well, but it's not the same as the accuracy bonus in percent
                    if (id == EItemAttributeId.CenterOfImpact && stats[id].unit.Trim().Length > 0)
                    {
                        stats[id].name = stats[id].unit.Trim();
                        stats[id].unit = "";
                    }
                    // Percent of the weapon's muzzle velocity, the game just doesn't show the unit
                    if (id == EItemAttributeId.Velocity && stats[id].isNumber && stats[id].unit.Length == 0)
                        stats[id].unit = "%";
                }

            // Not one of the attributes
            if (extraStats.Value.HasFlag(EExtraStats.Weight) && item.Template != null)
                stats[EItemAttributeId.Weight] = new Stat { name = "WEIGHT".Localized(), isNumber = true, value = item.Template.Weight, decimals = 2, unit = "kg", lessIsGood = true, colored = true };
            return stats;
        }

        static bool IsWanted(EItemAttributeId id)
        {
            switch (id)
            {
                case EItemAttributeId.CompatibleWith:
                case EItemAttributeId.Weight:
                case EItemAttributeId.Size:
                case EItemAttributeId.RaidModdable:
                case EItemAttributeId.OpticCrate:
                case EItemAttributeId.LimitedDiscard:
                case EItemAttributeId.SingleFireRate:
                case EItemAttributeId.FireRate:
                    return false;
                case EItemAttributeId.DurabilityBurn:
                    return extraStats.Value.HasFlag(EExtraStats.DurabilityBurn);
                case EItemAttributeId.HeatFactor:
                case EItemAttributeId.CoolFactor:
                    return extraStats.Value.HasFlag(EExtraStats.HeatAndCooling);
                case EItemAttributeId.MalfFeedChance:
                case EItemAttributeId.MalfMisfireChance:
                    return extraStats.Value.HasFlag(EExtraStats.Malfunctions);
                case EItemAttributeId.SightingRange:
                    return extraStats.Value.HasFlag(EExtraStats.SightingRange);
                case EItemAttributeId.LoadUnloadSpeed:
                case EItemAttributeId.CheckTimeSpeed:
                case EItemAttributeId.MinCheckLevel:
                    return extraStats.Value.HasFlag(EExtraStats.MagazineSpeeds);
                default:
                    return true;
            }
        }

        // ---------------------------------------------------------------- patches

        class ShowTooltipPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(GridItemView), nameof(GridItemView.ShowTooltip));

            [PatchPostfix]
            static void Postfix(GridItemView __instance) => Guarded(() => OnShow(__instance));
        }

        class HideTooltipPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(GridItemView), nameof(GridItemView.HideTooltip));

            [PatchPostfix]
            static void Postfix() => Forget();
        }
    }

    // Sits on the game's tooltip, so it only runs while that is visible
    internal class StatsTooltipKey : MonoBehaviour
    {
#if NET
        public StatsTooltipKey(IntPtr pointer) : base(pointer) { }
#endif
        readonly List<Image> dividers = new List<Image>();
        TextMeshProUGUI label;
        LayoutElement labelSize;
        int rows;
        int linesBelow;
        Color footerColor;

        void Update() => StatsTooltip.CheckKey();

        internal void Clear()
        {
            label = null;
            if (labelSize != null) labelSize.enabled = false;
            foreach (Image divider in dividers)
                if (divider != null) divider.gameObject.SetActive(false);
        }

        // Call before setting the text
#if NET
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
#endif
        internal void Fit(SimpleTooltip tooltip, string text, int rowCount, int below, string modeColor)
        {
            Clear();
            label = tooltip._label;
            rows = rowCount;
            linesBelow = below;
            ColorUtility.TryParseHtmlString(modeColor, out footerColor);
            footerColor.a = 0.6f;

            // When a long name wraps, the game makes the tooltip as wide as it can get, even if the wrapped text is a lot narrower
            LayoutElement limit = tooltip.GetComponent<LayoutElement>();
            if (limit == null || limit.preferredWidth <= 0f) return;
            LayoutGroup box = label.transform.parent.GetComponent<LayoutGroup>();
            float max = limit.preferredWidth - (box != null ? box.padding.horizontal : 0);
            if (max <= 0f || label.GetPreferredValues(text).x <= max) return;

            if (labelSize == null)
                labelSize = label.gameObject.AddComponent<LayoutElement>();
            labelSize.preferredWidth = Mathf.Min(max, Mathf.Ceil(label.GetPreferredValues(text, max, 10000f).x) + 1f);
            labelSize.enabled = true;
        }

        // The tooltip gets its size after the text is set, so this follows it
        void LateUpdate()
        {
            if (label == null) return;

            TMP_TextInfo info = label.textInfo;
            int count = Mathf.Max(rows, 1); // "Same stats" is one line as well
            int first = info.lineCount - linesBelow - count;
            if (first < 0) return;

            for (int i = 0; i < count - 1; i++)
                Place(i, info.lineInfo[first + i].descender, info.lineInfo[first + i + 1].ascender, new Color(1f, 1f, 1f, 0.12f));
            if (linesBelow > 0)
                Place(count - 1, info.lineInfo[first + count - 1].descender, info.lineInfo[info.lineCount - 1].ascender, footerColor);
        }

#if NET
        [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
#endif
        void Place(int index, float above, float below, Color color)
        {
            if (index == dividers.Count)
            {
                Image line = new GameObject("StatsDivider").AddComponent<Image>();
                line.raycastTarget = false;
                line.rectTransform.SetParent(label.transform, false);
                dividers.Add(line);
            }

            Bounds bounds = label.textBounds;
            RectTransform divider = dividers[index].rectTransform;
            divider.sizeDelta = new Vector2(bounds.size.x, 1f);
            divider.localPosition = new Vector3(bounds.center.x, (above + below) / 2f, 0f);
            dividers[index].color = color;
            dividers[index].gameObject.SetActive(true);
        }
    }
}
