using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static CampusCommons.LiarGame.LiarGameTheme;

namespace CampusCommons.LiarGame
{
    /// <summary>
    /// Self-contained uGUI/TMP frontend. Attach to a GameObject in an empty test scene.
    /// </summary>
    [RequireComponent(typeof(LiarGameBackend))]
    [RequireComponent(typeof(LiarGame3DStage))]
    public sealed partial class LiarGameScreen : MonoBehaviour
    {
        [Header("Korean font")]
        [Tooltip("Assign a TMP font asset containing Korean glyphs. Otherwise Korean text can appear as boxes.")]
        [SerializeField] private TMP_FontAsset koreanFont;

        private enum Page { Upload, Concepts, Loading, Talk, Discussion, History, Vote, VotePending, Reveal, AwaitResult, Result }

        private Page page = Page.Upload;
        private LiarGameBackend backend;
        private LiarGame3DStage stage;
        private LiarGameResultCinematic resultCinematic;
        private RectTransform content;
        private RectTransform setupPanel;
        private RectTransform detailPanel;
        private ScrollRect setupScroll;
        private ScrollRect detailScroll;
        private TMP_Text statusText;
        private readonly Image[] steps = new Image[5];
        private readonly TMP_Text[] stepLabels = new TMP_Text[5];
        private TMP_Text dialogueStatus;
        private GameObject dialogueHud;
        private GameObject loading;
        private TMP_Text loadingTitle;
        private TMP_Text loadingMessage;
        private CanvasGroup subtitleGroup;
        private TMP_Text subtitle;
        private TMP_Text resultPrompt;
        private double resultClickAfter;
        private CanvasGroup detailGroup;
        private double resultFadeStarted = -1;
        private const float ResultFadeSeconds = .35f;
        private GameObject discussionActions;
        private Action seatExit;
        private Sprite roundedCorners;
        private Texture2D cornerTexture;
        private bool busy;
        private bool acknowledging;
        private double nextClickAt;
        private string error = "";
        private string pdfPath = "";
        private string selectedFirstConcept = "";
        private string selectedSecondConcept = "";
        private bool pickingSecondConcept;
        private string[] concepts = Array.Empty<string>();
        private string[] names = { "지민", "서준", "하린", "도윤", "수아", "민재" };
        private LiarGameBackend.NpcMessage[] lines = Array.Empty<LiarGameBackend.NpcMessage>();
        private LiarGameBackend.VoteResponse result;
        private int progress;
        private int chosenCandidate = -1;

        private void Awake()
        {
            backend = GetComponent<LiarGameBackend>();
            stage = GetComponent<LiarGame3DStage>();
            resultCinematic = GetComponent<LiarGameResultCinematic>();
            if (!resultCinematic) resultCinematic = gameObject.AddComponent<LiarGameResultCinematic>();
            stage.Initialize(koreanFont);
            if (!koreanFont) koreanFont = stage.KoreanFont;
            CreateRoundedCorners();
            BuildRoot();
            Render();
        }

        private void OnDestroy()
        {
            if (roundedCorners) Destroy(roundedCorners);
            if (cornerTexture) Destroy(cornerTexture);
        }

        private void CreateRoundedCorners()
        {
            const int side = 48;
            const int radius = 14;
            const float center = (side - 1) * .5f;
            var pixels = new Color32[side * side];
            for (int y = 0; y < side; y++)
            {
                for (int x = 0; x < side; x++)
                {
                    float dx = Mathf.Max(0, Mathf.Abs(x - center) - (center - radius));
                    float dy = Mathf.Max(0, Mathf.Abs(y - center) - (center - radius));
                    float alpha = Mathf.Clamp01(radius + .5f - Mathf.Sqrt(dx * dx + dy * dy));
                    pixels[y * side + x] = new Color32(255, 255, 255, (byte)(alpha * 255));
                }
            }
            cornerTexture = new Texture2D(side, side, TextureFormat.RGBA32, false)
            {
                name = "LiarGame rounded corner",
                wrapMode = TextureWrapMode.Clamp
            };
            cornerTexture.SetPixels32(pixels);
            cornerTexture.Apply(false, true);
            roundedCorners = Sprite.Create(cornerTexture, new Rect(0, 0, side, side), Vector2.one * .5f,
                100, 0, SpriteMeshType.FullRect, Vector4.one * radius);
        }

        private Image RoundedImage(GameObject go, Color color)
        {
            var image = go.AddComponent<Image>();
            image.sprite = roundedCorners;
            image.type = Image.Type.Sliced;
            image.color = color;
            return image;
        }

        private static RectTransform Rect(GameObject go) => go.GetComponent<RectTransform>();

        private GameObject NewUI(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        private void SetFont(TMP_Text text)
        {
            if (koreanFont != null) text.font = koreanFont;
        }

        private TMP_Text Label(Transform parent, string value, int size = 30, Color? tint = null,
            FontStyles style = FontStyles.Normal, float preferredHeight = 0)
        {
            var go = NewUI("Text", parent);
            var text = go.AddComponent<TextMeshProUGUI>();
            SetFont(text);
            text.text = value;
            text.fontSize = size;
            text.color = tint ?? TextColor;
            text.raycastTarget = false;
            text.richText = false;
            text.fontStyle = style;
            text.textWrappingMode = TMPro.TextWrappingModes.Normal;
            text.overflowMode = TextOverflowModes.Overflow;
            text.alignment = TextAlignmentOptions.TopLeft;
            text.margin = new Vector4(4, 3, 4, 3);
            var layout = go.AddComponent<LayoutElement>();
            layout.minHeight = preferredHeight > 0 ? preferredHeight : size + 12;
            if (preferredHeight > 0) layout.preferredHeight = preferredHeight;
            return text;
        }

        private static void Vertical(GameObject go, float spacing = 14)
        {
            var group = go.AddComponent<VerticalLayoutGroup>();
            group.padding = new RectOffset(22, 22, 22, 22);
            group.spacing = spacing;
            group.childAlignment = TextAnchor.UpperLeft;
            group.childControlWidth = true;
            group.childControlHeight = true;
            group.childForceExpandWidth = true;
            group.childForceExpandHeight = false;
        }

        private GameObject CardPanel(Transform parent)
        {
            var go = NewUI("Card", parent);
            RoundedImage(go, Card).raycastTarget = false;
            Vertical(go, 8);
            go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return go;
        }

        private Transform ButtonRow(Transform parent)
        {
            var row = NewUI("Button row", parent);
            var layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 10;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            return row.transform;
        }

        private Button ActionButton(Transform parent, string caption, Action onClick, Color? background = null,
            bool ignoreBusy = false)
        {
            var go = NewUI("Button - " + caption, parent);
            Color fill = background ?? Color.Lerp(ButtonWood, Accent, .53f);
            var image = RoundedImage(go, Color.white);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.colors = new ColorBlock
            {
                normalColor = fill,
                highlightedColor = Color.Lerp(fill, Selected, .27f),
                pressedColor = Color.Lerp(fill, Panel, .26f),
                selectedColor = fill,
                disabledColor = Card,
                fadeDuration = .12f,
                colorMultiplier = 1
            };
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.interactable = ignoreBusy || !busy;
            button.onClick.AddListener(() => { if (ignoreBusy || !busy) onClick?.Invoke(); });
            var layout = go.AddComponent<LayoutElement>();
            layout.minHeight = 55;
            layout.preferredHeight = 55;
            var text = Label(go.transform, caption, 22, fill == Selected ? Panel : Title,
                FontStyles.Bold, 55);
            var rt = Rect(text.gameObject);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(12, 0);
            rt.offsetMax = new Vector2(-12, 0);
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return button;
        }

        private TMP_InputField Input(Transform parent, string initial, string hint,
            Action<string> changed, int height = 58)
        {
            var root = NewUI("Input", parent);
            var image = RoundedImage(root, Field);
            var outline = root.AddComponent<Outline>();
            outline.effectColor = Line;
            outline.effectDistance = Vector2.one;
            var layout = root.AddComponent<LayoutElement>();
            layout.minHeight = height;
            layout.preferredHeight = height;

            var viewport = NewUI("Viewport", root.transform);
            var vpRect = Rect(viewport);
            vpRect.anchorMin = Vector2.zero;
            vpRect.anchorMax = Vector2.one;
            vpRect.offsetMin = new Vector2(16, 4);
            vpRect.offsetMax = new Vector2(-16, -4);
            viewport.AddComponent<RectMask2D>();

            var text = Label(viewport.transform, initial, 22, TextColor, FontStyles.Normal, height - 8);
            var textRect = Rect(text.gameObject);
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = Vector2.zero;
            textRect.offsetMax = Vector2.zero;
            text.alignment = TextAlignmentOptions.MidlineLeft;

            var placeholder = Label(viewport.transform, hint, 19, Muted, FontStyles.Normal, height - 8);
            var placeholderRect = Rect(placeholder.gameObject);
            placeholderRect.anchorMin = Vector2.zero;
            placeholderRect.anchorMax = Vector2.one;
            placeholderRect.offsetMin = Vector2.zero;
            placeholderRect.offsetMax = Vector2.zero;
            placeholder.alignment = TextAlignmentOptions.MidlineLeft;

            var field = root.AddComponent<TMP_InputField>();
            field.targetGraphic = image;
            field.textViewport = vpRect;
            field.textComponent = text;
            field.placeholder = placeholder;
            field.lineType = TMP_InputField.LineType.SingleLine;
            field.text = initial;
            field.onValueChanged.AddListener(value => changed?.Invoke(value));
            return field;
        }

        private void BuildRoot()
        {
            if (FindAnyObjectByType<EventSystem>() == null)
            {
                var eventGo = new GameObject("EventSystem", typeof(EventSystem));
                eventGo.transform.SetParent(transform, false);
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
                eventGo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>();
#else
                eventGo.AddComponent<LiarGamePointerInputModule>();
#endif
            }

            var canvasGo = new GameObject("LiarGame Canvas", typeof(RectTransform),
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 100;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1440, 900);
            scaler.matchWidthOrHeight = 0.5f;

            var target = NewUI("Discussion click surface", canvasGo.transform);
            SetBounds(Rect(target), Vector2.zero, Vector2.one);
            var clickSurface = target.AddComponent<Image>();
            clickSurface.color = Color.clear;
            clickSurface.canvasRenderer.cullTransparentMesh = false;
            var clickTarget = target.AddComponent<LiarStageClickTarget>();
            clickTarget.Clicked = OnStageClick;
            clickTarget.CanConfirmResult = CanConfirmResult;
            BuildSpeechBubble(canvasGo.transform);

            setupPanel = Rect(NewUI("Game setup", canvasGo.transform));
            SetBounds(setupPanel, Vector2.zero, new Vector2(LiarGame3DStage.PanelWidth, 1));
            setupPanel.gameObject.AddComponent<Image>().color = PanelOverlay;
            var room = Label(setupPanel, "도서관 토론실", 19, Gold, FontStyles.Bold);
            PlaceHeader(Rect(room.gameObject), 23, 28);
            var title = Label(setupPanel, "라이어 게임", 48, Title, FontStyles.Bold);
            PlaceHeader(Rect(title.gameObject), 50, 59);
            CreateProgressTabs(setupPanel);
            statusText = Label(setupPanel, "", 20, Muted);
            PlaceHeader(Rect(statusText.gameObject), 157, 54);
            setupScroll = CreateScroll(setupPanel, 219, 25);

            dialogueHud = NewUI("Dialogue progress", canvasGo.transform);
            var hudRect = Rect(dialogueHud);
            SetBounds(hudRect, new Vector2(.5f, 1), new Vector2(.5f, 1));
            hudRect.sizeDelta = new Vector2(590, 50);
            hudRect.anchoredPosition = new Vector2(0, -38);
            RoundedImage(dialogueHud, Card).raycastTarget = false;
            dialogueStatus = Label(dialogueHud.transform, "", 21, TextColor, FontStyles.Bold);
            SetBounds(Rect(dialogueStatus.gameObject), Vector2.zero, Vector2.one);
            dialogueStatus.alignment = TextAlignmentOptions.Center;

            discussionActions = NewUI("After discussion actions", canvasGo.transform);
            SetBounds(Rect(discussionActions), new Vector2(.32f, .035f), new Vector2(.68f, .11f));
            var commands = ButtonRow(discussionActions.transform);
            SetBounds(Rect(commands.gameObject), Vector2.zero, Vector2.one);
            ActionButton(commands, "라이어 지목하기", () => OpenPage(Page.Vote));
            ActionButton(commands, "대화 기록 보기", () => OpenPage(Page.History), Card);

            detailPanel = Rect(NewUI("Discussion panel", canvasGo.transform));
            RoundedImage(detailPanel.gameObject, PanelOverlay);
            detailGroup = detailPanel.gameObject.AddComponent<CanvasGroup>();
            detailScroll = CreateScroll(detailPanel, 13, 12);

            loading = NewUI("Loading dialogue", canvasGo.transform);
            SetBounds(Rect(loading), Vector2.zero, Vector2.one);
            loading.AddComponent<Image>().color = Scrim;
            var loadingCard = CardPanel(loading.transform);
            SetBounds(Rect(loadingCard), new Vector2(.31f, .5f), new Vector2(.69f, .5f));
            loadingTitle = Label(loadingCard.transform, "", 33, Gold, FontStyles.Bold);
            loadingMessage = Label(loadingCard.transform, "", 22, Muted);

            var subtitleObject = NewUI("Cinematic subtitle", canvasGo.transform);
            var subtitleRect = Rect(subtitleObject);
            SetBounds(subtitleRect, new Vector2(.07f, 0), new Vector2(.93f, 0));
            subtitleRect.pivot = new Vector2(.5f, 0);
            subtitleRect.anchoredPosition = new Vector2(0, 58);
            subtitleRect.sizeDelta = new Vector2(0, 88);
            RoundedImage(subtitleObject, PanelOverlay).raycastTarget = false;
            subtitleGroup = subtitleObject.AddComponent<CanvasGroup>();
            subtitleGroup.alpha = 0;
            subtitleGroup.blocksRaycasts = false;
            subtitleGroup.interactable = false;
            subtitle = Label(subtitleObject.transform, "", 37, Title, FontStyles.Bold);
            SetBounds(Rect(subtitle.gameObject), Vector2.zero, Vector2.one);
            subtitle.margin = new Vector4(16, 8, 16, 8);
            subtitle.alignment = TextAlignmentOptions.Center;
            subtitle.enableAutoSizing = true;
            subtitle.fontSizeMin = 22;
            subtitle.fontSizeMax = 37;

            var prompt = NewUI("Result confirmation prompt", canvasGo.transform);
            var promptRect = Rect(prompt);
            SetBounds(promptRect, new Vector2(.5f, 0), new Vector2(.5f, 0));
            promptRect.pivot = new Vector2(.5f, 0);
            promptRect.anchoredPosition = new Vector2(0, 16);
            promptRect.sizeDelta = new Vector2(245, 34);
            RoundedImage(prompt, PanelOverlay).raycastTarget = false;
            resultPrompt = Label(prompt.transform, "클릭해서 결과 확인", 21, Title, FontStyles.Bold);
            SetBounds(Rect(resultPrompt.gameObject), Vector2.zero, Vector2.one);
            resultPrompt.alignment = TextAlignmentOptions.Center;
        }

        private void CreateProgressTabs(Transform parent)
        {
            string[] names = { "자료", "제시어", "발언", "투표", "결과" };
            Transform row = ButtonRow(parent);
            PlaceHeader(Rect(row.gameObject), 115, 32);
            row.GetComponent<HorizontalLayoutGroup>().spacing = 5;
            for (int index = 0; index < names.Length; index++)
            {
                var item = NewUI($"Step - {names[index]}", row);
                steps[index] = RoundedImage(item, Card);
                steps[index].raycastTarget = false;
                stepLabels[index] = Label(item.transform, names[index], 16, Muted, FontStyles.Bold);
                SetBounds(Rect(stepLabels[index].gameObject), Vector2.zero, Vector2.one);
                stepLabels[index].alignment = TextAlignmentOptions.Center;
            }
        }

        private ScrollRect CreateScroll(RectTransform parent, float top, float bottom)
        {
            var scrollGo = NewUI("Scroll View", parent);
            var scrollRect = Rect(scrollGo);
            SetBounds(scrollRect, Vector2.zero, Vector2.one);
            scrollRect.offsetMin = new Vector2(23, bottom);
            scrollRect.offsetMax = new Vector2(-25, -top);
            var scroll = scrollGo.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32;

            var viewport = NewUI("Viewport", scrollGo.transform);
            SetBounds(Rect(viewport), Vector2.zero, Vector2.one);
            viewport.AddComponent<Image>().color = Color.clear;
            viewport.AddComponent<RectMask2D>();

            var stack = NewUI("Content", viewport.transform);
            var stackRect = Rect(stack);
            SetBounds(stackRect, Vector2.up, Vector2.one);
            stackRect.pivot = new Vector2(.5f, 1);
            stackRect.anchoredPosition = Vector2.zero;
            Vertical(stack, 11);
            stack.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(0, 0, 3, 8);
            stack.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = Rect(viewport);
            scroll.content = stackRect;

            var bar = NewUI("Scroll bar", scrollGo.transform);
            var barRect = Rect(bar);
            SetBounds(barRect, Vector2.right, Vector2.one);
            barRect.offsetMin = new Vector2(7, 0);
            barRect.offsetMax = new Vector2(12, 0);
            bar.AddComponent<Image>().color = Line;
            var handle = NewUI("Handle", bar.transform);
            SetBounds(Rect(handle), Vector2.zero, Vector2.one);
            var scrollbar = bar.AddComponent<Scrollbar>();
            scrollbar.handleRect = Rect(handle);
            scrollbar.targetGraphic = handle.AddComponent<Image>();
            scrollbar.targetGraphic.color = Gold;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return scroll;
        }

        private static void SetBounds(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private static void PlaceHeader(RectTransform rect, float top, float height)
        {
            SetBounds(rect, Vector2.up, Vector2.one);
            rect.pivot = new Vector2(.5f, 1);
            rect.anchoredPosition = new Vector2(0, -top);
            rect.sizeDelta = new Vector2(-54, height);
        }

        internal void BindSeatExit(Action stand)
        {
            seatExit = stand;
            var button = ActionButton(setupPanel, "자리에서 일어나기", stand, ButtonWood, ignoreBusy: true);
            var rect = Rect(button.gameObject);
            SetBounds(rect, Vector2.zero, Vector2.right);
            rect.offsetMin = new Vector2(25, 16);
            rect.offsetMax = new Vector2(-25, 63);
            Rect(setupScroll.gameObject).offsetMin = new Vector2(23, 76);
        }

        private void OpenPage(Page target)
        {
            if (busy) return;
            page = target;
            error = "";
            Render();
        }

        private void Render()
        {
            bool setup = page == Page.Upload || page == Page.Concepts || page == Page.Loading;
            bool showDetails = page == Page.History || page == Page.Vote || page == Page.Result;
            setupPanel.gameObject.SetActive(setup);
            detailPanel.gameObject.SetActive(showDetails);
            dialogueHud.SetActive(page == Page.Talk);
            bool votePending = page == Page.VotePending;
            loading.SetActive(page == Page.Loading || votePending);
            loadingTitle.text = votePending ? "투표를 확인하고 있어요" : "대사를 준비하고 있어요";
            loadingMessage.text = votePending ? "잠시 후 결과를 공개합니다." : "NPC 6명의 발언을 만들고 정확성을 확인 중이에요.";
            subtitleGroup.gameObject.SetActive(page is Page.Reveal or Page.AwaitResult);
            resultPrompt.transform.parent.gameObject.SetActive(CanConfirmResult());
            if (page != Page.Result) ApplyResultOpacity(1);
            discussionActions.SetActive(page == Page.Discussion);
            stage.SetSetupLayout(setup);
            if (page != Page.Talk) HideSpeechBubble();
            stage.MarkNpc(page == Page.Result ? result.liar : page == Page.Vote ? chosenCandidate : -1,
                page == Page.Result);

            if (page == Page.Loading || (!setup && !showDetails)) return;
            ScrollRect scroll = setup ? setupScroll : detailScroll;
            content = scroll.content;
            for (int i = content.childCount - 1; i >= 0; i--)
            {
                var child = content.GetChild(i).gameObject;
                child.SetActive(false);
                Destroy(child);
            }

            if (setup)
            {
                int currentStep = page == Page.Upload ? 0 : 1;
                for (int index = 0; index < steps.Length; index++)
                {
                    steps[index].color = index == currentStep ? Gold : Card;
                    stepLabels[index].color = index == currentStep ? Panel : Muted;
                }

                statusText.text = busy ? "자료를 읽고 있어요…"
                    : string.IsNullOrEmpty(error) ? "PDF와 두 제시어를 준비하세요." : error;
                statusText.color = string.IsNullOrEmpty(error) ? Muted : Negative;
            }
            if (showDetails)
            {
                if (page == Page.Vote)
                    SetBounds(detailPanel, new Vector2(.10f, .025f), new Vector2(.90f, .355f));
                else
                    SetBounds(detailPanel, new Vector2(.56f, .09f), new Vector2(.975f, .91f));
                if (!string.IsNullOrEmpty(error)) Label(content, error, 20, Negative);
            }

            switch (page)
            {
                case Page.Upload: RenderUpload(); break;
                case Page.Concepts: RenderConcepts(); break;
                case Page.History: RenderHistory(); break;
                case Page.Vote: RenderVote(); break;
                case Page.Result: RenderResult(); break;
            }
            scroll.StopMovement();
            content.anchoredPosition = Vector2.zero;
        }

        private void RenderUpload()
        {
            Label(content, "학습 자료 불러오기", 33, TextColor, FontStyles.Bold);
            Label(content, "PDF에서 제시어 후보를 찾아 토론을 시작합니다.", 22, Muted, preferredHeight: 54);
            var upload = CardPanel(content);
            Label(upload.transform, "텍스트 PDF   ·   최대 40 MB", 19, Gold, FontStyles.Bold);
            if (File.Exists(pdfPath))
            {
                var filename = Label(upload.transform, Path.GetFileName(pdfPath), 24, TextColor, FontStyles.Bold);
                filename.textWrappingMode = TextWrappingModes.NoWrap;
                filename.overflowMode = TextOverflowModes.Ellipsis;
            }
            Input(upload.transform, pdfPath, "PDF 파일을 선택하거나 경로를 입력하세요", value => pdfPath = value);
            var controls = ButtonRow(upload.transform);
            ActionButton(controls, "파일 선택", () =>
            {
#if UNITY_EDITOR
                var selected = UnityEditor.EditorUtility.OpenFilePanel("PDF 선택", "", "pdf");
                if (!string.IsNullOrEmpty(selected)) { pdfPath = selected; error = ""; Render(); }
#else
                error = "빌드 실행 중에는 파일 선택 창이 포함되지 않아. 위 칸에 PDF 절대 경로를 입력해.";
                Render();
#endif
            }, ButtonWood);
            ActionButton(controls, "PDF 업로드", () => RunRequest(() => backend.UploadPdf(pdfPath,
                response => OnUploadSuccess(response), Fail)));
        }

        private void OnUploadSuccess(LiarGameBackend.UploadResponse response)
        {
            concepts = response.concepts ?? Array.Empty<string>();
            selectedFirstConcept = concepts.Length > 0 ? concepts[0] : "";
            selectedSecondConcept = Array.Find(concepts,
                term => !string.Equals(term, selectedFirstConcept, StringComparison.OrdinalIgnoreCase)) ?? "";
            pickingSecondConcept = false;
            busy = false;
            error = "";
            page = Page.Concepts;
            Render();
        }

        private void RenderConcepts()
        {
            Label(content, "제시어 두 개 선택", 33, TextColor, FontStyles.Bold);
            Label(content, "서로 다른 제시어 두 개를 고르세요. 역할별 제시어는 게임마다 무작위로 배정됩니다.",
                21, Muted);
            Label(content, "제시어 1", 21, Gold, FontStyles.Bold);
            Input(content, selectedFirstConcept, "PDF에 나오는 개념", value => selectedFirstConcept = value);
            Label(content, "제시어 2", 21, Gold, FontStyles.Bold);
            Input(content, selectedSecondConcept, "PDF에 나오는 다른 개념", value => selectedSecondConcept = value);
            ActionButton(content, "게임 시작", () =>
            {
                string firstConcept = selectedFirstConcept.Trim();
                string secondConcept = selectedSecondConcept.Trim();
                if (firstConcept.Length < 2 || secondConcept.Length < 2)
                {
                    error = "각 제시어를 두 글자 이상 입력하세요.";
                    Render();
                    return;
                }
                if (string.Equals(firstConcept, secondConcept, StringComparison.OrdinalIgnoreCase))
                {
                    error = "서로 다른 두 제시어를 입력하세요.";
                    Render();
                    return;
                }
                page = Page.Loading;
                RunRequest(() => backend.StartGame(firstConcept, secondConcept, response =>
                {
                    names = response.names;
                    lines = response.lines;
                    progress = response.progress;
                    chosenCandidate = -1;
                    result = null;
                    busy = false;
                    error = "";
                    page = Page.Talk;
                    nextClickAt = Time.unscaledTimeAsDouble + .34;
                    Render();
                    ShowProgress(progress);
                }, Fail));
            });
            if (concepts.Length > 0)
            {
                Label(content, "PDF 추천 제시어", 22, Gold, FontStyles.Bold);
                Transform slots = ButtonRow(content);
                ActionButton(slots, "제시어 1에 넣기", () => { pickingSecondConcept = false; Render(); },
                    pickingSecondConcept ? ButtonWood : Selected);
                ActionButton(slots, "제시어 2에 넣기", () => { pickingSecondConcept = true; Render(); },
                    pickingSecondConcept ? Selected : ButtonWood);
            }

            string activeConcept = pickingSecondConcept ? selectedSecondConcept : selectedFirstConcept;
            Transform row = null;
            for (int index = 0; index < concepts.Length; index++)
            {
                if (index % 2 == 0) row = ButtonRow(content);
                string picked = concepts[index];
                ActionButton(row, (activeConcept == picked ? "●  " : "○  ") + picked, () =>
                {
                    if (pickingSecondConcept) selectedSecondConcept = picked;
                    else selectedFirstConcept = picked;
                    Render();
                }, activeConcept == picked ? Selected : ButtonWood);
            }
            ActionButton(content, "처음으로", () => ResetGame(false), Card);
        }

        private bool CanConfirmResult() => page == Page.AwaitResult
            && Time.unscaledTimeAsDouble >= resultClickAfter;

        private void OnStageClick(Vector2 pointer, bool pressedAfterReveal)
        {
            if (busy) return;
            if (page == Page.AwaitResult)
            {
                if (pressedAfterReveal && CanConfirmResult() && resultCinematic.ConfirmResult())
                    RevealResult();
                return;
            }
            if (page == Page.Vote)
            {
                if (stage.TryPickNpc(pointer, out int index)) SelectNpc(index);
                return;
            }
            if (page != Page.Talk || acknowledging || Time.unscaledTimeAsDouble < nextClickAt) return;

            nextClickAt = Time.unscaledTimeAsDouble + .34;
            int target = progress + 1;
            acknowledging = true;
            error = "";
            if (target <= lines.Length) ShowProgress(target);
            backend.AcknowledgeTurn(target, response =>
            {
                acknowledging = false;
                progress = response.progress;
                if (!response.done) return;
                page = Page.Discussion;
                Render();
            }, message =>
            {
                acknowledging = false;
                error = message;
                ShowProgress(progress);
            });
        }

        private void ShowProgress(int position)
        {
            var line = lines[position - 1];
            ShowSpeechBubble(line.speaker, names[line.speaker], line.text);
            dialogueStatus.text = string.IsNullOrEmpty(error)
                ? $"{position}/{lines.Length} · 클릭하여 {(position == lines.Length ? "대화 끝내기" : "다음 발언")}"
                : "진행을 확인하지 못했어요. 다시 클릭해 주세요.";
        }

        private void RenderHistory()
        {
            ActionButton(content, "대화 기록 닫기", () => OpenPage(Page.Discussion), ButtonWood);
            foreach (var line in lines)
            {
                var card = CardPanel(content);
                Label(card.transform, names[line.speaker], 21, Gold, FontStyles.Bold);
                Label(card.transform, line.text, 22);
            }
        }

        private void SelectNpc(int index)
        {
            if (index < 0 || index >= names.Length) return;
            chosenCandidate = index;
            Render();
        }

        private void RenderVote()
        {
            Label(content, chosenCandidate < 0 ? "라이어를 지목해 주세요" : "선택한 NPC · " + names[chosenCandidate],
                29, Gold, FontStyles.Bold);
            Transform choices = ButtonRow(content);
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                ActionButton(choices, names[index], () => SelectNpc(index), index == chosenCandidate ? Selected : ButtonWood);
            }
            var actions = ButtonRow(content);
            ActionButton(actions, "돌아가기", () => OpenPage(Page.Discussion), Card);
            var confirm = ActionButton(actions, "투표 확정", () => SubmitVote(chosenCandidate));
            confirm.interactable = !busy && chosenCandidate >= 0;
        }

        private void SubmitVote(int index)
        {
            if (page != Page.Vote || busy || index < 0 || index >= names.Length) return;
            page = Page.VotePending;
            RunRequest(() => backend.Vote(index, response =>
            {
                if (page != Page.VotePending || !isActiveAndEnabled) return;
                result = response;
                busy = false;
                error = "";
                page = Page.Reveal;
                Render();
                SetSubtitle("");
                subtitle.fontSizeMin = 22;
                subtitle.fontSizeMax = 37;
                resultCinematic.Begin(stage, response.chosen, response.correct, SetSubtitle, WaitForResultClick);
            }, Fail));
        }

        private void SetSubtitle(string text)
        {
            subtitle.text = text;
            subtitleGroup.alpha = string.IsNullOrEmpty(text) ? 0 : 1;
        }

        private void WaitForResultClick()
        {
            if (!isActiveAndEnabled || page != Page.Reveal) return;
            subtitle.fontSizeMin = 28;
            subtitle.fontSizeMax = 51;
            resultClickAfter = Time.unscaledTimeAsDouble + .23;
            page = Page.AwaitResult;
            Render();
        }

        private void RevealResult()
        {
            SetSubtitle("");
            resultFadeStarted = Time.unscaledTimeAsDouble;
            ApplyResultOpacity(0);
            page = Page.Result;
            Render();
        }

        private void Update()
        {
            if (page == Page.AwaitResult)
            {
                var prompt = resultPrompt.transform.parent.gameObject;
                if (!prompt.activeSelf && CanConfirmResult()) prompt.SetActive(true);
                return;
            }
            if (page != Page.Result || resultFadeStarted < 0) return;
            float progress = (float)((Time.unscaledTimeAsDouble - resultFadeStarted) / ResultFadeSeconds);
            ApplyResultOpacity(Mathf.SmoothStep(0, 1, progress));
            if (progress >= 1) resultFadeStarted = -1;
        }

        private void ApplyResultOpacity(float opacity)
        {
            detailGroup.alpha = opacity;
            detailGroup.interactable = opacity >= 1;
            detailGroup.blocksRaycasts = opacity >= 1;
        }

        private void RenderResult()
        {
            Label(content, result.correct ? "정답입니다!" : "오답입니다!",
                31, result.correct ? Gold : Negative, FontStyles.Bold);
            Label(content, $"내 선택 · {result.chosen_name}    실제 라이어 · {result.liar_name}", 21, Muted);
            var comparison = CardPanel(content);
            Label(comparison.transform, "공통 제시어 · " + result.concept, 23, Gold, FontStyles.Bold);
            Label(comparison.transform, "라이어 제시어 · " + result.liar_concept, 23, Gold, FontStyles.Bold);
            Label(comparison.transform, "핵심 차이", 23, Gold, FontStyles.Bold);
            Label(comparison.transform, result.difference, 21);
            var actions = ButtonRow(content);
            ActionButton(actions, "다시 플레이", () => ResetGame(true));
            if (seatExit != null) ActionButton(actions, "나가기", seatExit, ButtonWood);
        }

        private void RunRequest(Action action)
        {
            if (busy) return;
            busy = true; error = ""; Render();
            try { action(); }
            catch (Exception e) { Fail(e.Message); }
        }

        private void Fail(string message)
        {
            busy = false;
            error = message;
            if (page == Page.Loading) page = Page.Concepts;
            else if (page == Page.VotePending) page = Page.Vote;
            Debug.LogWarning("[LiarGame] " + message);
            Render();
        }

        private void ResetGame(bool reusePdf)
        {
            busy = false;
            acknowledging = false;
            error = "";
            if (!reusePdf)
            {
                selectedFirstConcept = "";
                selectedSecondConcept = "";
                concepts = Array.Empty<string>();
                pickingSecondConcept = false;
            }
            lines = Array.Empty<LiarGameBackend.NpcMessage>();
            result = null;
            progress = 0;
            chosenCandidate = -1;
            page = reusePdf ? Page.Concepts : Page.Upload;
            Render();
        }
    }

    internal sealed class LiarStageClickTarget : MonoBehaviour, IPointerDownHandler, IPointerClickHandler
    {
        internal Action<Vector2, bool> Clicked;
        internal Func<bool> CanConfirmResult;
        private int? resultPointerId;

        public void OnPointerDown(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            // A press from a previous shot must stay ineligible even if it is released on the final shot.
            resultPointerId = CanConfirmResult?.Invoke() == true ? eventData.pointerId : null;
        }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            bool pressedAfterReveal = resultPointerId == eventData.pointerId;
            resultPointerId = null;
            Clicked?.Invoke(eventData.position, pressedAfterReveal);
        }
    }
}
