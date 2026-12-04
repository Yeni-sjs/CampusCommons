using System;
using UnityEngine;
using CampusCommons.GrandLibrary;
using CampusCommons.TeamProgression;
using CampusCommons.TeamShop;

/// <summary>
/// Seven inventory tabs: level FX, shop FX, top, bottom, hat, shoes, glasses.
/// Every tab retains the 3x4 slot grid and full-body preview.
/// Starter top/bottom/shoes appear as non-purchased items; right-click
/// restores the actual starting clothing through the existing appearance save.
/// Original level effects and shop equipped-state systems remain unchanged.
/// </summary>
[DefaultExecutionOrder(-50)]
public class LibraryInventoryUI : MonoBehaviour
{
    public bool IsOpen { get; private set; }

    // Kept solely for team InventoryIntegrationChecks compatibility.
    // It is no longer bound to keyboard keys and is never drawn on screen.
    public int SelectedHotbar { get; private set; }

    private const int Columns = 3;
    private const int Rows = 4;
    private const int SlotCount = Columns * Rows;

    private enum InventoryTab
    {
        LevelEffects, ShopEffects, Top, Bottom, Hat, Shoes, Glasses
    }
    private InventoryTab currentTab = InventoryTab.LevelEffects;

    private Player player;
    private LibraryAvatarPreview preview;
    private GUIStyle itemStyle;
    private GUIStyle equippedStyle;
    private GUIStyle hintStyle;
    private GUIStyle levelBadgeStyle;
    private GUIStyle slotNameStyle;
    private GUIStyle equippedBadgeStyle;

    // Each reward image is imported as a separate Sprite (Single), not a 4x3 sprite sheet.
    // Asset directory: Assets/Resources/TeamProgression/RewardIcons/
    private const string IconResourceDirectory = "TeamProgression/RewardIcons";
    private static readonly string[] IconNames =
    {
        "lv05_magic_circle", "lv06_magic_bracelet", "lv07_teal_particles",
        "lv08_afterimage", "lv09_floating_crystals", "lv10_mascot_cape",
        "lv11_cape_emblem", "lv12_star_sigils", "lv13_golden_particles",
        "lv14_small_wings", "lv15_final_wings"
    };

    private readonly Sprite[] rewardIcons =
        new Sprite[CosmeticEquipmentState.RewardCount];
    private bool iconsLoaded;

    public bool CanUseInput =>
        isActiveAndEnabled && player != null && player.CanUseInventory &&
        (StyleShopRuntime.Instance == null || !StyleShopRuntime.Instance.IsOpen);

    public bool OwnsInput => IsOpen && CanUseInput;

    private void Awake()
    {
        player = GetComponent<Player>();
        preview = GetComponent<LibraryAvatarPreview>();
    }

    public void SetOpen(bool open)
    {
        bool wasOpen = IsOpen;
        IsOpen = open && CanUseInput;
        // The original level rewards stay the default opening tab.
        if (IsOpen && !wasOpen)
            currentTab = InventoryTab.LevelEffects;
        if (preview == null)
            preview = GetComponent<LibraryAvatarPreview>();
        if (preview != null)
            preview.SetInventoryVisible(IsOpen);
    }

    private void Update()
    {
        if (!CanUseInput)
        {
            if (IsOpen) SetOpen(false);
            return;
        }

        if (Input.GetKeyDown(KeyCode.I)) SetOpen(!IsOpen);

        if (IsOpen && Input.GetKeyDown(KeyCode.Escape))
            SetOpen(false);
    }

    private void LateUpdate()
    {
        if (IsOpen && !CanUseInput) SetOpen(false);
    }

    private void OnDisable()
    {
        SetOpen(false);
    }

    // Compatibility API: existing editor tests still invoke this method.
    public void SelectHotbar(int index)
    {
        if (!CanUseInput || index < 0 || index >= 5) return;
        SelectedHotbar = index;
    }

    private void EnsureRewardIcons()
    {
        if (iconsLoaded) return;
        iconsLoaded = true;

        // Loading once from Resources avoids per-frame allocations in OnGUI.
        // OrdinalIgnoreCase helps if a filename differs in capitalization.
        Sprite[] sprites = Resources.LoadAll<Sprite>(IconResourceDirectory);
        foreach (Sprite sprite in sprites)
        {
            if (sprite == null) continue;
            for (int i = 0; i < IconNames.Length; i++)
            {
                if (string.Equals(sprite.name, IconNames[i],
                    StringComparison.OrdinalIgnoreCase))
                {
                    rewardIcons[i] = sprite;
                    break;
                }
            }
        }

        int missing = 0;
        for (int i = 0; i < rewardIcons.Length; i++)
        {
            if (rewardIcons[i] == null) missing++;
        }
        if (missing != 0)
        {
            Debug.LogWarning(
                "[CampusCommons] " + missing + " level-reward icons are missing. " +
                "Check Sprite (2D and UI) / Single, names, and Assets/Resources/" +
                IconResourceDirectory + "/. Missing icons fall back to text.");
        }
    }

    // Handles an individually sliced Sprite, preserving its UV crop and alpha.
    private static void DrawRewardIcon(Rect rect, Sprite sprite)
    {
        if (sprite == null || sprite.texture == null) return;

        Texture2D texture = sprite.texture;
        Rect r = sprite.rect;
        Rect uv = new Rect(r.x / texture.width, r.y / texture.height,
            r.width / texture.width, r.height / texture.height);
        GUI.DrawTextureWithTexCoords(rect, texture, uv, true);
    }

    private void EnsureStyles()
    {
        if (itemStyle != null) return;

        itemStyle = new GUIStyle(GUI.skin.label);
        itemStyle.alignment = TextAnchor.MiddleCenter;
        itemStyle.wordWrap = true;
        itemStyle.fontSize = 10;
        itemStyle.normal.textColor = Color.white;

        slotNameStyle = new GUIStyle(itemStyle);
        slotNameStyle.alignment = TextAnchor.UpperCenter;
        slotNameStyle.fontSize = 10;
        slotNameStyle.wordWrap = true;
        slotNameStyle.clipping = TextClipping.Clip;

        equippedStyle = new GUIStyle(itemStyle);
        equippedStyle.fontSize = 10;
        equippedStyle.normal.textColor = new Color(0.62f, 1f, 0.7f);

        equippedBadgeStyle = new GUIStyle(GUI.skin.label);
        equippedBadgeStyle.alignment = TextAnchor.MiddleCenter;
        equippedBadgeStyle.fontSize = 9;
        equippedBadgeStyle.fontStyle = FontStyle.Bold;
        equippedBadgeStyle.normal.textColor = new Color(0.85f, 1f, 0.9f);

        hintStyle = new GUIStyle(GUI.skin.label);
        hintStyle.fontSize = 11;
        hintStyle.alignment = TextAnchor.MiddleLeft;
        hintStyle.normal.textColor = new Color(0.88f, 0.88f, 0.91f);
        hintStyle.wordWrap = true;

        levelBadgeStyle = new GUIStyle(GUI.skin.label);
        levelBadgeStyle.alignment = TextAnchor.UpperLeft;
        levelBadgeStyle.fontSize = 10;
        levelBadgeStyle.fontStyle = FontStyle.Bold;
        levelBadgeStyle.normal.textColor = new Color(1f, 0.93f, 0.62f);
    }

    private void OnGUI()
    {
        if (!CanUseInput || !IsOpen) return;
        EnsureStyles();
        EnsureRewardIcons();
        DrawInventory();
    }

    private void DrawTabButton(Rect area, InventoryTab tab, string label)
    {
        Color original = GUI.backgroundColor;
        GUI.backgroundColor = currentTab == tab
            ? new Color(0.42f, 0.74f, 0.98f)
            : new Color(0.68f, 0.68f, 0.68f);
        if (GUI.Button(area, label))
            currentTab = tab;
        GUI.backgroundColor = original;
    }

    private static string StyleShopLabel(StyleShopCategory category)
    {
        switch (category)
        {
            case StyleShopCategory.Top: return "상의";
            case StyleShopCategory.Bottom: return "하의";
            case StyleShopCategory.Hat: return "모자";
            case StyleShopCategory.Glasses: return "안경";
            case StyleShopCategory.Shoes: return "신발";
            default: return "특수효과";
        }
    }

    private static string InventoryItemName(StyleShopItem item)
    {
        if (item == null || string.IsNullOrEmpty(item.Name)) return "";
        string name = item.Name.Trim();
        // Short readable ENGLISH labels fit within the 3x4 slots.
        // The exact English Sunbox item name appears above the grid on hover.
        if (item.Category != StyleShopCategory.Effect)
        {
            switch (name)
            {
                case "Classic Round Glasses Clear": return "Round\nClear";
                case "Classic Round Glasses Tinted": return "Round\nTinted";
                case "Classic Square Glasses Clear": return "Square\nClear";
                case "Classic Square Glasses Tinted": return "Square\nTinted";
                case "Tracksuit Pants": return "Tracksuit\nPants";
                case "Dress Sleeveless": return "Sleeveless\nDress";
                case "Baseball Cap": return "Baseball\nCap";
                case "Starter Bottom": return "Starter\nBottom";
                case "Starter Shoes": return "Starter\nShoes";
            }
        }
        if (item.Category == StyleShopCategory.Effect)
        {
            name = name.Replace(" 파티클 이펙트", " 파티클");
            name = name.Replace("/반짝이 이펙트", "/반짝이");
            name = name.Replace("/잔광 이펙트", "/잔광");
            name = name.Replace(" 이펙트", "");
        }
        return name;
    }

    private static StyleShopCategory ShopCategory(InventoryTab tab)
    {
        switch (tab)
        {
            case InventoryTab.Top: return StyleShopCategory.Top;
            case InventoryTab.Bottom: return StyleShopCategory.Bottom;
            case InventoryTab.Hat: return StyleShopCategory.Hat;
            case InventoryTab.Shoes: return StyleShopCategory.Shoes;
            case InventoryTab.Glasses: return StyleShopCategory.Glasses;
            default: return StyleShopCategory.Effect;
        }
    }

    private static string TabHeader(InventoryTab tab)
    {
        switch (tab)
        {
            case InventoryTab.LevelEffects: return "LEVEL EFFECTS";
            case InventoryTab.ShopEffects: return "SHOP EFFECTS";
            case InventoryTab.Top: return "SHOP / 상의";
            case InventoryTab.Bottom: return "SHOP / 하의";
            case InventoryTab.Hat: return "SHOP / 모자";
            case InventoryTab.Shoes: return "SHOP / 신발";
            default: return "SHOP / 안경";
        }
    }

    private void DrawEquippedBadge(Rect cell)
    {
        Rect badge = new Rect(cell.xMax - 44f, cell.y + 4f, 40f, 15f);
        Color oldColor = GUI.color;
        GUI.color = new Color(0.18f, 0.34f, 0.24f, 0.95f);
        GUI.Box(badge, GUIContent.none);
        GUI.color = oldColor;
        GUI.Label(badge, "장착중", equippedBadgeStyle);
    }

    private void DrawInventory()
    {
        const float margin = 14f;
        float panelWidth = Mathf.Min(402f, Screen.width - margin * 2f);
        float panelHeight = Mathf.Min(720f, Screen.height - margin * 2f);
        if (panelWidth < 190f || panelHeight < 440f) return;

        Rect panel = new Rect(Screen.width - margin - panelWidth,
            margin, panelWidth, panelHeight);
        GUI.Box(panel, "INVENTORY  |  I / ESC 닫기");

        const float gap = 8f;
        float slot = Mathf.Clamp((panelHeight - 145f) / 7.1f, 36f, 68f);
        float gridWidth = Columns * slot + (Columns - 1) * gap;
        float gridHeight = Rows * slot + (Rows - 1) * gap;
        float gridX = panel.x + (panel.width - gridWidth) * 0.5f;
        float gridY = panel.yMax - gridHeight - 17f;
        float bagTitleY = gridY - 65f;
        float tabY = bagTitleY - 83f;

        // Two rows of category buttons; the avatar preview automatically
        // shortens to make room without overlapping any tab or slot.
        Rect avatarFrame = new Rect(panel.x + 12f, panel.y + 32f,
            panel.width - 24f, Mathf.Max(52f, tabY - (panel.y + 32f) - 8f));
        GUI.Box(avatarFrame, "MY CHARACTER");
        if (preview == null) preview = GetComponent<LibraryAvatarPreview>();
        Texture avatarTexture = preview != null ? preview.PreviewTexture : null;
        Rect portrait = new Rect(avatarFrame.x + 8f, avatarFrame.y + 23f,
            avatarFrame.width - 16f, Mathf.Max(1f, avatarFrame.height - 29f));
        if (avatarTexture != null)
            GUI.DrawTexture(portrait, avatarTexture, ScaleMode.ScaleToFit);
        else
            GUI.Label(portrait, "캐릭터 미리보기 대기 중", itemStyle);

        // Row 1: two comfortably sized effect tabs.
        const float tabGap = 6f;
        float tabX = panel.x + 12f;
        float contentWidth = panel.width - 24f;
        float effectWidth = (contentWidth - tabGap) / 2f;
        DrawTabButton(new Rect(tabX, tabY, effectWidth, 32f),
            InventoryTab.LevelEffects, "레벨 이펙트");
        DrawTabButton(new Rect(tabX + effectWidth + tabGap, tabY,
            effectWidth, 32f), InventoryTab.ShopEffects, "상점 이펙트");

        // Row 2: five garment/accessory tabs in the user's requested order.
        float clothingWidth = (contentWidth - tabGap * 4f) / 5f;
        string[] clothingLabels = { "상의", "하의", "모자", "신발", "안경" };
        InventoryTab[] clothingTabs =
        {
            InventoryTab.Top, InventoryTab.Bottom, InventoryTab.Hat,
            InventoryTab.Shoes, InventoryTab.Glasses
        };
        for (int i = 0; i < clothingTabs.Length; i++)
        {
            DrawTabButton(new Rect(tabX + i * (clothingWidth + tabGap),
                tabY + 39f, clothingWidth, 31f), clothingTabs[i], clothingLabels[i]);
        }

        CosmeticEquipmentState state = CosmeticEquipmentState.Instance;
        bool levelEffects = currentTab == InventoryTab.LevelEffects;
        StyleShopRuntime shop = StyleShopRuntime.Instance;
        var ownedItems = new System.Collections.Generic.List<StyleShopItem>(SlotCount);
        if (!levelEffects && shop != null && shop.IsSignedIn)
        {
            StyleShopCategory category = ShopCategory(currentTab);
            // Starter garments are always visible, even on fresh accounts that
            // have never purchased / been granted a single shop item.
            if (category == StyleShopCategory.Top ||
                category == StyleShopCategory.Bottom ||
                category == StyleShopCategory.Shoes)
            {
                StyleShopItem starter = shop.GetStarterItem(category);
                if (starter != null) ownedItems.Add(starter);
            }
            for (int i = 0; i < shop.OwnedCount; i++)
            {
                StyleShopItem item = shop.OwnedAt(i);
                if (item != null && item.Category == category)
                    ownedItems.Add(item);
            }
        }
        int owned = levelEffects
            ? (state != null ? state.OwnedCount : 0)
            : ownedItems.Count;
        bool isPreview = levelEffects && state != null && state.IsEditorPreview;
        GUI.Label(new Rect(panel.x + 15f, bagTitleY, panel.width - 30f, 22f),
            TabHeader(currentTab) + "   " + owned + " / " + SlotCount +
            (isPreview ? "  [EDITOR PREVIEW]" : ""));
        string feedback = levelEffects
            ? (state != null ? state.Feedback : "아이템 우클릭: 장착 / 장착 해제")
            : (shop != null ? shop.Feedback : "상점 NPC에서 F키로 아이템을 획득하세요");
        GUI.Label(new Rect(panel.x + 15f, bagTitleY + 21f,
            panel.width - 30f, 35f), feedback, hintStyle);

        Event e = Event.current;
        string hoveredShopItem = null;
        for (int i = 0; i < SlotCount; i++)
        {
            int row = i / Columns;
            int column = i % Columns;
            Rect cell = new Rect(gridX + column * (slot + gap),
                gridY + row * (slot + gap), slot, slot);

            if (!levelEffects)
            {
                StyleShopItem fashionItem = i < ownedItems.Count ? ownedItems[i] : null;
                bool wearing = fashionItem != null && shop.IsEquipped(fashionItem);
                Color oldColor = GUI.backgroundColor;
                if (wearing) GUI.backgroundColor = new Color(.34f, .62f, .46f);
                GUI.Box(cell, "");
                GUI.backgroundColor = oldColor;
                if (fashionItem != null)
                {
                    if (cell.Contains(e.mousePosition))
                        hoveredShopItem = fashionItem.Name;
                    Texture fashionIcon = StyleShopIcons.Get(fashionItem);
                    string displayName = InventoryItemName(fashionItem);
                    const float nameHeight = 27f;
                    float iconHeight = Mathf.Max(16f, cell.height - nameHeight - 10f);
                    if (fashionIcon != null)
                    {
                        StyleShopIcons.Draw(new Rect(cell.x + 6f, cell.y + 4f,
                            cell.width - 12f, iconHeight), fashionItem);
                    }
                    else
                    {
                        GUI.Label(new Rect(cell.x + 4f, cell.y + 3f,
                            cell.width - 8f, 15f),
                            StyleShopLabel(fashionItem.Category), levelBadgeStyle);
                    }
                    GUI.Label(new Rect(cell.x + 4f,
                        cell.yMax - nameHeight - 3f,
                        cell.width - 8f, nameHeight),
                        new GUIContent(displayName, fashionItem.Name), slotNameStyle);

                    if (wearing) DrawEquippedBadge(cell);
                    if (cell.Contains(e.mousePosition) &&
                        e.type == EventType.MouseDown && e.button == 1)
                    {
                        shop.ToggleEquip(fashionItem.Id);
                        e.Use();
                    }
                }
                continue;
            }

            // Level reward inventory retains exactly the old reward IDs and
            // progression state; no XP/DB/level logic is changed.
            int rewardLevel = CosmeticEquipmentState.FirstRewardLevel + i;
            bool hasItem = state != null && state.OwnsReward(rewardLevel);
            bool equipped = hasItem && state.Equipped(rewardLevel);
            Color oldBackground = GUI.backgroundColor;
            if (equipped) GUI.backgroundColor = new Color(.34f, .62f, .46f);
            GUI.Box(cell, "");
            GUI.backgroundColor = oldBackground;
            if (!hasItem) continue;

            string name = CosmeticEquipmentState.RewardName(rewardLevel);
            Sprite icon = i < rewardIcons.Length ? rewardIcons[i] : null;
            if (icon != null)
            {
                DrawRewardIcon(new Rect(cell.x + 2f, cell.y + 2f,
                    cell.width - 4f, cell.height - 4f), icon);
                GUI.Label(new Rect(cell.x + 5f, cell.y + 3f,
                    cell.width - 10f, 18f), "Lv." + rewardLevel, levelBadgeStyle);
            }
            else
            {
                GUI.Label(new Rect(cell.x + 3f, cell.y + 5f,
                    cell.width - 6f, cell.height - 21f),
                    "Lv." + rewardLevel + "\n" + name, itemStyle);
            }
            if (equipped) DrawEquippedBadge(cell);
            if (cell.Contains(e.mousePosition) &&
                e.type == EventType.MouseDown && e.button == 1)
            {
                state.ToggleReward(rewardLevel);
                e.Use();
            }
        }

        // The icon itself stays compact, but hovering a shop item shows its
        // full English catalogue name in the existing feedback row.
        if (!string.IsNullOrEmpty(hoveredShopItem))
        {
            Rect info = new Rect(panel.x + 13f, bagTitleY + 21f,
                panel.width - 26f, 35f);
            GUI.Box(info, GUIContent.none);
            GUI.Label(new Rect(info.x + 6f, info.y + 1f,
                info.width - 12f, info.height - 2f), hoveredShopItem, hintStyle);
        }
    }
}
