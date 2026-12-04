using System;
using System.Collections.Generic;
using UnityEngine;
#if CAMPUS_SUNBOX_AVATAR
using Sunbox.Avatars;
#endif

namespace CampusCommons.TeamShop
{
    public enum StyleShopCategory { Top, Bottom, Hat, Glasses, Shoes, Effect }

    public sealed class StyleShopItem
    {
        public readonly string Id;
        public readonly string Name;
        public readonly StyleShopCategory Category;
        public readonly bool Available;
#if CAMPUS_SUNBOX_AVATAR
        public readonly ClothingItem Clothing;
        public StyleShopItem(string id, string name, StyleShopCategory category, ClothingItem clothing)
        { Id = id; Name = name; Category = category; Clothing = clothing; Available = clothing != null; }
#endif
        public StyleShopItem(string id, string name, StyleShopCategory category, bool available)
        { Id = id; Name = name; Category = category; Available = available; }
    }

    /// <summary>
    /// Up to four real Sunbox clothing items in each category, not placeholders.
    /// Keep the old item IDs/order stable for previously acquired local test items.
    /// Only items supporting BOTH male and female avatars are listed; this avoids
    /// purchases disappearing or becoming unequippable after a gender change.
    /// Shorter Sunbox categories (e.g. only two hats) display only that many.
    /// Four separate lightweight cosmetics live alongside the clothing list.
    /// </summary>
    public static class StyleShopCatalog
    {
        public const int MaxPerCategory = 4;
        // Optional exact ClothingItem.Name preferences; empty -> sorted selection.
        public static readonly string[] PreferredTops    = { "", "", "", "" };
        public static readonly string[] PreferredBottoms = { "", "", "", "" };
        public static readonly string[] PreferredHats    = { "", "", "", "" };
        public static readonly string[] PreferredGlasses = { "", "", "", "" };
        public static readonly string[] PreferredShoes   = { "", "", "", "" };

        public static List<StyleShopItem> Build(Transform playerModel)
        {
            var output = new List<StyleShopItem>(24);
#if CAMPUS_SUNBOX_AVATAR
            AvatarCustomization avatar = playerModel != null
                ? playerModel.GetComponentInChildren<AvatarCustomization>(true)
                : null;
            AddClothing(output, avatar, StyleShopCategory.Top, SlotType.Top, PreferredTops);
            AddClothing(output, avatar, StyleShopCategory.Bottom, SlotType.Bottom, PreferredBottoms);
            AddClothing(output, avatar, StyleShopCategory.Hat, SlotType.Hat, PreferredHats);
            AddClothing(output, avatar, StyleShopCategory.Glasses, SlotType.Glasses, PreferredGlasses);
            AddClothing(output, avatar, StyleShopCategory.Shoes, SlotType.Shoes, PreferredShoes);
#endif
            output.Add(new StyleShopItem("fx:cyan_orbits", "별빛 파티클 이펙트", StyleShopCategory.Effect, true));
            output.Add(new StyleShopItem("fx:violet_stars", "하트/반짝이 이펙트", StyleShopCategory.Effect, true));
            output.Add(new StyleShopItem("fx:golden_halo", "발자국/잔광 이펙트", StyleShopCategory.Effect, true));
            output.Add(new StyleShopItem("fx:silver_sparks", "비눗방울 이펙트", StyleShopCategory.Effect, true));
            return output;
        }

#if CAMPUS_SUNBOX_AVATAR
        private static void AddClothing(List<StyleShopItem> output,
            AvatarCustomization avatar, StyleShopCategory category,
            SlotType slot, string[] preferredNames)
        {
            var items = new List<ClothingItem>();
            if (avatar != null && avatar.AvatarReferences != null &&
                avatar.AvatarReferences.AvailableClothingItems != null)
            {
                foreach (var item in avatar.AvatarReferences.AvailableClothingItems)
                {
                    if (item == null || item.IsEmpty || item.SlotType != slot ||
                        string.IsNullOrWhiteSpace(item.Name)) continue;
                    if (item.MaleMesh == null || item.FemaleMesh == null) continue;
                    // Retire duplicate starter-outfit items from the test shop.
                    // Never add substitute/fake items to meet the 4-item limit.
                    if ((category == StyleShopCategory.Top &&
                         string.Equals(item.Name, "TShirt", StringComparison.OrdinalIgnoreCase)) ||
                        (category == StyleShopCategory.Bottom &&
                         string.Equals(item.Name, "Cargo Shorts", StringComparison.OrdinalIgnoreCase)) ||
                        (category == StyleShopCategory.Shoes &&
                         string.Equals(item.Name, "Basketball Shoes", StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (items.Exists(x => string.Equals(x.Name, item.Name, StringComparison.Ordinal)))
                        continue;
                    items.Add(item);
                }
            }
            items.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name));
            var chosen = new List<ClothingItem>();
            for (int i = 0; i < MaxPerCategory; i++)
            {
                ClothingItem candidate;
                string wanted = preferredNames != null && i < preferredNames.Length
                    ? preferredNames[i] : "";
                if (!string.IsNullOrWhiteSpace(wanted))
                    candidate = items.Find(x => string.Equals(x.Name, wanted, StringComparison.Ordinal));
                else
                    candidate = items.Find(x => !chosen.Contains(x) &&
                        !NamedInPreferences(preferredNames, x.Name));

                // No phantom "missing product" slots: a two-hat catalogue shows two hats.
                if (candidate == null || chosen.Contains(candidate)) continue;
                chosen.Add(candidate);
                output.Add(new StyleShopItem("clothing:" + category + ":" + candidate.Name,
                    candidate.Name, category, candidate));
            }
        }

        private static bool NamedInPreferences(string[] preferences, string name)
        {
            if (preferences == null) return false;
            foreach (string value in preferences)
                if (!string.IsNullOrEmpty(value) && string.Equals(value, name, StringComparison.Ordinal))
                    return true;
            return false;
        }
#endif
    }
}
