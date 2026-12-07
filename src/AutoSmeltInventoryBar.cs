using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace AutoSmeltInBag
{
    /// <summary>
    /// Clean, pixel-accurate Bottom Dock UGUI control bar mounted flush beneath
    /// UIInventoryWindow.windowTrans's flat bottom edge.
    /// Zero whole-window cloning, zero flipped transforms, zero HDR text blow-out.
    /// </summary>
    public sealed class AutoSmeltInventoryBar
    {
        public const string BarObjectName = "AutoSmeltBottomBar";
        private const string LegacyTopBarObjectName = "AutoSmeltInBag_TopDockBar";

        private const int ArcSmelterItemId = 2302;
        private const int AccumulatorEmptyItemId = 2206;
        private const int AccumulatorFullItemId = 2207;

        private const float BarHeight = 58f;
        private const float BottomGapY = 4f;
        private const float SlotSize = 44f;
        private const float MainIconSize = 30f;

        // Exact palette from spec
        private static readonly Color PanelBgColor = new Color(0.035f, 0.115f, 0.16f, 0.94f);
        private static readonly Color PanelBorderColor = new Color(0.32f, 0.62f, 0.74f, 0.55f);

        private static readonly Color TitleTextColor = new Color(0.72f, 0.88f, 0.95f, 0.92f);
        private static readonly Color DividerColor = new Color(0.40f, 0.72f, 0.85f, 0.25f);

        private static readonly Color SlotBgColor = new Color(0.06f, 0.15f, 0.20f, 0.95f);
        private static readonly Color SlotBorderNormal = new Color(0.28f, 0.54f, 0.65f, 0.40f);
        private static readonly Color SlotBorderHover = new Color(0.45f, 0.85f, 1.00f, 0.90f);
        private static readonly Color SlotBorderPress = new Color(0.32f, 0.72f, 0.88f, 0.95f);

        private static readonly Color IconActiveColor = Color.white;
        private static readonly Color IconPausedColor = new Color(0.65f, 0.72f, 0.76f, 0.38f);
        private static readonly Color IconPausedHoverColor = new Color(0.78f, 0.84f, 0.88f, 0.62f);

        private static readonly Color OreBadgeBgColor = new Color(5f / 255f, 12f / 255f, 18f / 255f, 0.85f);
        private static readonly Color OreBadgeIconPausedColor = new Color(0.75f, 0.82f, 0.86f, 0.55f);
        private static readonly Color BranchBadgeTextColor = new Color(0.78f, 0.94f, 1.00f, 0.95f);

        // Layer 4: 2px bottom LED indicator colors
        private static readonly Color LedActiveCyan = new Color(0.220f, 0.847f, 1.000f, 1.0f);   // #38D8FF
        private static readonly Color LedWarnAmber = new Color(1.000f, 0.659f, 0.149f, 1.0f);    // #FFA826
        private static readonly Color LedPausedDim = new Color(0.20f, 0.28f, 0.33f, 0.40f);

        private sealed class SlotButtonView
        {
            public GameObject RootObject;
            public UIButton Button;
            public Image BgImage;
            public Image BorderImage;
            public Image MainIconImage;
            public Image LedImage;
            // Ore-only sub-elements (null on global buttons)
            public OreSmeltGroup Group;
            public GameObject OreBadgeRoot;
            public Image OreBadgeIconImage;
            public Text BranchBadgeText;
        }

        private readonly AutoSmeltEngine _engine;
        private readonly ManualLogSource _logger;
        private readonly List<SlotButtonView> _oreSlots = new List<SlotButtonView>(8);
        private readonly List<SmeltOption> _unlockedScratch = new List<SmeltOption>(4);

        private UIInventoryWindow _boundWindow;
        private RectTransform _barRoot;
        private RectTransform _contentRoot;
        private HorizontalLayoutGroup _contentLayout;

        private SlotButtonView _masterSlot;
        private SlotButtonView _energySlot;

        private Font _vanillaFont;
        private string _vanillaFontSource = "(none)";
        private UIButton.AudioSettings _vanillaAudios;
        private Texture2D _borderTexture;
        private Sprite _borderSprite;

        private bool _isOpen;
        private bool _eventsBound;

        public AutoSmeltInventoryBar(AutoSmeltEngine engine, ManualLogSource logger)
        {
            _engine = engine;
            _logger = logger;
        }

        public void OnInventoryOpened(UIInventoryWindow window)
        {
            if (window == null || window.windowTrans == null)
                return;

            _engine.EnsureCatalogInitialized();
            if (!_engine.Catalog.IsInitialized)
                return;

            EnsureCreated(window);
            if (_barRoot == null)
                return;

            _isOpen = true;

            Player player = window.player ?? GameMain.mainPlayer;
            if (player != null)
            {
                _engine.RecordSeenOresFromPackage(player.package);
                _engine.SyncLiveLowEnergyState(player);
            }

            RefreshAllVisuals(updateHoverTips: false);
        }

        public void OnInventoryClosed()
        {
            _isOpen = false;
        }

        public void OnRecipeUnlocked()
        {
            if (!_isOpen || _boundWindow == null || !_boundWindow.active || _barRoot == null)
                return;

            RefreshAllVisuals(updateHoverTips: true);
        }

        public void OnSaveEnded()
        {
            _isOpen = false;
        }

        public void Destroy()
        {
            UnbindEngineEvents();
            UnbindButtonHandlers();

            _oreSlots.Clear();
            if (_barRoot != null)
            {
                UnityEngine.Object.Destroy(_barRoot.gameObject);
            }

            if (_borderSprite != null)
            {
                UnityEngine.Object.Destroy(_borderSprite);
                _borderSprite = null;
            }
            if (_borderTexture != null)
            {
                UnityEngine.Object.Destroy(_borderTexture);
                _borderTexture = null;
            }

            _barRoot = null;
            _contentRoot = null;
            _contentLayout = null;
            _masterSlot = null;
            _energySlot = null;
            _boundWindow = null;
            _vanillaFont = null;
            _isOpen = false;
        }

        private void EnsureCreated(UIInventoryWindow window)
        {
            if (_barRoot != null && ReferenceEquals(_boundWindow, window))
            {
                EnsureOreSlotsBuilt();
                return;
            }

            Destroy();

            RectTransform parentTrans = window.windowTrans;

            // Remove any leftover bar objects from previous versions or reloads
            DestroyChildIfExists(parentTrans, BarObjectName);
            DestroyChildIfExists(parentTrans, LegacyTopBarObjectName);

            _boundWindow = window;
            _vanillaFont = ResolveCleanVanillaFont(window, out _vanillaFontSource);
            _vanillaAudios = ResolveVanillaButtonAudios(window);
            EnsureHollowBorderSprite();

            // 1. Pure Bottom Dock container flush below UIInventoryWindow.windowTrans flat bottom edge
            var barGo = new GameObject(BarObjectName, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            _barRoot = barGo.GetComponent<RectTransform>();
            _barRoot.SetParent(parentTrans, false);
            ResetTransform(_barRoot);
            _barRoot.anchorMin = new Vector2(0f, 0f);
            _barRoot.anchorMax = new Vector2(1f, 0f);
            _barRoot.pivot = new Vector2(0.5f, 1f);
            _barRoot.anchoredPosition = new Vector2(0f, -BottomGapY);
            _barRoot.sizeDelta = new Vector2(0f, BarHeight);

            Image barBg = barGo.GetComponent<Image>();
            barBg.sprite = null;
            barBg.material = null;
            barBg.color = PanelBgColor;
            barBg.raycastTarget = true;

            // Crisp 1px outer tech cyan border (hollow sliced sprite, zero corner artifacts)
            var barBorderGo = new GameObject("OuterBorder", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            RectTransform barBorderRt = barBorderGo.GetComponent<RectTransform>();
            barBorderRt.SetParent(_barRoot, false);
            ResetTransform(barBorderRt);
            StretchFill(barBorderRt);

            Image barBorderImg = barBorderGo.GetComponent<Image>();
            barBorderImg.sprite = _borderSprite;
            barBorderImg.type = Image.Type.Sliced;
            barBorderImg.material = null;
            barBorderImg.color = PanelBorderColor;
            barBorderImg.raycastTarget = false;

            // 2. Horizontal content container (exact 58 - 7 - 7 = 44px inner height)
            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            _contentRoot = contentGo.GetComponent<RectTransform>();
            _contentRoot.SetParent(_barRoot, false);
            ResetTransform(_contentRoot);
            StretchFill(_contentRoot);

            _contentLayout = contentGo.GetComponent<HorizontalLayoutGroup>();
            _contentLayout.padding = new RectOffset(16, 16, 7, 7);
            _contentLayout.spacing = 8f;
            _contentLayout.childAlignment = TextAnchor.MiddleLeft;
            _contentLayout.childControlWidth = false;
            _contentLayout.childControlHeight = false;
            _contentLayout.childForceExpandWidth = false;
            _contentLayout.childForceExpandHeight = false;

            // 3. Clean title label ("便携熔炉") with material = null (zero HDR overexposure)
            CreateTitleLabel(_contentRoot);

            // 4. Global 44x44 square buttons: [Master Switch] & [Energy Switch]
            _masterSlot = CreateStandardSlotButton(_contentRoot, "MasterSwitchSlot", includeOreBadges: false, group: null, dataIndex: 0);
            _masterSlot.MainIconImage.sprite = GetItemSprite(ArcSmelterItemId);
            _masterSlot.Button.onClick += OnMasterSwitchClicked;

            _energySlot = CreateStandardSlotButton(_contentRoot, "EnergySwitchSlot", includeOreBadges: false, group: null, dataIndex: 0);
            _energySlot.MainIconImage.sprite = GetItemSprite(AccumulatorFullItemId);
            _energySlot.Button.onClick += OnEnergySwitchClicked;

            // 5. Crisp 1x32 vertical cyan divider
            CreateVerticalDivider(_contentRoot);

            // 6. Dynamic 44x44 ore slots
            EnsureOreSlotsBuilt();

            BindEngineEvents();

            _logger.LogInfo(
                $"[UI] Mounted {BarObjectName} on {GetHierarchyPath(parentTrans)} (Bottom Dock, y=-{BottomGapY}px, height={BarHeight}px, font={_vanillaFontSource})");
        }

        private void CreateTitleLabel(RectTransform parent)
        {
            var go = new GameObject("TitleText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text), typeof(LayoutElement));
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            ResetTransform(rt);
            rt.sizeDelta = new Vector2(64f, SlotSize);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 64f;
            le.preferredHeight = SlotSize;

            Text text = go.GetComponent<Text>();
            ConfigureCleanVanillaText(text, fontSize: 14, TitleTextColor, TextAnchor.MiddleLeft, shadowAlpha: 0.65f);
            text.text = "便携熔炉";
            text.raycastTarget = false;
        }

        private void CreateVerticalDivider(RectTransform parent)
        {
            var go = new GameObject("Divider", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(LayoutElement));
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            ResetTransform(rt);
            rt.sizeDelta = new Vector2(1f, 32f);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = 1f;
            le.preferredHeight = 32f;

            Image img = go.GetComponent<Image>();
            img.sprite = null;
            img.material = null;
            img.color = DividerColor;
            img.raycastTarget = false;
        }

        private void EnsureOreSlotsBuilt()
        {
            if (_contentRoot == null || !_engine.Catalog.IsInitialized)
                return;

            if (_oreSlots.Count == _engine.Catalog.Groups.Count)
                return;

            for (int i = 0; i < _oreSlots.Count; i++)
            {
                SlotButtonView existing = _oreSlots[i];
                if (existing.Button != null)
                {
                    existing.Button.onClick -= OnOreSlotLeftClicked;
                    existing.Button.onRightClick -= OnOreSlotRightClicked;
                }
                if (existing.RootObject != null)
                {
                    UnityEngine.Object.Destroy(existing.RootObject);
                }
            }
            _oreSlots.Clear();

            for (int i = 0; i < _engine.Catalog.Groups.Count; i++)
            {
                OreSmeltGroup group = _engine.Catalog.Groups[i];
                SlotButtonView slot = CreateStandardSlotButton(
                    _contentRoot,
                    $"OreSlot_{group.OreItemId}",
                    includeOreBadges: true,
                    group: group,
                    dataIndex: i);

                slot.Button.onClick += OnOreSlotLeftClicked;
                slot.Button.onRightClick += OnOreSlotRightClicked;
                _oreSlots.Add(slot);
            }
        }

        /// <summary>
        /// Builds the clean 4-layer 44x44 standard inventory slot button:
        /// Layer 1: 44x44 dark cyan-slate base + 1px crisp border (hover-reactive via UIButton.transitions)
        /// Layer 2: Centered 30x30 main icon (preserveAspect = true)
        /// Layer 3: (Ore slots only) Top-left 16x16 raw ore badge + top-right 10px branch ratio ("1/3")
        /// Layer 4: Bottom 40x2px tech LED status bar
        /// </summary>
        private SlotButtonView CreateStandardSlotButton(
            RectTransform parent,
            string name,
            bool includeOreBadges,
            OreSmeltGroup group,
            int dataIndex)
        {
            // Layer 1a: Root 44x44 background + Button + UIButton
            var go = new GameObject(
                name,
                typeof(RectTransform),
                typeof(CanvasRenderer),
                typeof(Image),
                typeof(Button),
                typeof(UIButton),
                typeof(LayoutElement));

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            ResetTransform(rt);
            rt.anchorMin = new Vector2(0f, 0.5f);
            rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(SlotSize, SlotSize);

            LayoutElement le = go.GetComponent<LayoutElement>();
            le.preferredWidth = SlotSize;
            le.preferredHeight = SlotSize;

            Image bgImg = go.GetComponent<Image>();
            bgImg.sprite = null;
            bgImg.material = null;
            bgImg.color = SlotBgColor;
            bgImg.raycastTarget = true;

            // Layer 1b: 1px crisp square border
            var borderGo = new GameObject("SlotBorder", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            RectTransform borderRt = borderGo.GetComponent<RectTransform>();
            borderRt.SetParent(rt, false);
            ResetTransform(borderRt);
            StretchFill(borderRt);

            Image borderImg = borderGo.GetComponent<Image>();
            borderImg.sprite = _borderSprite;
            borderImg.type = Image.Type.Sliced;
            borderImg.material = null;
            borderImg.color = SlotBorderNormal;
            borderImg.raycastTarget = false;

            // Layer 2: Centered 30x30 main icon (strictly inside 44x44)
            var mainIconGo = new GameObject("MainIcon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            RectTransform mainIconRt = mainIconGo.GetComponent<RectTransform>();
            mainIconRt.SetParent(rt, false);
            ResetTransform(mainIconRt);
            mainIconRt.anchorMin = new Vector2(0.5f, 0.5f);
            mainIconRt.anchorMax = new Vector2(0.5f, 0.5f);
            mainIconRt.pivot = new Vector2(0.5f, 0.5f);
            mainIconRt.anchoredPosition = new Vector2(0f, 1f);
            mainIconRt.sizeDelta = new Vector2(MainIconSize, MainIconSize);

            Image mainIconImg = mainIconGo.GetComponent<Image>();
            mainIconImg.material = null;
            mainIconImg.preserveAspect = true;
            mainIconImg.color = IconActiveColor;
            mainIconImg.raycastTarget = false;

            // Layer 3: Ore slot badges (strictly inside 44x44)
            GameObject oreBadgeRoot = null;
            Image oreBadgeIconImg = null;
            Text branchBadgeText = null;

            if (includeOreBadges && group != null)
            {
                // Top-left 16x16 dark backing at (2, -2) + 14x14 centered raw ore sprite
                var badgeBgGo = new GameObject("OreBadgeBg", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                RectTransform badgeBgRt = badgeBgGo.GetComponent<RectTransform>();
                badgeBgRt.SetParent(rt, false);
                ResetTransform(badgeBgRt);
                badgeBgRt.anchorMin = new Vector2(0f, 1f);
                badgeBgRt.anchorMax = new Vector2(0f, 1f);
                badgeBgRt.pivot = new Vector2(0f, 1f);
                badgeBgRt.anchoredPosition = new Vector2(2f, -2f);
                badgeBgRt.sizeDelta = new Vector2(16f, 16f);

                Image badgeBgImg = badgeBgGo.GetComponent<Image>();
                badgeBgImg.sprite = null;
                badgeBgImg.material = null;
                badgeBgImg.color = OreBadgeBgColor;
                badgeBgImg.raycastTarget = false;

                var badgeIconGo = new GameObject("OreBadgeIcon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
                RectTransform badgeIconRt = badgeIconGo.GetComponent<RectTransform>();
                badgeIconRt.SetParent(badgeBgRt, false);
                ResetTransform(badgeIconRt);
                badgeIconRt.anchorMin = new Vector2(0.5f, 0.5f);
                badgeIconRt.anchorMax = new Vector2(0.5f, 0.5f);
                badgeIconRt.pivot = new Vector2(0.5f, 0.5f);
                badgeIconRt.anchoredPosition = Vector2.zero;
                badgeIconRt.sizeDelta = new Vector2(14f, 14f);

                oreBadgeIconImg = badgeIconGo.GetComponent<Image>();
                oreBadgeIconImg.sprite = GetItemSprite(group.OreItemId);
                oreBadgeIconImg.material = null;
                oreBadgeIconImg.preserveAspect = true;
                oreBadgeIconImg.color = Color.white;
                oreBadgeIconImg.raycastTarget = false;
                oreBadgeRoot = badgeBgGo;

                // Top-right 10px multi-branch counter at (-3, -2), strictly upright inside slot
                var branchGo = new GameObject("BranchBadgeText", typeof(RectTransform), typeof(CanvasRenderer), typeof(Text));
                RectTransform branchRt = branchGo.GetComponent<RectTransform>();
                branchRt.SetParent(rt, false);
                ResetTransform(branchRt);
                branchRt.anchorMin = new Vector2(1f, 1f);
                branchRt.anchorMax = new Vector2(1f, 1f);
                branchRt.pivot = new Vector2(1f, 1f);
                branchRt.anchoredPosition = new Vector2(-3f, -2f);
                branchRt.sizeDelta = new Vector2(22f, 12f);

                branchBadgeText = branchGo.GetComponent<Text>();
                ConfigureCleanVanillaText(branchBadgeText, fontSize: 10, BranchBadgeTextColor, TextAnchor.UpperRight, shadowAlpha: 0.85f);
                branchBadgeText.raycastTarget = false;
                branchGo.SetActive(false);
            }

            // Layer 4: Bottom 40x2px tech LED status bar
            var ledGo = new GameObject("StatusLed", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            RectTransform ledRt = ledGo.GetComponent<RectTransform>();
            ledRt.SetParent(rt, false);
            ResetTransform(ledRt);
            ledRt.anchorMin = new Vector2(0.5f, 0f);
            ledRt.anchorMax = new Vector2(0.5f, 0f);
            ledRt.pivot = new Vector2(0.5f, 0f);
            ledRt.anchoredPosition = new Vector2(0f, 1f);
            ledRt.sizeDelta = new Vector2(40f, 2f);

            Image ledImg = ledGo.GetComponent<Image>();
            ledImg.sprite = null;
            ledImg.material = null;
            ledImg.color = LedActiveCyan;
            ledImg.raycastTarget = false;

            // Wire native Unity Button + DSP UIButton (audio, hover transitions, native sci-fi Tooltip)
            Button unityBtn = go.GetComponent<Button>();
            unityBtn.onClick = new Button.ButtonClickedEvent();
            unityBtn.transition = Selectable.Transition.None;
            unityBtn.interactable = true;

            UIButton uiBtn = go.GetComponent<UIButton>();
            uiBtn.button = unityBtn;
            uiBtn.eventReceiver = null;
            uiBtn.input = null;
            uiBtn.data = dataIndex;
            uiBtn.highlighted = false;
            uiBtn.audios = _vanillaAudios;

            // Native UIButtonTip: pops cleanly above the hovered button so it never covers the slot or clips off bottom edge
            uiBtn.tips.simpleGeneralTipPrefab = null;
            uiBtn.tips.itemId = 0;
            uiBtn.tips.itemCount = 0;
            uiBtn.tips.itemInc = 0;
            uiBtn.tips.type = UIButton.ItemTipType.None;
            uiBtn.tips.corner = 8; // Top-center above slot
            uiBtn.tips.offset = new Vector2(0f, 8f);
            uiBtn.tips.delay = 0.22f;
            uiBtn.tips.width = 270;
            uiBtn.tips.topLevel = true;
            uiBtn.tipTitleFormatString = null;
            uiBtn.tipTextFormatString = null;

            uiBtn.transitions = new[]
            {
                // Transition 0: 1px border highlight on hover/press
                new UIButton.Transition
                {
                    target = borderImg,
                    damp = 0.3f,
                    mouseoverSize = 1f,
                    pressedSize = 1f,
                    normalColor = SlotBorderNormal,
                    mouseoverColor = SlotBorderHover,
                    pressedColor = SlotBorderPress,
                    disabledColor = SlotBorderNormal,
                    highlightSizeMultiplier = 1f,
                    highlightColorMultiplier = 1f,
                    highlightAlphaMultiplier = 1f,
                    highlightColorOverride = Color.clear
                },
                // Transition 1: Subtle main icon hover scale (max 31.5px, stays strictly inside 44x44)
                new UIButton.Transition
                {
                    target = mainIconImg,
                    damp = 0.3f,
                    mouseoverSize = 1.05f,
                    pressedSize = 0.95f,
                    normalColor = IconActiveColor,
                    mouseoverColor = IconActiveColor,
                    pressedColor = IconActiveColor,
                    disabledColor = IconPausedColor,
                    highlightSizeMultiplier = 1f,
                    highlightColorMultiplier = 1f,
                    highlightAlphaMultiplier = 1f,
                    highlightColorOverride = Color.clear
                }
            };

            return new SlotButtonView
            {
                RootObject = go,
                Button = uiBtn,
                BgImage = bgImg,
                BorderImage = borderImg,
                MainIconImage = mainIconImg,
                LedImage = ledImg,
                Group = group,
                OreBadgeRoot = oreBadgeRoot,
                OreBadgeIconImage = oreBadgeIconImg,
                BranchBadgeText = branchBadgeText
            };
        }

        private void OnMasterSwitchClicked(int _)
        {
            AutoSmeltConfig cfg = _engine.Config;
            cfg.Enabled.Value = !cfg.Enabled.Value;
            _engine.Telemetry.AddLog("设置", $"便携熔炉总开关 -> {(cfg.Enabled.Value ? "已启用" : "已暂停")}");
            RefreshAllVisuals(updateHoverTips: true);
        }

        private void OnEnergySwitchClicked(int _)
        {
            AutoSmeltConfig cfg = _engine.Config;
            cfg.UseMechaEnergy.Value = !cfg.UseMechaEnergy.Value;
            _engine.SyncLiveLowEnergyState(_boundWindow?.player ?? GameMain.mainPlayer);
            _engine.Telemetry.AddLog("设置", $"机甲供能开关 -> {(cfg.UseMechaEnergy.Value ? "开启(20%锁)" : "无消耗模式")}");
            RefreshAllVisuals(updateHoverTips: true);
        }

        private void OnOreSlotLeftClicked(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _oreSlots.Count)
                return;

            SlotButtonView slot = _oreSlots[slotIndex];
            OreSmeltGroup group = slot.Group;
            GameHistoryData history = GameMain.history;
            bool mockUnlock = _engine.DebugMockUnlockAllBranches;

            CollectUnlockedOptions(group, history, mockUnlock, _unlockedScratch);
            if (_unlockedScratch.Count == 0)
                return;

            AutoSmeltConfig cfg = _engine.Config;
            bool isEnabled = cfg.IsOreEnabled(group);

            if (!isEnabled)
            {
                cfg.SetOreEnabled(group.OreItemId, true);
                _engine.Telemetry.AddLog("设置", $"{group.OreName} -> 恢复启用");
            }
            else if (_unlockedScratch.Count == 1)
            {
                cfg.SetOreEnabled(group.OreItemId, false);
                _engine.Telemetry.AddLog("设置", $"{group.OreName} -> 已暂停");
            }
            else
            {
                int preferredOutput = cfg.GetPreferredTargetOutput(group);
                SmeltOption currentEffective = _engine.Catalog.ResolveEffectiveOption(
                    group, preferredOutput, history, mockUnlock, out _, out _);

                int currentIndex = 0;
                if (currentEffective != null)
                {
                    for (int i = 0; i < _unlockedScratch.Count; i++)
                    {
                        if (_unlockedScratch[i].OutputItemId == currentEffective.OutputItemId)
                        {
                            currentIndex = i;
                            break;
                        }
                    }
                }

                SmeltOption nextOpt = _unlockedScratch[(currentIndex + 1) % _unlockedScratch.Count];
                cfg.SelectTargetAndEnable(group.OreItemId, nextOpt.OutputItemId);
                _engine.Telemetry.AddLog("设置", $"{group.OreName} 目标切换 -> {nextOpt.OutputName}");
            }

            RefreshOreSlot(slot, history, updateHoverTip: true);
        }

        private void OnOreSlotRightClicked(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= _oreSlots.Count)
                return;

            SlotButtonView slot = _oreSlots[slotIndex];
            OreSmeltGroup group = slot.Group;
            GameHistoryData history = GameMain.history;
            bool mockUnlock = _engine.DebugMockUnlockAllBranches;

            CollectUnlockedOptions(group, history, mockUnlock, _unlockedScratch);
            if (_unlockedScratch.Count == 0)
                return;

            AutoSmeltConfig cfg = _engine.Config;
            bool nextEnabled = !cfg.IsOreEnabled(group);
            cfg.SetOreEnabled(group.OreItemId, nextEnabled);
            _engine.Telemetry.AddLog("设置", $"{group.OreName} -> {(nextEnabled ? "恢复启用" : "右键暂停")}");

            RefreshOreSlot(slot, history, updateHoverTip: true);
        }

        private void OnEngineLowEnergyLockChanged()
        {
            if (!_isOpen || _boundWindow == null || !_boundWindow.active || _barRoot == null)
                return;

            // Update both energy switch LED and active ore slot LEDs to reflect amber sleep protection
            RefreshAllVisuals(updateHoverTips: true);
        }

        private void OnEngineSeenOresChanged()
        {
            if (!_isOpen || _boundWindow == null || !_boundWindow.active || _barRoot == null)
                return;

            RefreshAllVisuals(updateHoverTips: false);
        }

        private void RefreshAllVisuals(bool updateHoverTips)
        {
            if (_barRoot == null)
                return;

            EnsureOreSlotsBuilt();
            RefreshMasterSlot(updateHoverTips);
            RefreshEnergySlot(updateHoverTips);

            GameHistoryData history = GameMain.history;
            int visibleOres = 0;
            for (int i = 0; i < _oreSlots.Count; i++)
            {
                if (RefreshOreSlot(_oreSlots[i], history, updateHoverTips))
                {
                    visibleOres++;
                }
            }

            AdjustHorizontalFit(visibleOres);
        }

        /// <summary>
        /// Keeps spec padding(16,16,7,7) and spacing=8 whenever slots fit;
        /// gently tightens spacing only if 8 ores are simultaneously visible on a narrow 10-col bag so zero slots clip.
        /// </summary>
        private void AdjustHorizontalFit(int visibleOres)
        {
            if (_contentLayout == null || _boundWindow?.windowTrans == null)
                return;

            float barWidth = _boundWindow.windowTrans.sizeDelta.x;
            if (barWidth <= 100f)
                barWidth = _barRoot.rect.width;

            // Standard spec width: 16*2 + 64 + 44*2 + 1 + visibleOres*44 + (visibleOres + 3)*8
            float neededStandard = 32f + 64f + 88f + 1f + visibleOres * SlotSize + (visibleOres + 3) * 8f;
            if (barWidth <= 0f || neededStandard <= barWidth)
            {
                _contentLayout.padding.left = 16;
                _contentLayout.padding.right = 16;
                _contentLayout.spacing = 8f;
            }
            else
            {
                _contentLayout.padding.left = 10;
                _contentLayout.padding.right = 10;
                _contentLayout.spacing = 5f;
            }
        }

        private void RefreshMasterSlot(bool updateHoverTip)
        {
            if (_masterSlot == null)
                return;

            AutoSmeltConfig cfg = _engine.Config;
            bool enabled = cfg.Enabled.Value;
            bool lowLocked = enabled && cfg.UseMechaEnergy.Value && _engine.Telemetry.IsLowEnergyLocked;

            Player player = _boundWindow?.player ?? GameMain.mainPlayer;
            float repSpeed = player?.mecha != null ? player.mecha.replicateSpeed : 1f;
            int batchCap = Mathf.Max(1, Mathf.RoundToInt(cfg.BaseBatchesPerTick.Value * repSpeed));
            float intervalSec = cfg.ScanIntervalTicks.Value / 60f;

            if (enabled)
            {
                ApplySlotState(
                    _masterSlot,
                    iconNormal: IconActiveColor,
                    iconHover: IconActiveColor,
                    ledColor: lowLocked ? LedWarnAmber : LedActiveCyan,
                    highlighted: true);

                _masterSlot.Button.tips.tipTitle = "便携熔炉：已启用";
                _masterSlot.Button.tips.tipText =
                    $"扫描周期：每 {intervalSec:F2} 秒\n" +
                    $"单轮吞吐上限：{batchCap} 批（随合成速度 {repSpeed:F2}x 成长）\n\n" +
                    "左键：暂停全局自动熔炼";
            }
            else
            {
                ApplySlotState(
                    _masterSlot,
                    iconNormal: IconPausedColor,
                    iconHover: IconPausedHoverColor,
                    ledColor: LedPausedDim,
                    highlighted: false);

                _masterSlot.Button.tips.tipTitle = "便携熔炉：已暂停";
                _masterSlot.Button.tips.tipText =
                    "后台自动熔炼已暂停，背包矿石将保留原样\n" +
                    $"预计单轮吞吐上限：{batchCap} 批\n\n" +
                    "左键：启用全局自动熔炼";
            }

            if (updateHoverTip)
            {
                _masterSlot.Button.UpdateTip();
            }
        }

        private void RefreshEnergySlot(bool updateHoverTip)
        {
            if (_energySlot == null)
                return;

            AutoSmeltConfig cfg = _engine.Config;
            bool useEnergy = cfg.UseMechaEnergy.Value;
            bool lowLocked = useEnergy && _engine.Telemetry.IsLowEnergyLocked;

            Player player = _boundWindow?.player ?? GameMain.mainPlayer;
            Mecha mecha = player?.mecha;
            double energyPct = (mecha != null && mecha.coreEnergyCap > 0)
                ? (mecha.coreEnergy / mecha.coreEnergyCap) * 100.0
                : 100.0;

            // Use Accumulator (Full) 2207 when energy mode is on, Accumulator (Empty) 2206 when free mode is on
            _energySlot.MainIconImage.sprite = GetItemSprite(useEnergy ? AccumulatorFullItemId : AccumulatorEmptyItemId);

            if (lowLocked)
            {
                ApplySlotState(
                    _energySlot,
                    iconNormal: IconActiveColor,
                    iconHover: IconActiveColor,
                    ledColor: LedWarnAmber,
                    highlighted: true);

                _energySlot.Button.tips.tipTitle = "机甲供能：低电量休眠";
                _energySlot.Button.tips.tipText =
                    $"⚠ 机甲电量低于 20%（当前 {energyPct:F1}%），已自动休眠保护\n" +
                    "请补充机甲燃料，或点击切换为无消耗模式\n\n" +
                    "左键：切换为无消耗模式";
            }
            else if (useEnergy)
            {
                ApplySlotState(
                    _energySlot,
                    iconNormal: IconActiveColor,
                    iconHover: IconActiveColor,
                    ledColor: LedActiveCyan,
                    highlighted: true);

                _energySlot.Button.tips.tipTitle = "机甲供能：已开启";
                _energySlot.Button.tips.tipText =
                    $"按电弧熔炉功耗 (360 kW) 消耗机甲核心能量（当前 {energyPct:F1}%）\n" +
                    "剩余电量低于 20% 时将自动休眠防坠机\n\n" +
                    "左键：切换为无消耗模式";
            }
            else
            {
                ApplySlotState(
                    _energySlot,
                    iconNormal: IconPausedColor,
                    iconHover: IconPausedHoverColor,
                    ledColor: LedPausedDim,
                    highlighted: false);

                _energySlot.Button.tips.tipTitle = "机甲供能：无消耗模式";
                _energySlot.Button.tips.tipText =
                    "当前免费熔炼，不消耗机甲能量且无视 20% 低电量锁\n\n" +
                    "左键：开启机甲供能模式";
            }

            if (updateHoverTip)
            {
                _energySlot.Button.UpdateTip();
            }
        }

        private bool RefreshOreSlot(SlotButtonView slot, GameHistoryData history, bool updateHoverTip)
        {
            OreSmeltGroup group = slot.Group;
            bool mockUnlock = _engine.DebugMockUnlockAllBranches;

            CollectUnlockedOptions(group, history, mockUnlock, _unlockedScratch);
            int unlockedCount = _unlockedScratch.Count;

            Player player = _boundWindow?.player ?? GameMain.mainPlayer;
            bool inBagNow = player?.package != null && player.package.GetItemCount(group.OreItemId) > 0;
            bool hasSeen = inBagNow || _engine.HasSeenOreInCurrentSave(group.OreItemId);

            bool shouldShow = unlockedCount > 0 || hasSeen;
            if (slot.RootObject.activeSelf != shouldShow)
            {
                slot.RootObject.SetActive(shouldShow);
            }

            if (!shouldShow)
                return false;

            AutoSmeltConfig cfg = _engine.Config;
            bool globalEnabled = cfg.Enabled.Value;
            bool oreEnabled = cfg.IsOreEnabled(group);
            bool useEnergy = cfg.UseMechaEnergy.Value;
            bool lowLocked = useEnergy && _engine.Telemetry.IsLowEnergyLocked;

            // Ore in bag whose smelting recipes are not yet unlocked
            if (unlockedCount == 0)
            {
                slot.MainIconImage.sprite = GetItemSprite(group.OreItemId);
                slot.OreBadgeRoot.SetActive(false);
                slot.BranchBadgeText.gameObject.SetActive(false);

                ApplySlotState(
                    slot,
                    iconNormal: IconPausedColor,
                    iconHover: IconPausedHoverColor,
                    ledColor: LedPausedDim,
                    highlighted: false);

                slot.Button.tips.tipTitle = $"{group.OreName} [未解锁冶炼]";
                slot.Button.tips.tipText = "当前存档尚未解锁该矿石的任何冶炼配方\n解锁对应科技后将自动启用切换";
                if (updateHoverTip) slot.Button.UpdateTip();
                return true;
            }

            int preferredOutputId = cfg.GetPreferredTargetOutput(group);
            SmeltOption effectiveOpt = _engine.Catalog.ResolveEffectiveOption(
                group,
                preferredOutputId,
                history,
                mockUnlock,
                out bool didFallback,
                out int missingOutputId);

            if (effectiveOpt == null)
            {
                effectiveOpt = _unlockedScratch[0];
            }

            int branchIndex = 0;
            for (int i = 0; i < unlockedCount; i++)
            {
                if (_unlockedScratch[i].OutputItemId == effectiveOpt.OutputItemId)
                {
                    branchIndex = i;
                    break;
                }
            }

            // Always show target product in center & raw ore badge in top-left for instant clarity
            slot.MainIconImage.sprite = GetItemSprite(effectiveOpt.OutputItemId);
            slot.OreBadgeIconImage.sprite = GetItemSprite(group.OreItemId);
            slot.OreBadgeRoot.SetActive(true);

            // Top-right multi-branch counter only when >= 2 branches are unlocked
            if (unlockedCount >= 2)
            {
                slot.BranchBadgeText.text = $"{branchIndex + 1}/{unlockedCount}";
                slot.BranchBadgeText.gameObject.SetActive(true);
            }
            else
            {
                slot.BranchBadgeText.gameObject.SetActive(false);
            }

            string energyModeLabel = useEnergy ? "机甲供能" : "无消耗模式";
            string energyCostText = useEnergy
                ? $"{effectiveOpt.EnergyCostJoules / 1e6:F2} MJ（{energyModeLabel}）"
                : $"0.00 MJ（{energyModeLabel}）";

            if (oreEnabled)
            {
                Color ledColor;
                if (!globalEnabled)
                    ledColor = LedPausedDim;
                else if (lowLocked)
                    ledColor = LedWarnAmber;
                else
                    ledColor = LedActiveCyan;

                slot.OreBadgeIconImage.color = globalEnabled ? Color.white : OreBadgeIconPausedColor;
                ApplySlotState(
                    slot,
                    iconNormal: globalEnabled ? IconActiveColor : IconPausedHoverColor,
                    iconHover: IconActiveColor,
                    ledColor: ledColor,
                    highlighted: globalEnabled);

                string titleSuffix = globalEnabled ? string.Empty : " [全局已暂停]";
                slot.Button.tips.tipTitle = $"{group.OreName} → {effectiveOpt.OutputName}{titleSuffix}";

                string directNote = effectiveOpt.IsVirtualDirect ? "\n直通模式：直接消耗原矿，不误吞背包铁块" : string.Empty;
                string fallbackNote = didFallback
                    ? $"\n※ 原配置[{SmeltRecipeCatalog.GetItemName(missingOutputId)}]在本档未解锁，已自动降级"
                    : string.Empty;
                string lowNote = (globalEnabled && lowLocked) ? "\n⚠ 机甲电量低于 20%，当前休眠保护中" : string.Empty;
                string leftHint = unlockedCount >= 2
                    ? $"左键：切换目标产物 ({branchIndex + 1}/{unlockedCount})"
                    : "左键：暂停该矿石熔炼";

                slot.Button.tips.tipText =
                    $"配方比例：{effectiveOpt.InputCount} {group.OreName} → {effectiveOpt.OutputCount} {effectiveOpt.OutputName}\n" +
                    $"单批耗能：{energyCostText}" +
                    directNote +
                    fallbackNote +
                    lowNote +
                    $"\n\n{leftHint}\n右键：暂停该矿石熔炼";
            }
            else
            {
                // Paused state: clearly legible translucent icon + dimmed LED, zero dark muddy shadow
                slot.OreBadgeIconImage.color = OreBadgeIconPausedColor;
                ApplySlotState(
                    slot,
                    iconNormal: IconPausedColor,
                    iconHover: IconPausedHoverColor,
                    ledColor: LedPausedDim,
                    highlighted: false);

                slot.Button.tips.tipTitle = $"{group.OreName} [已暂停]";
                slot.Button.tips.tipText =
                    $"目标产物：{effectiveOpt.OutputName} ({effectiveOpt.InputCount} {group.OreName} → {effectiveOpt.OutputCount} {effectiveOpt.OutputName})\n" +
                    "当前不自动熔炼，保留背包原矿\n\n" +
                    "左键 / 右键：启用自动熔炼";
            }

            if (updateHoverTip)
            {
                slot.Button.UpdateTip();
            }

            return true;
        }

        private static void ApplySlotState(
            SlotButtonView slot,
            Color iconNormal,
            Color iconHover,
            Color ledColor,
            bool highlighted)
        {
            if (slot == null || slot.Button == null || slot.Button.transitions == null || slot.Button.transitions.Length < 2)
                return;

            slot.LedImage.color = ledColor;

            slot.Button.transitions[0].normalColor = SlotBorderNormal;
            slot.Button.transitions[0].mouseoverColor = SlotBorderHover;
            slot.Button.transitions[0].pressedColor = SlotBorderPress;

            slot.Button.transitions[1].normalColor = iconNormal;
            slot.Button.transitions[1].mouseoverColor = iconHover;
            slot.Button.transitions[1].pressedColor = iconNormal;

            slot.Button.highlighted = highlighted;
            slot.Button.updating = true;
            slot.Button.RefreshTransitionsImmediately();
        }

        private void CollectUnlockedOptions(OreSmeltGroup group, GameHistoryData history, bool mockUnlock, List<SmeltOption> result)
        {
            result.Clear();
            if (group == null)
                return;

            for (int i = 0; i < group.Options.Count; i++)
            {
                SmeltOption opt = group.Options[i];
                if (_engine.Catalog.IsOptionUnlocked(opt, history, mockUnlock))
                {
                    result.Add(opt);
                }
            }
        }

        /// <summary>
        /// Extracts vanilla DSP UI font from body/hint Text (avoiding HDR title material).
        /// Always assigns text.material = null so no HDR bloom overexposure can occur.
        /// </summary>
        private static Font ResolveCleanVanillaFont(UIInventoryWindow window, out string source)
        {
            if (window?.windowTrans != null)
            {
                Text[] texts = window.windowTrans.GetComponentsInChildren<Text>(true);

                // First pass: prefer bottom hint text (e.g., "使用鼠标右键可拆分物品..." or non-title text)
                for (int i = 0; i < texts.Length; i++)
                {
                    Text t = texts[i];
                    if (t == null || t.font == null || ReferenceEquals(t, window.titleText))
                        continue;

                    string content = t.text ?? string.Empty;
                    if (content.Contains("右键") || content.Contains("拆分") || content.Contains("Right") || content.Contains("Split"))
                    {
                        source = GetHierarchyPath(t.transform);
                        return t.font;
                    }
                }

                // Second pass: any non-title Text with a font
                for (int i = 0; i < texts.Length; i++)
                {
                    Text t = texts[i];
                    if (t != null && t.font != null && !ReferenceEquals(t, window.titleText))
                    {
                        source = GetHierarchyPath(t.transform);
                        return t.font;
                    }
                }
            }

            if (window?.titleText != null && window.titleText.font != null)
            {
                source = GetHierarchyPath(window.titleText.transform) + " (font-only, material=null)";
                return window.titleText.font;
            }

            source = "(fallback null)";
            return null;
        }

        private void ConfigureCleanVanillaText(Text target, int fontSize, Color color, TextAnchor alignment, float shadowAlpha)
        {
            if (_vanillaFont != null)
            {
                target.font = _vanillaFont;
            }

            // Explicitly clear HDR glow material to prevent white-blur overexposure
            target.material = null;
            target.fontStyle = FontStyle.Normal;
            target.fontSize = fontSize;
            target.color = color;
            target.alignment = alignment;
            target.horizontalOverflow = HorizontalWrapMode.Overflow;
            target.verticalOverflow = VerticalWrapMode.Overflow;
            target.supportRichText = false;

            Shadow shadow = target.gameObject.GetComponent<Shadow>() ?? target.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, shadowAlpha);
            shadow.effectDistance = new Vector2(1f, -1f);
            shadow.useGraphicAlpha = true;
        }

        private static UIButton.AudioSettings ResolveVanillaButtonAudios(UIInventoryWindow window)
        {
            UIGame uiGame = UIRoot.instance?.uiGame;
            UIButton sample = uiGame?.mechaWindow?.droneEnableButton
                ?? uiGame?.mechaWindow?.autoReplenishFuelButton
                ?? window?.deliveryPanel?.itemButton;

            if (sample != null && (!string.IsNullOrEmpty(sample.audios.downName) || !string.IsNullOrEmpty(sample.audios.enterName)))
            {
                return sample.audios;
            }

            return new UIButton.AudioSettings
            {
                enterName = "ui-hover-0",
                downName = "ui-click-0",
                upName = string.Empty
            };
        }

        /// <summary>
        /// Generates a tiny 4x4 9-slice hollow 1px border sprite (outer ring white, inner 2x2 transparent)
        /// for razor-sharp 1px tech borders without Unity Outline blurring.
        /// </summary>
        private void EnsureHollowBorderSprite()
        {
            if (_borderSprite != null)
                return;

            _borderTexture = new Texture2D(4, 4, TextureFormat.RGBA32, false)
            {
                name = "AutoSmelt_HollowBorder1px",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            Color[] pixels = new Color[16];
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    bool isEdge = x == 0 || x == 3 || y == 0 || y == 3;
                    pixels[y * 4 + x] = isEdge ? Color.white : Color.clear;
                }
            }

            _borderTexture.SetPixels(pixels);
            _borderTexture.Apply(updateMipmaps: false, makeNoLongerReadable: true);

            _borderSprite = Sprite.Create(
                _borderTexture,
                new Rect(0f, 0f, 4f, 4f),
                new Vector2(0.5f, 0.5f),
                100f,
                0u,
                SpriteMeshType.FullRect,
                new Vector4(1f, 1f, 1f, 1f));
        }

        private static void ResetTransform(RectTransform rt)
        {
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            Vector3 p = rt.localPosition;
            rt.localPosition = new Vector3(p.x, p.y, 0f);
        }

        private static void StretchFill(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void DestroyChildIfExists(Transform parent, string childName)
        {
            Transform existing = parent.Find(childName);
            if (existing != null)
            {
                UnityEngine.Object.Destroy(existing.gameObject);
            }
        }

        private static Sprite GetItemSprite(int itemId)
        {
            if (itemId <= 0)
                return null;

            try
            {
                return LDB.items?.Select(itemId)?.iconSprite;
            }
            catch
            {
                return null;
            }
        }

        private void BindEngineEvents()
        {
            if (_eventsBound)
                return;

            _engine.OnLowEnergyLockChanged += OnEngineLowEnergyLockChanged;
            _engine.OnSeenOresChanged += OnEngineSeenOresChanged;
            _eventsBound = true;
        }

        private void UnbindEngineEvents()
        {
            if (!_eventsBound)
                return;

            _engine.OnLowEnergyLockChanged -= OnEngineLowEnergyLockChanged;
            _engine.OnSeenOresChanged -= OnEngineSeenOresChanged;
            _eventsBound = false;
        }

        private void UnbindButtonHandlers()
        {
            if (_masterSlot?.Button != null)
            {
                _masterSlot.Button.onClick -= OnMasterSwitchClicked;
            }
            if (_energySlot?.Button != null)
            {
                _energySlot.Button.onClick -= OnEnergySwitchClicked;
            }
            for (int i = 0; i < _oreSlots.Count; i++)
            {
                if (_oreSlots[i].Button != null)
                {
                    _oreSlots[i].Button.onClick -= OnOreSlotLeftClicked;
                    _oreSlots[i].Button.onRightClick -= OnOreSlotRightClicked;
                }
            }
        }

        private static string GetHierarchyPath(Transform t)
        {
            if (t == null)
                return "(null)";

            var parts = new List<string>(8);
            Transform cur = t;
            int guard = 0;
            while (cur != null && guard++ < 12)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}
