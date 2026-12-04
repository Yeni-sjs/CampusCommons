#if CAMPUS_SUNBOX_AVATAR

using System;
using System.Collections.Generic;
using CampusCommons.Account;
using CampusCommons.Multiplayer;
using UnityEngine;
using Sunbox.Avatars;

namespace CampusCommons.GrandLibrary
{
    /// <summary>
    /// PR #33 + merged PR #59 integration.
    /// The account's campus_avatar_v1 (or its unsent pending copy) is authoritative.
    /// Fully saved/pending looks always win over onboarding.
    /// Older/incomplete cloud looks (missing clothing-slot arrays) are first
    /// applied in memory with safe missing-slot defaults, then offered the
    /// first-setup screen. Nothing is uploaded until Complete is pressed.
    /// It NEVER saves an initial look until the user presses Complete.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class LibraryAvatarCustomizerUI : MonoBehaviour
    {
        private const string LegacyKeyPrefix = "CampusCommons.AvatarInitialLook.v1.";
        private const string FirstSetupPendingKeyPrefix = "CampusCommons.Avatar.FirstSetupPending.v1.";
        private const int LegacySaveVersion = 1;

        [Serializable]
        private sealed class LegacyAvatarLook
        {
            public int version = LegacySaveVersion;
            public int gender;
            public int skin;
            public int hairStyle;
            public int hairColor;
        }

        private AvatarCustomization avatar;
        private Vector2 scroll;
        private LobbyAvatarStyle style;
        private LobbyAppearance defaultAppearance, currentAppearance, pendingAppearance;
        private AccountSession appearanceSession;
        private string appearanceUser, appearanceKey;

        private bool firstSetupRequired;
        private bool deferFirstSetupSave;
        private bool loggedWaitingForAvatar;
        private bool firstSetupGuiPainted;

        public bool IsOpen { get; private set; }

        public void Initialize(GameObject avatarVisual)
        {
            if (!avatarVisual)
            {
                Debug.LogWarning("[CampusCommons] AvatarVisual missing.");
                return;
            }
            avatar = avatarVisual.GetComponentInChildren<AvatarCustomization>(true);
            style = new LobbyAvatarStyle(avatarVisual.transform);
            if (!avatar)
                Debug.LogWarning("[CC-33/v5] Sunbox AvatarCustomization missing. First setup cannot open.");
            else
                Debug.Log("[CC-33/v5] Avatar settings UI initialized. Waiting for account world entry.");
        }

        // Keep #59's C-key editing. Initial setup cannot be bypassed using C/ESC.
        public void Toggle()
        {
            if (!avatar || appearanceSession == null || !appearanceSession.IsAuthenticated)
                return;
            if (firstSetupRequired)
            {
                IsOpen = true;
                return;
            }
            IsOpen = !IsOpen;
        }

        public void Close()
        {
            if (!firstSetupRequired) IsOpen = false;
        }

        private void LateUpdate()
        {
            AccountGate gate = AccountGate.Instance;
            AccountSession session = gate != null && gate.Ready &&
                gate.Session != null && gate.Session.IsAuthenticated &&
                gate.Session.Profile != null &&
                gate.Session.Profile.user_id == gate.Session.UserId
                    ? gate.Session : null;

            if (session == null)
            {
                loggedWaitingForAvatar = false;
                appearanceSession = null;
                appearanceUser = appearanceKey = null;
                currentAppearance = pendingAppearance = null;
                firstSetupRequired = false;
                IsOpen = false;
                return;
            }

            if (!avatar || style == null || avatar.AvatarReferences == null)
            {
                if (!loggedWaitingForAvatar)
                {
                    loggedWaitingForAvatar = true;
                    Debug.LogWarning("[CC-33/v5] Login succeeded, but Sunbox avatar or its references " +
                                     "are unavailable. Check the LibraryAvatar prefab and CAMPUS_SUNBOX_AVATAR.");
                }
                return;
            }
            loggedWaitingForAvatar = false;

            defaultAppearance ??= style.Capture();
            if (defaultAppearance == null) return;

            if (appearanceSession != session || appearanceUser != session.UserId)
            {
                RestoreAppearance(session);
            }

            if (pendingAppearance != null &&
                pendingAppearance.Matches(session.SavedAvatarAppearance))
            {
                pendingAppearance = null;
                if (!string.IsNullOrEmpty(appearanceKey))
                    PlayerPrefs.DeleteKey(appearanceKey);
                // Once the cloud has confirmed this look, old local-only setup
                // preferences are no longer needed for this account.
                if (!string.IsNullOrEmpty(appearanceUser))
                    PlayerPrefs.DeleteKey(LegacyKeyPrefix + appearanceUser);
                PlayerPrefs.Save();
            }
        }

        private static string PendingKey(AccountSession session) =>
            "CampusCommons.Avatar.Pending.v1." + session.UserId;

        private static LobbyAppearance ReadPendingAppearance(string key)
        {
            string stored = PlayerPrefs.GetString(key);
            if (string.IsNullOrEmpty(stored)) return null;
            try { return JsonUtility.FromJson<LobbyAppearance>(stored); }
            catch (ArgumentException) { return null; }
        }

        private void RestoreAppearance(AccountSession session)
        {
            appearanceSession = session;
            appearanceUser = session.UserId;
            appearanceKey = PendingKey(session);
            pendingAppearance = ReadPendingAppearance(appearanceKey);
            string firstSetupKey = FirstSetupPendingKeyPrefix + session.UserId;
            bool unfinishedFirstSetup = PlayerPrefs.GetInt(firstSetupKey, 0) == 1;
            firstSetupRequired = false;
            IsOpen = false;

            // First reset the prior account's appearance; never let account A's
            // clothing/skin leak into account B, including during relogin.
            style.Apply(defaultAppearance);

            // #59 local unsent selection overrides the older cloud version.
            if (pendingAppearance != null && style.Apply(pendingAppearance))
            {
                if (!pendingAppearance.Matches(session.SavedAvatarAppearance))
                    session.QueueAvatarAppearance(pendingAppearance);
                currentAppearance = style.Capture();
                PlayerPrefs.DeleteKey(firstSetupKey);
                Debug.Log("[CC-33/v5] FIRST_SETUP_SKIPPED: an unsent local appearance " +
                          "was restored. This account has already been edited.");
                return;
            }

            pendingAppearance = null;

            // Preserve #59's full cloud appearance first, including on a new PC.
            // A partially saved cloud appearance may have body/skin/hair but no
            // 5-slot clothing arrays. Such data is NOT a completed avatar setup.
            // Preserve any usable fields IN MEMORY and open first setup to finish.
            // Never upload a repaired shape automatically.
            LobbyAppearance savedOnServer = session.SavedAvatarAppearance;
            if (savedOnServer != null)
            {
                if (style.Apply(savedOnServer))
                {
                    currentAppearance = style.Capture();
                    PlayerPrefs.DeleteKey(firstSetupKey);
                    Debug.Log("[CC-33/v5] FIRST_SETUP_SKIPPED: complete cloud appearance " +
                              "restored from campus_avatar_v1.");
                    return;
                }

                if (!savedOnServer.HasSlots && TryApplyPartialCloudAppearance(savedOnServer))
                {
                    // Body, skin, hair and any existing clothing data are still
                    // represented in the preview. The partial record stays on
                    // the server unchanged until the player clicks Complete.
                    currentAppearance = style.Capture();
                    Debug.LogWarning("[CC-33/v5] PARTIAL_CLOUD_APPEARANCE: missing " +
                        "items/colors arrays were completed locally for preview only. " +
                        "The existing server record has NOT been overwritten.");
                    OpenFirstSetup(firstSetupKey, "incomplete cloud appearance");
                    return;
                }

                currentAppearance = style.Capture();
                ReportCloudAppearanceFailure(savedOnServer);
                return;
            }

            // Old #33 local-only completion can be migrated once, but ONLY if
            // there is no cloud appearance to overwrite.
            if (TryRestoreLegacyAppearance(session.UserId))
            {
                currentAppearance = style.Capture();
                PlayerPrefs.DeleteKey(firstSetupKey);
                if (SaveAppearance(true))
                    Debug.Log("[CC-33/v5] FIRST_SETUP_SKIPPED: previous #33 local appearance " +
                              "migrated to the account save path.");
                else
                    Debug.LogWarning("[CC-33/v5] Previous #33 appearance was restored locally, " +
                                     "but cloud save could not be queued.");
                return;
            }

            currentAppearance = style.Capture();
            OpenFirstSetup(firstSetupKey,
                unfinishedFirstSetup ? "unfinished local setup" : "no saved appearance");
        }

        // Normalize only incomplete records. Complete cloud records never enter
        // this path, and no cloud writes occur here. Preserve all supplied
        // scalar fields and any slots present; fill ONLY missing array entries
        // from the current starter outfit so LobbyAvatarStyle.Apply can run.
        private bool TryApplyPartialCloudAppearance(LobbyAppearance partial)
        {
            if (partial == null || partial.HasSlots ||
                partial.body < 0 || partial.body > 1 || style == null)
                return false;

            LobbyAppearance starter = style.Capture();
            if (starter == null || !starter.HasSlots) return false;

            LobbyAppearance merged = new LobbyAppearance
            {
                body = partial.body,
                skin = partial.skin,
                hair = partial.hair,
                hair_color = partial.hair_color,
                items = new string[LobbyAppearance.SlotCount],
                colors = new int[LobbyAppearance.SlotCount]
            };
            for (int i = 0; i < LobbyAppearance.SlotCount; i++)
            {
                bool savedItemPresent = partial.items != null && i < partial.items.Length;
                bool savedColorPresent = partial.colors != null && i < partial.colors.Length;
                merged.items[i] = savedItemPresent
                    ? partial.items[i] ?? "" : starter.items[i] ?? "";
                merged.colors[i] = savedColorPresent
                    ? partial.colors[i] : savedItemPresent ? 0 : starter.colors[i];
            }

            // The current player model stays unchanged if its catalogue can't
            // accept the partial appearance; the cloud record is never changed.
            return style.Apply(merged);
        }

        private void OpenFirstSetup(string firstSetupKey, string reason)
        {
            // Do not call ApplyStarterClothes: Unity may have an unavailable
            // Sunbox item and block IMGUI initialization. Existing visual state
            // is already either the starter outfit or a reconstructed partial.
            firstSetupRequired = true;
            IsOpen = true;
            firstSetupGuiPainted = false;
            scroll = Vector2.zero;
            PlayerPrefs.SetInt(firstSetupKey, 1);
            PlayerPrefs.Save();
            Debug.Log("[CC-33/v5] FIRST_SETUP_OPEN: " + reason +
                      ". No cloud appearance was overwritten.");
        }

        // Diagnose #59 server appearance without logging identifying account data.
        // This method is read-only: it does not reset, upload, or overwrite an appearance.
        private void ReportCloudAppearanceFailure(LobbyAppearance saved)
        {
            var refs = avatar != null ? avatar.AvatarReferences : null;
            int items = saved != null && saved.items != null ? saved.items.Length : -1;
            int colors = saved != null && saved.colors != null ? saved.colors.Length : -1;
            int body = saved != null ? saved.body : -1;
            int maleSkins = refs != null && refs.MaleSkinMaterials != null
                ? refs.MaleSkinMaterials.Length : -1;
            int femaleSkins = refs != null && refs.FemaleSkinMaterials != null
                ? refs.FemaleSkinMaterials.Length : -1;
            int hairs = refs != null && refs.HairItems != null
                ? refs.HairItems.Length : -1;
            int catalog = -1;
            if (refs != null && refs.AvailableClothingItems != null)
            {
                catalog = 0;
                foreach (var entry in refs.AvailableClothingItems) catalog++;
            }

            string reason;
            if (saved == null || !saved.HasSlots)
                reason = "INVALID_SLOTS: saved items/colors must contain 5 entries each";
            else if (body < 0 || body > 1)
                reason = "INVALID_BODY: saved body must be 0 or 1";
            else if (hairs <= 0)
                reason = "MISSING_HAIR_CATALOG: AvatarReferences.HairItems not configured";
            else if ((body == 0 ? maleSkins : femaleSkins) <= 0)
                reason = "MISSING_SKIN_MATERIALS: saved body's Sunbox skin list is empty";
            else
                reason = "UNEXPECTED_APPLY_FAILURE: inspect LobbyAvatarStyle.Apply";

            Debug.LogError("[CC-33/v5] CLOUD_APPEARANCE_INCOMPATIBLE " + reason +
                " | body=" + body + " items=" + items + " colors=" + colors +
                " maleSkins=" + maleSkins + " femaleSkins=" + femaleSkins +
                " hairs=" + hairs + " availableClothes=" + catalog +
                ". Existing server data was preserved. Do not delete all PlayerPrefs or account records.");
        }

        private bool TryRestoreLegacyAppearance(string userId)
        {
            if (string.IsNullOrEmpty(userId)) return false;
            string data = PlayerPrefs.GetString(LegacyKeyPrefix + userId, "");
            if (string.IsNullOrEmpty(data)) return false;
            try
            {
                LegacyAvatarLook old = JsonUtility.FromJson<LegacyAvatarLook>(data);
                if (old == null || old.version != LegacySaveVersion) return false;
                // The #33 data stored only body/skin/hair. Preserve the prefab's
                // default clothing; do not erase saved clothes from #59.
                var gender = old.gender == 1
                    ? AvatarCustomization.AvatarGender.Female
                    : AvatarCustomization.AvatarGender.Male;
                ApplyStarterClothes(gender);
                LobbyAppearance look = style.Capture();
                if (look == null || !look.HasSlots) return false;
                look.body = old.gender == 1 ? 1 : 0;
                look.skin = old.skin;
                look.hair = old.hairStyle;
                look.hair_color = old.hairColor;
                return style.Apply(look);
            }
            catch (ArgumentException) { return false; }
        }

        private bool SaveAppearance(bool force = false)
        {
            // Onboarding previews stay local until the user clicks Complete.
            if (deferFirstSetupSave && !force) return false;
            if (appearanceSession == null || !appearanceSession.IsAuthenticated ||
                appearanceUser != appearanceSession.UserId ||
                string.IsNullOrEmpty(appearanceKey) || style == null) return false;

            LobbyAppearance selected = style.Capture();
            if (selected == null || !selected.HasSlots ||
                (!force && selected.Matches(currentAppearance)))
                return false;

            currentAppearance = pendingAppearance = selected;
            // Save a crash-safe local pending copy first, then queue #59 cloud save.
            PlayerPrefs.SetString(appearanceKey, JsonUtility.ToJson(selected));
            PlayerPrefs.Save();
            appearanceSession.QueueAvatarAppearance(selected);
            return true;
        }

        private void FirstSetupEdit(Action edit)
        {
            if (!firstSetupRequired || edit == null) return;
            deferFirstSetupSave = true;
            try { edit(); }
            finally { deferFirstSetupSave = false; }
        }

        private void FinishFirstSetup()
        {
            if (!firstSetupRequired || appearanceSession == null ||
                !appearanceSession.IsAuthenticated) return;
            // Force persistence even if the player accepted the default look.
            // Do not dismiss onboarding when no valid appearance could be queued.
            if (!SaveAppearance(true))
            {
                Debug.LogError("[CC-33/v5] FIRST_SETUP_SAVE_FAILED: avatar capture or " +
                               "authenticated session is not ready; setup remains open.");
                return;
            }
            PlayerPrefs.DeleteKey(FirstSetupPendingKeyPrefix + appearanceUser);
            PlayerPrefs.Save();
            firstSetupRequired = false;
            IsOpen = false;
            Debug.Log("[CC-33/v5] FIRST_SETUP_COMPLETED: submitted via #59 account " +
                      "appearance save path. Re-login should restore this look.");
        }

        // Shop-side clothing changes must use the same pending/cloud path as
        // #59 C-key customization. Never open clothing controls in the C-key UI.
        // Do not permit writes during the first-setup flow.
        public bool TrySaveShopAppearance()
        {
            if (firstSetupRequired || !avatar || appearanceSession == null ||
                !appearanceSession.IsAuthenticated) return false;
            return SaveAppearance(true);
        }

        private static int Wrap(int value, int count) =>
            count > 0 ? (value % count + count) % count : 0;

        private bool Compatible(ClothingItem item,
            AvatarCustomization.AvatarGender gender)
        {
            if (item == null || item.IsEmpty) return false;
            return gender == AvatarCustomization.AvatarGender.Male
                ? item.MaleMesh != null : item.FemaleMesh != null;
        }

        private List<ClothingItem> GetClothes(SlotType slot,
            AvatarCustomization.AvatarGender gender)
        {
            var result = new List<ClothingItem>();
            var references = avatar != null ? avatar.AvatarReferences : null;
            var items = references != null ? references.AvailableClothingItems : null;
            if (items == null) return result;
            foreach (var item in items)
                if (item != null && item.SlotType == slot && Compatible(item, gender))
                    result.Add(item);
            return result;
        }

        private ClothingItem SuitableClothing(SlotType slot, ClothingItem current,
            AvatarCustomization.AvatarGender gender)
        {
            if (Compatible(current, gender)) return current;
            var options = GetClothes(slot, gender);
            return options.Count > 0 ? options[0] : null;
        }

        private void ApplyStarterClothes(AvatarCustomization.AvatarGender gender)
        {
            if (!avatar || avatar.AvatarReferences == null) return;
            avatar.ClothingItemTop = SuitableClothing(SlotType.Top, avatar.ClothingItemTop, gender);
            avatar.ClothingItemBottom = SuitableClothing(SlotType.Bottom, avatar.ClothingItemBottom, gender);
            avatar.ClothingItemShoes = SuitableClothing(SlotType.Shoes, avatar.ClothingItemShoes, gender);
            avatar.ClothingItemHat = null;
            avatar.ClothingItemGlasses = null;
            avatar.UpdateCustomization();
        }

        // Keep method names/signatures used by the merged #59 editor test.
        private void ChangeGender(AvatarCustomization.AvatarGender gender)
        {
            if (avatar.CurrentGender == gender) return;
            avatar.ClothingItemTop = SuitableClothing(SlotType.Top, avatar.ClothingItemTop, gender);
            avatar.ClothingItemBottom = SuitableClothing(SlotType.Bottom, avatar.ClothingItemBottom, gender);
            avatar.ClothingItemShoes = SuitableClothing(SlotType.Shoes, avatar.ClothingItemShoes, gender);
            if (avatar.ClothingItemHat != null)
                avatar.ClothingItemHat = SuitableClothing(SlotType.Hat, avatar.ClothingItemHat, gender);
            if (avatar.ClothingItemGlasses != null)
                avatar.ClothingItemGlasses = SuitableClothing(SlotType.Glasses, avatar.ClothingItemGlasses, gender);
            avatar.SetGender(gender);
            SaveAppearance();
        }

        private void ChangeHair(int direction)
        {
            var hairs = avatar.AvatarReferences.HairItems;
            if (hairs == null || hairs.Length == 0) return;
            avatar.HairStyleIndex = Wrap(avatar.HairStyleIndex + direction, hairs.Length);
            avatar.HairMaterialIndex = 0;
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeHairColor()
        {
            var hairs = avatar.AvatarReferences.HairItems;
            if (hairs == null || hairs.Length == 0) return;
            int index = Mathf.Clamp(avatar.HairStyleIndex, 0, hairs.Length - 1);
            var hair = hairs[index];
            if (hair == null || hair.Variations == null || hair.Variations.Length == 0) return;
            avatar.HairMaterialIndex = Wrap(avatar.HairMaterialIndex + 1, hair.Variations.Length);
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeSkin()
        {
            var references = avatar.AvatarReferences;
            var materials = avatar.CurrentGender == AvatarCustomization.AvatarGender.Male
                ? references.MaleSkinMaterials : references.FemaleSkinMaterials;
            int count = materials != null ? materials.Length : 0;
            if (count == 0) return;
            avatar.SkinMaterialIndex = Wrap(avatar.SkinMaterialIndex + 1, count);
            avatar.UpdateCustomization();
            SaveAppearance();
        }

        private void ChangeClothing(SlotType slot, int direction)
        {
            var options = GetClothes(slot, avatar.CurrentGender);
            if (options.Count == 0) return;
            var current = avatar.GetClothingItemFromSlot(slot);
            int index = options.IndexOf(current);
            int next = index < 0 ? 0 : Wrap(index + direction, options.Count);
            avatar.AttachClothingItem(options[next], 0);
            SaveAppearance();
        }

        private void ChangeClothingColor(SlotType slot)
        {
            var item = avatar.GetClothingItemFromSlot(slot);
            if (item == null || item.Variations == null || item.Variations.Length == 0) return;
            int current = avatar.GetClothingItemVariationIndex(slot);
            int next = Wrap(current + 1, item.Variations.Length);
            avatar.SetClothingItemVariation(slot, next);
            SaveAppearance();
        }

        private void ClothingRow(string title, SlotType slot)
        {
            var item = avatar.GetClothingItemFromSlot(slot);
            GUILayout.Label(title + ": " + (item != null ? item.Name : "없음"));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("이전")) ChangeClothing(slot, -1);
            if (GUILayout.Button("다음")) ChangeClothing(slot, 1);
            if (GUILayout.Button("색상")) ChangeClothingColor(slot);
            GUILayout.EndHorizontal();
            GUILayout.Space(8);
        }

        // The initial setup and the C-key editor intentionally share one UI.
        // Shop clothing/accessory controls must NOT appear in this window.
        // During the very first setup nothing is saved until Complete; when
        // reopening with C, #59 saves every change through campus_avatar_v1.
        private void EditBodySkinHair(Action edit)
        {
            if (firstSetupRequired) FirstSetupEdit(edit);
            else edit?.Invoke();
        }

        private void DrawBodySkinHairSettings()
        {
            GUILayout.Label(firstSetupRequired
                ? "로비 입장을 환영합니다!"
                : "캐릭터 외형 변경");
            GUILayout.Label("몸체·피부·머리만 변경할 수 있습니다.");
            GUILayout.Space(10f);

            GUILayout.Label("몸체 선택");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("남성", GUILayout.Height(36f)))
                EditBodySkinHair(() => ChangeGender(AvatarCustomization.AvatarGender.Male));
            if (GUILayout.Button("여성", GUILayout.Height(36f)))
                EditBodySkinHair(() => ChangeGender(AvatarCustomization.AvatarGender.Female));
            GUILayout.EndHorizontal();
            GUILayout.Space(8f);

            if (GUILayout.Button("피부색 변경", GUILayout.Height(34f)))
                EditBodySkinHair(ChangeSkin);

            GUILayout.Space(10f);
            GUILayout.Label("머리 선택");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("이전 헤어", GUILayout.Height(34f)))
                EditBodySkinHair(() => ChangeHair(-1));
            if (GUILayout.Button("다음 헤어", GUILayout.Height(34f)))
                EditBodySkinHair(() => ChangeHair(1));
            GUILayout.EndHorizontal();
            if (GUILayout.Button("머리색 변경", GUILayout.Height(34f)))
                EditBodySkinHair(ChangeHairColor);

            GUILayout.Space(14f);
            GUILayout.Label("의상·신발·모자·안경은 이 화면에서 변경할 수 없습니다.");
            GUILayout.Space(6f);

            if (!firstSetupRequired)
            {
                // #59's account appearance persistence is retained.
                if (appearanceSession?.AvatarSaveFailed == true)
                {
                    if (GUILayout.Button("외형 저장 다시 시도", GUILayout.Height(32f)))
                        _ = appearanceSession.FlushAvatarAppearanceAsync();
                }
                else if (appearanceSession?.AvatarSavePending == true)
                    GUILayout.Label("외형 저장 중…");
            }

            if (GUILayout.Button(firstSetupRequired
                    ? "설정 완료 · 로비 시작"
                    : "설정 완료 · 닫기", GUILayout.Height(42f)))
            {
                if (firstSetupRequired) FinishFirstSetup();
                else Close();
            }
        }

        private void OnGUI()
        {
            if (!IsOpen || avatar == null || avatar.AvatarReferences == null)
                return;
            if (firstSetupRequired && !firstSetupGuiPainted &&
                Event.current.type == EventType.Repaint)
            {
                firstSetupGuiPainted = true;
                Debug.Log("[CC-33/v5] FIRST_SETUP_DRAWN: the Unity IMGUI first-setup " +
                          "window reached OnGUI/Repaint.");
            }
            // Identical dimensions and position for first setup and later C-key edits.
            float width = Mathf.Min(410f, Screen.width - 20f);
            float top = Screen.height >= 580 ? 166f : 35f;
            Rect panel = new Rect(Mathf.Max(10f, Screen.width - width - 10f),
                top, width, Mathf.Max(160f, Screen.height - top - 15f));
            GUI.Box(panel, "캐릭터 설정");
            GUILayout.BeginArea(new Rect(panel.x + 10f, panel.y + 28f,
                panel.width - 20f, panel.height - 38f));
            scroll = GUILayout.BeginScrollView(scroll);
            DrawBodySkinHairSettings();
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
#else
using UnityEngine;
namespace CampusCommons.GrandLibrary
{
    public class LibraryAvatarCustomizerUI : MonoBehaviour
    {
        public bool IsOpen => false;
        public void Initialize(GameObject avatar) { }
        public void Toggle() { }
        public void Close() { }
        public bool TrySaveShopAppearance() { return false; }
    }
}
#endif
