using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR && CAMPUS_SUNBOX_AVATAR
using UnityEditor;
#endif

namespace CampusCommons.TeamShop
{
    /// <summary>
    /// Per-item shop/inventory previews. Loads the exact PNG from
    /// Assets/Resources/TeamShop/Icons (Resources path: TeamShop/Icons).
    /// If an effect PNG has not been imported, draws a distinct, lightweight
    /// temporary effect icon in memory rather than leaving the slot blank.
    /// No generic clothing category icons are used.
    /// </summary>
    public static class StyleShopIcons
    {
        private const string ResourcePrefix = "TeamShop/Icons/";
        private const int Size = 128;
        private static readonly Dictionary<string, Texture> Cache =
            new Dictionary<string, Texture>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissingPngReported =
            new HashSet<string>(StringComparer.Ordinal);

        public static string FileStem(StyleShopItem item)
        {
            if (item == null) return "shop_none";
            uint value = 2166136261u;
            byte[] bytes = Encoding.UTF8.GetBytes(item.Id ?? "");
            unchecked
            {
                foreach (byte b in bytes)
                {
                    value ^= b;
                    value *= 16777619u;
                }
            }
            return "shop_" + item.Category.ToString().ToLowerInvariant() +
                "_" + value.ToString("x8");
        }

        public static Texture Get(StyleShopItem item)
        {
            if (item == null) return null;
            string stem = FileStem(item);
            Texture cached;
            if (Cache.TryGetValue(stem, out cached) && cached != null)
                return cached;

            // Always display the supplied starter outfit badge for first-login
            // top/bottom/shoes slots. This is a separate free item and never
            // changes any purchased clothing or effect icon mappings.
            if ((item.Id ?? "").StartsWith("starter:", StringComparison.Ordinal))
            {
                string starterStem = item.Category == StyleShopCategory.Top
                    ? "starter_top" : item.Category == StyleShopCategory.Bottom
                    ? "starter_bottom" : item.Category == StyleShopCategory.Shoes
                    ? "starter_shoes" : null;
                if (starterStem != null)
                {
                    Texture2D starter = Resources.Load<Texture2D>(
                        "TeamShop/StarterIcons/" + starterStem);
                    if (starter == null)
                    {
                        Sprite sprite = Resources.Load<Sprite>(
                            "TeamShop/StarterIcons/" + starterStem);
                        if (sprite != null) starter = sprite.texture;
                    }
                    if (starter != null)
                    {
                        Cache[stem] = starter;
                        return starter;
                    }
                }
            }

            // Hand-designed item-specific clothing artwork takes priority over
            // old exported Sunbox grayscale thumbnails. No category silhouettes.
            // The names are matched against the real clothing catalogue; these
            // PNGs do not add or change any purchasable items.
            string customIcon = CustomClothingIconStem(item);
            if (!string.IsNullOrEmpty(customIcon))
            {
                const string CustomRoot = "TeamShop/CustomIcons/";
                Texture2D artwork = Resources.Load<Texture2D>(CustomRoot + customIcon);
                if (artwork == null)
                {
                    Sprite sprite = Resources.Load<Sprite>(CustomRoot + customIcon);
                    if (sprite != null) artwork = sprite.texture;
                }
                if (artwork != null)
                {
                    Cache[stem] = artwork;
                    return artwork;
                }
            }

            // Import PNGs as Texture Type=Default or Sprite (2D and UI).
            // Both provide an underlying Texture2D accessible through Resources.
            Texture2D png = Resources.Load<Texture2D>(ResourcePrefix + stem);
            if (png == null)
            {
                // Important: Sprite (2D and UI) import can expose the Sprite
                // rather than the Texture2D as the main Resources asset.
                Sprite sprite = Resources.Load<Sprite>(ResourcePrefix + stem);
                if (sprite != null) png = sprite.texture;
            }
            if (png != null)
            {
                Cache[stem] = png;
                return png;
            }

            if (item.Category == StyleShopCategory.Effect)
            {
                int index = EffectIndex(item.Id);
                if (index >= 0)
                {
                    Texture2D temporary = MakeEffectIcon(index);
                    if (temporary != null)
                    {
                        Cache[stem] = temporary;
                        if (MissingPngReported.Add(stem))
                            Debug.LogWarning("[CampusCommons SHOP] 특수효과 PNG를 찾지 못해 임시 아이콘 표시: " +
                                "Assets/Resources/TeamShop/Icons/" + stem + ".png");
                        return temporary;
                    }
                }
            }

#if UNITY_EDITOR && CAMPUS_SUNBOX_AVATAR
            // Clothing gets only its genuine Sunbox mesh preview (no category icon).
            if (item.Clothing != null)
            {
                UnityEngine.Object model = item.Clothing.MaleMesh as UnityEngine.Object;
                if (model == null)
                    model = item.Clothing.FemaleMesh as UnityEngine.Object;
                if (model != null)
                {
                    Texture2D preview = AssetPreview.GetAssetPreview(model);
                    if (preview != null) return preview;
                }
            }
#endif
            return null;
        }

        public static void Draw(Rect rect, StyleShopItem item)
        {
            Texture tex = Get(item);
            if (tex != null)
                GUI.DrawTexture(rect, tex, ScaleMode.ScaleToFit, true);
        }

        // Lookup by verified clothing names, never by slot/order; the catalogue
        // sorts actual Sunbox objects dynamically and may have fewer than four.
        // Non-matching items retain their existing exact Sunbox mesh previews.
        private static string CustomClothingIconStem(StyleShopItem item)
        {
            if (item == null || item.Category == StyleShopCategory.Effect)
                return null;
            string name = (item.Name ?? "").Trim().ToLowerInvariant()
                .Replace(" ", "").Replace("-", "").Replace("_", "");
            switch (item.Category)
            {
                case StyleShopCategory.Top:
                    switch (name)
                    {
                        case "blouse": return "top_blouse";
                        case "dresssleeveless": return "top_dress_sleeveless";
                        case "shirt": return "top_shirt";
                        case "tshirt": return "top_tshirt";
                    }
                    break;
                case StyleShopCategory.Bottom:
                    switch (name)
                    {
                        case "cargoshorts": return "bottom_cargo_shorts";
                        case "longskirt": return "bottom_long_skirt";
                        case "pants": return "bottom_pants";
                        case "joggers":
                        case "joggerpants":
                        case "sweatpants": return "bottom_joggers";
                        case "tracksuitpants": return "bottom_tracksuit_pants";
                    }
                    break;
                case StyleShopCategory.Hat:
                    switch (name)
                    {
                        case "baseballcap": return "hat_baseball_cap";
                        case "beanie": return "hat_beanie";
                    }
                    break;
                case StyleShopCategory.Glasses:
                    switch (name)
                    {
                        case "roundglasses": return "glasses_round";
                        case "squareglasses": return "glasses_square";
                        // Actual Sunbox item names in the current SHOP.
                        // Clear / Tinted now have different per-item artwork.
                        case "classicroundglassesclear": return "glasses_round_clear";
                        case "classicroundglassestinted": return "glasses_round_tinted";
                        case "classicsquareglassesclear": return "glasses_square_clear";
                        case "classicsquareglassestinted": return "glasses_square_tinted";
                    }
                    break;
                case StyleShopCategory.Shoes:
                    switch (name)
                    {
                        case "basketballshoes": return "shoes_basketball";
                        case "flats": return "shoes_flats";
                        case "suitshoes": return "shoes_suit";
                    }
                    break;
            }
            return null;
        }

        private static int EffectIndex(string id)
        {
            switch (id)
            {
                // Preserve original shop IDs, even though display names changed.
                case "fx:cyan_orbits": return 0;  // 별빛 파티클
                case "fx:violet_stars": return 1; // 하트/반짝이
                case "fx:golden_halo": return 2; // 발자국/잔광
                case "fx:silver_sparks": return 3; // 비눗방울
                default: return -1;
            }
        }

        // These fallback textures are used only if the corresponding PNG is missing.
        private static Texture2D MakeEffectIcon(int type)
        {
            Color[] px = new Color[Size * Size];
            switch (type)
            {
                case 0:
                    Star(px, 64f, 67f, 28f, new Color(1f, .85f, .28f, 1f));
                    Star(px, 35f, 95f, 9f, new Color(1f, .97f, .75f, 1f));
                    Star(px, 94f, 34f, 8f, new Color(1f, .97f, .75f, 1f));
                    break;
                case 1:
                    Heart(px, 64f, 67f, 31f, new Color(1f, .36f, .66f, 1f));
                    Star(px, 96f, 94f, 9f, new Color(1f, .85f, .94f, 1f));
                    Star(px, 32f, 34f, 7f, new Color(1f, .89f, .96f, 1f));
                    break;
                case 2:
                    Foot(px, 42f, 48f, 1f, new Color(.55f, .65f, 1f, 1f));
                    Foot(px, 82f, 82f, -1f, new Color(.72f, .7f, 1f, 1f));
                    break;
                default:
                    Bubble(px, 57f, 57f, 26f);
                    Bubble(px, 93f, 86f, 15f);
                    Bubble(px, 27f, 96f, 11f);
                    break;
            }

            Texture2D texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            texture.name = "CC SHOP temporary effect icon " + type;
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels(px);
            texture.Apply(false, true);
            return texture;
        }

        private static void Paint(Color[] pixels, float x, float y, Color color)
        {
            int ix = Mathf.RoundToInt(x), iy = Mathf.RoundToInt(y);
            if (ix < 0 || ix >= Size || iy < 0 || iy >= Size) return;
            int i = iy * Size + ix;
            Color dst = pixels[i];
            float newA = color.a + dst.a * (1f - color.a);
            if (newA < .001f) return;
            pixels[i] = new Color(
                (color.r * color.a + dst.r * dst.a * (1f - color.a)) / newA,
                (color.g * color.a + dst.g * dst.a * (1f - color.a)) / newA,
                (color.b * color.a + dst.b * dst.a * (1f - color.a)) / newA,
                newA);
        }

        private static void Disc(Color[] pixels, float x, float y, float radius, Color tint)
        {
            int left = Mathf.Max(0, Mathf.FloorToInt(x - radius - 2f));
            int right = Mathf.Min(Size - 1, Mathf.CeilToInt(x + radius + 2f));
            int bottom = Mathf.Max(0, Mathf.FloorToInt(y - radius - 2f));
            int top = Mathf.Min(Size - 1, Mathf.CeilToInt(y + radius + 2f));
            for (int py = bottom; py <= top; py++)
            for (int px = left; px <= right; px++)
            {
                float distance = Mathf.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                float alpha = Mathf.Clamp01(radius + .5f - distance);
                if (alpha > 0f)
                    Paint(pixels, px, py, new Color(tint.r, tint.g, tint.b, tint.a * alpha));
            }
        }

        private static void Star(Color[] pixels, float x, float y, float radius, Color tint)
        {
            Disc(pixels, x, y, radius * 1.2f,
                new Color(tint.r, tint.g, tint.b, .08f));
            // Filled five-point star from the polar silhouette.
            for (int py = Mathf.Max(0, (int)(y - radius));
                 py <= Mathf.Min(Size - 1, (int)(y + radius)); py++)
            for (int px = Mathf.Max(0, (int)(x - radius));
                 px <= Mathf.Min(Size - 1, (int)(x + radius)); px++)
            {
                float dx = px - x, dy = py - y;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Atan2(dy, dx) - Mathf.PI * .5f;
                float outline = radius * (.61f + .39f * Mathf.Cos(a * 5f));
                if (d <= outline)
                    Paint(pixels, px, py, tint);
            }
            Disc(pixels, x, y, radius * .19f, new Color(1f, 1f, 1f, .65f));
        }

        private static void Heart(Color[] pixels, float x, float y, float radius, Color tint)
        {
            Disc(pixels, x, y, radius * 1.3f,
                new Color(tint.r, tint.g, tint.b, .11f));
            for (int py = Mathf.Max(0, (int)(y - radius));
                 py <= Mathf.Min(Size - 1, (int)(y + radius)); py++)
            for (int px = Mathf.Max(0, (int)(x - radius));
                 px <= Mathf.Min(Size - 1, (int)(x + radius)); px++)
            {
                float u = (px - x) / radius * 1.25f;
                float v = (py - y) / radius * 1.25f;
                float f = u * u + v * v - 1f;
                if (f * f * f - u * u * v * v * v <= 0f)
                    Paint(pixels, px, py, tint);
            }
            Disc(pixels, x - radius * .22f, y + radius * .22f,
                radius * .10f, new Color(1f, 1f, 1f, .55f));
        }

        private static void Foot(Color[] pixels, float x, float y, float direction, Color tint)
        {
            Disc(pixels, x, y, 17f,
                new Color(tint.r, tint.g, tint.b, .12f));
            Disc(pixels, x, y - 5f, 12f, tint);
            for (int k = 0; k < 4; k++)
            {
                float dx = (k - 1.5f) * 7f;
                float dy = (k == 1 || k == 2 ? 18f : 15f);
                Disc(pixels, x + dx * direction, y + dy, 4.6f, tint);
            }
        }

        private static void Bubble(Color[] pixels, float x, float y, float r)
        {
            Color soft = new Color(.6f, .89f, 1f, .14f);
            Color ring = new Color(.64f, .93f, 1f, .87f);
            Disc(pixels, x, y, r, soft);
            for (int py = Mathf.Max(0, (int)(y - r - 2));
                 py <= Mathf.Min(Size - 1, (int)(y + r + 2)); py++)
            for (int px = Mathf.Max(0, (int)(x - r - 2));
                 px <= Mathf.Min(Size - 1, (int)(x + r + 2)); px++)
            {
                float dx = px - x, dy = py - y;
                float d = Mathf.Sqrt(dx * dx + dy * dy);
                if (Mathf.Abs(d - r + 1.5f) < 2f)
                    Paint(pixels, px, py, ring);
            }
            Disc(pixels, x - r * .36f, y + r * .39f, r * .19f,
                new Color(1f, 1f, 1f, .85f));
        }
    }
}
