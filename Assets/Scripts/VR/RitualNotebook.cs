using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using RitualSummoning.Containers;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.VR
{
    /// <summary>
    /// Serializable snapshot of a player-discovered summon and the exact strokes drawn to evoke it.
    /// Kept serializable for persistence and Phase 5 sync without Scene references.
    /// </summary>
    [Serializable]
    public sealed class DiscoveredSummonRecord
    {
        public string cardId;
        public string cardName;
        public RarityTier rarityTier;
        public Color auraColor;
        public Vector2[][] drawnStrokes;
        public int discoveryOrder;
        [NonSerialized] public Texture2D sigilPreviewTexture;
    }

    /// <summary>
    /// Off-hand interactive 3D Grimoire holding a World-Space Canvas.
    /// Shows 1-2 starter tutorial rune templates during the initial tutorial summons, hides all
    /// undiscovered templates during Free-Discovery, and logs discovered sigils + cards into Discovered pages.
    /// </summary>
    public sealed class RitualNotebook : MonoBehaviour
    {
        private const int SigilTexResolution = 128;

        [Header("World-Space Canvas & UI")]
        [SerializeField] private Canvas notebookWorldCanvas = null;
        [SerializeField] private TMP_Text pageHeaderText = null;
        [SerializeField] private TMP_Text titleText = null;
        [SerializeField] private TMP_Text bodyGuidanceText = null;
        [SerializeField] private TMP_Text pageCounterText = null;
        [SerializeField] private RawImage sigilPreviewImage = null;
        [SerializeField] private Image cardArtworkImage = null;
        [SerializeField] private Image rarityAccentImage = null;
        [SerializeField] private Button previousPageButton = null;
        [SerializeField] private Button nextPageButton = null;
        [SerializeField] private Transform pagePivotVisual = null;

        [Header("Progression & Tutorial Rules")]
        [SerializeField, Min(1)] private int tutorialSummonGoal = 2;
        [SerializeField] private RitualTemplateSO[] starterTutorialTemplates = Array.Empty<RitualTemplateSO>();
        [SerializeField] private RarityBoxSO[] rarityBoxCatalog = Array.Empty<RarityBoxSO>();

        [Header("Event Channels")]
        [SerializeField] private RitualStateEventChannelSO stateChangedChannel = null;
        [SerializeField] private StrokeCompletedEventChannelSO strokeCompletedChannel = null;
        [SerializeField] private SummonOutcomeEventChannelSO summonOutcomeChannel = null;

        [Header("VR Input (Off-Hand Thumbstick / Buttons)")]
        [SerializeField] private InputActionProperty pageTurnAxisAction = default;
        [SerializeField] private InputActionProperty previousPageInputAction = default;
        [SerializeField] private InputActionProperty nextPageInputAction = default;
        [SerializeField, Range(0.35f, 0.9f)] private float thumbstickDeadzone = 0.65f;
        [SerializeField, Range(0.12f, 0.8f)] private float pageTurnCooldownSeconds = 0.28f;

        private readonly List<Vector2[]> _pendingRitualStrokes = new List<Vector2[]>(16);
        private readonly List<DiscoveredSummonRecord> _discoveredRecords = new List<DiscoveredSummonRecord>(32);
        private readonly List<Texture2D> _tutorialPreviewTextures = new List<Texture2D>(4);
        private readonly Color32[] _pixelScratch = new Color32[SigilTexResolution * SigilTexResolution];

        private InputAction _fallbackThumbstickAction;
        private InputAction _fallbackPrevButtonAction;
        private InputAction _fallbackNextButtonAction;
        private float _nextAllowedTurnTime;
        private float _flipAnimationTimer;
        private float _flipDirectionSign;
        private int _completedSummonCount;
        private int _currentPageIndex;

        public bool IsInTutorialPhase =>
            _completedSummonCount < tutorialSummonGoal &&
            starterTutorialTemplates != null &&
            starterTutorialTemplates.Length > 0;

        public int CompletedSummonCount => _completedSummonCount;
        public int CurrentPageIndex => _currentPageIndex;
        public IReadOnlyList<DiscoveredSummonRecord> DiscoveredRecords => _discoveredRecords;

        /// <summary>
        /// Active starter template shown during the Tutorial Phase, or <c>null</c> once Free-Discovery begins.
        /// Consumed by Phase 3 <c>RitualEvaluator</c>.
        /// </summary>
        public RitualTemplateSO ActiveTutorialTemplate
        {
            get
            {
                if (!IsInTutorialPhase)
                {
                    return null;
                }

                int templateCount = starterTutorialTemplates.Length;
                int safeIndex = _currentPageIndex < templateCount
                    ? _currentPageIndex
                    : Mathf.Clamp(_completedSummonCount, 0, templateCount - 1);
                return starterTutorialTemplates[safeIndex];
            }
        }

        private int TotalPageCount
        {
            get
            {
                int leadingPages = IsInTutorialPhase ? starterTutorialTemplates.Length : 1;
                return leadingPages + _discoveredRecords.Count;
            }
        }

        private void Awake()
        {
            EnsureWorldSpaceCanvasConfigured();
            WireUiButtons();
            ConfigureFallbackInputs();
            BuildTutorialTextures();
        }

        private void OnEnable()
        {
            ToggleInputActions(true);

            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised += HandleStateChanged;
            }

            if (strokeCompletedChannel != null)
            {
                strokeCompletedChannel.OnEventRaised += HandleStrokeCompleted;
            }

            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised += HandleSummonOutcome;
            }

            RefreshPageUI();
        }

        private void OnDisable()
        {
            ToggleInputActions(false);

            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised -= HandleStateChanged;
            }

            if (strokeCompletedChannel != null)
            {
                strokeCompletedChannel.OnEventRaised -= HandleStrokeCompleted;
            }

            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised -= HandleSummonOutcome;
            }
        }

        private void OnDestroy()
        {
            if (previousPageButton != null)
            {
                previousPageButton.onClick.RemoveListener(TurnPreviousPage);
            }

            if (nextPageButton != null)
            {
                nextPageButton.onClick.RemoveListener(TurnNextPage);
            }

            _fallbackThumbstickAction?.Dispose();
            _fallbackPrevButtonAction?.Dispose();
            _fallbackNextButtonAction?.Dispose();

            for (int i = 0; i < _tutorialPreviewTextures.Count; i++)
            {
                if (_tutorialPreviewTextures[i] != null)
                {
                    Destroy(_tutorialPreviewTextures[i]);
                }
            }

            for (int i = 0; i < _discoveredRecords.Count; i++)
            {
                if (_discoveredRecords[i].sigilPreviewTexture != null)
                {
                    Destroy(_discoveredRecords[i].sigilPreviewTexture);
                }
            }
        }

        private void Update()
        {
            ProcessPageTurnInputs();
            UpdateFlipVisualMotion();
        }

        /// <summary>Advances one page forward in the Grimoire.</summary>
        public void TurnNextPage()
        {
            int count = TotalPageCount;
            if (count <= 1)
            {
                return;
            }

            SetPageIndex((_currentPageIndex + 1) % count, 1f);
        }

        /// <summary>Turns one page backward in the Grimoire.</summary>
        public void TurnPreviousPage()
        {
            int count = TotalPageCount;
            if (count <= 1)
            {
                return;
            }

            SetPageIndex((_currentPageIndex - 1 + count) % count, -1f);
        }

        /// <summary>
        /// Directly records a completed summon and the player's drawn strokes into the Discovered log.
        /// Automatically transitions out of Tutorial Phase once <see cref="tutorialSummonGoal"/> is reached.
        /// </summary>
        public void RecordDiscovery(SummonOutcomeData outcome, IReadOnlyList<Vector2[]> capturedStrokes)
        {
            bool wasInTutorial = IsInTutorialPhase;
            _completedSummonCount++;

            Vector2[][] copiedStrokes = CopyStrokeList(capturedStrokes);
            int existingIndex = FindDiscoveryIndexByCardId(outcome.cardId);

            if (existingIndex >= 0)
            {
                DiscoveredSummonRecord existing = _discoveredRecords[existingIndex];
                if (copiedStrokes.Length > 0)
                {
                    existing.drawnStrokes = copiedStrokes;
                    if (existing.sigilPreviewTexture == null)
                    {
                        existing.sigilPreviewTexture = CreateBlankSigilTexture();
                    }

                    RenderStrokesIntoTexture(existing.sigilPreviewTexture, copiedStrokes, outcome.auraColor);
                }
            }
            else
            {
                Texture2D sigilTex = CreateBlankSigilTexture();
                RenderStrokesIntoTexture(sigilTex, copiedStrokes, outcome.auraColor);

                var record = new DiscoveredSummonRecord
                {
                    cardId = outcome.cardId,
                    cardName = outcome.cardName,
                    rarityTier = outcome.rarityTier,
                    auraColor = outcome.auraColor,
                    drawnStrokes = copiedStrokes,
                    discoveryOrder = _discoveredRecords.Count + 1,
                    sigilPreviewTexture = sigilTex
                };

                _discoveredRecords.Add(record);
                existingIndex = _discoveredRecords.Count - 1;
            }

            if (wasInTutorial && !IsInTutorialPhase)
            {
                // Just unlocked Free-Discovery: open on Page 0 overview first or show newly discovered page.
                _currentPageIndex = 1 + existingIndex;
            }
            else
            {
                int leadingPages = IsInTutorialPhase ? starterTutorialTemplates.Length : 1;
                _currentPageIndex = leadingPages + existingIndex;
            }

            RefreshPageUI();
        }

        private void HandleStateChanged(RitualStateTransition transition)
        {
            if (transition.previousState == RitualState.Idle && transition.currentState == RitualState.Drawing)
            {
                _pendingRitualStrokes.Clear();
            }
        }

        private void HandleStrokeCompleted(StrokeCompletedData stroke)
        {
            if (stroke.normalizedPoints != null && stroke.normalizedPoints.Length >= 2)
            {
                _pendingRitualStrokes.Add(stroke.normalizedPoints);
            }
        }

        private void HandleSummonOutcome(SummonOutcomeData outcome)
        {
            RecordDiscovery(outcome, _pendingRitualStrokes);
            _pendingRitualStrokes.Clear();
        }

        private void ProcessPageTurnInputs()
        {
            if (Time.unscaledTime < _nextAllowedTurnTime)
            {
                return;
            }

            InputAction nextAction = ResolveAction(nextPageInputAction, _fallbackNextButtonAction);
            if (nextAction != null && nextAction.WasPressedThisFrame())
            {
                _nextAllowedTurnTime = Time.unscaledTime + pageTurnCooldownSeconds;
                TurnNextPage();
                return;
            }

            InputAction prevAction = ResolveAction(previousPageInputAction, _fallbackPrevButtonAction);
            if (prevAction != null && prevAction.WasPressedThisFrame())
            {
                _nextAllowedTurnTime = Time.unscaledTime + pageTurnCooldownSeconds;
                TurnPreviousPage();
                return;
            }

            InputAction axisAction = ResolveAction(pageTurnAxisAction, _fallbackThumbstickAction);
            if (axisAction != null)
            {
                Vector2 stick = axisAction.ReadValue<Vector2>();
                if (stick.x >= thumbstickDeadzone)
                {
                    _nextAllowedTurnTime = Time.unscaledTime + pageTurnCooldownSeconds;
                    TurnNextPage();
                }
                else if (stick.x <= -thumbstickDeadzone)
                {
                    _nextAllowedTurnTime = Time.unscaledTime + pageTurnCooldownSeconds;
                    TurnPreviousPage();
                }
            }
        }

        private void UpdateFlipVisualMotion()
        {
            if (pagePivotVisual == null || _flipAnimationTimer <= 0f)
            {
                return;
            }

            _flipAnimationTimer = Mathf.Max(0f, _flipAnimationTimer - Time.unscaledDeltaTime * 5f);
            float tiltAngle = Mathf.Sin(_flipAnimationTimer * Mathf.PI) * 12f * _flipDirectionSign;
            pagePivotVisual.localRotation = Quaternion.Euler(0f, tiltAngle, 0f);
        }

        private void SetPageIndex(int newIndex, float directionSign)
        {
            _currentPageIndex = Mathf.Clamp(newIndex, 0, Mathf.Max(0, TotalPageCount - 1));
            _flipAnimationTimer = 1f;
            _flipDirectionSign = directionSign;
            RefreshPageUI();
        }

        private void RefreshPageUI()
        {
            int totalPages = Mathf.Max(1, TotalPageCount);
            _currentPageIndex = Mathf.Clamp(_currentPageIndex, 0, totalPages - 1);

            if (pageCounterText != null)
            {
                pageCounterText.text = $"Page {_currentPageIndex + 1} / {totalPages}";
            }

            int leadingPages = IsInTutorialPhase ? starterTutorialTemplates.Length : 1;

            if (_currentPageIndex < leadingPages)
            {
                if (IsInTutorialPhase)
                {
                    RenderTutorialPage(starterTutorialTemplates[_currentPageIndex], _currentPageIndex);
                }
                else
                {
                    RenderFreeDiscoveryOverviewPage();
                }
                return;
            }

            int recordIndex = _currentPageIndex - leadingPages;
            if (recordIndex >= 0 && recordIndex < _discoveredRecords.Count)
            {
                RenderDiscoveredPage(_discoveredRecords[recordIndex]);
            }
        }

        private void RenderTutorialPage(RitualTemplateSO template, int templateIndex)
        {
            if (template == null)
            {
                return;
            }

            if (pageHeaderText != null)
            {
                pageHeaderText.text = $"STARTER RITE ({_completedSummonCount}/{tutorialSummonGoal} Complete)";
            }

            if (titleText != null)
            {
                titleText.text = template.DisplayName;
            }

            if (bodyGuidanceText != null)
            {
                bodyGuidanceText.text = template.TutorialGuidance;
            }

            if (rarityAccentImage != null)
            {
                rarityAccentImage.color = template.StrokePreviewColor;
            }

            if (cardArtworkImage != null)
            {
                cardArtworkImage.gameObject.SetActive(template.PreviewSprite != null);
                cardArtworkImage.sprite = template.PreviewSprite;
            }

            if (sigilPreviewImage != null)
            {
                bool showProcedural = templateIndex >= 0 && templateIndex < _tutorialPreviewTextures.Count;
                sigilPreviewImage.gameObject.SetActive(showProcedural);
                if (showProcedural)
                {
                    sigilPreviewImage.texture = _tutorialPreviewTextures[templateIndex];
                }
            }
        }

        private void RenderFreeDiscoveryOverviewPage()
        {
            if (pageHeaderText != null)
            {
                pageHeaderText.text = "FREE DISCOVERY";
            }

            if (titleText != null)
            {
                titleText.text = "Uncharted Arcana";
            }

            if (bodyGuidanceText != null)
            {
                bodyGuidanceText.text =
                    "Tutorial complete.\nNo templates remain—draw freely on the ritual floor to discover hidden summons.\n\n" +
                    $"Discovered Sigils: {_discoveredRecords.Count}";
            }

            if (rarityAccentImage != null)
            {
                rarityAccentImage.color = new Color(0.68f, 0.48f, 1.0f, 1.0f);
            }

            if (cardArtworkImage != null)
            {
                cardArtworkImage.gameObject.SetActive(false);
            }

            if (sigilPreviewImage != null)
            {
                sigilPreviewImage.gameObject.SetActive(false);
            }
        }

        private void RenderDiscoveredPage(DiscoveredSummonRecord record)
        {
            if (pageHeaderText != null)
            {
                pageHeaderText.text = $"DISCOVERED #{record.discoveryOrder} • {record.rarityTier.ToString().ToUpperInvariant()}";
            }

            if (titleText != null)
            {
                titleText.text = record.cardName;
            }

            SummonCardSO matchedCard = LookupCardAsset(record.cardId, record.rarityTier);
            if (bodyGuidanceText != null)
            {
                bodyGuidanceText.text = matchedCard != null && !string.IsNullOrWhiteSpace(matchedCard.LoreSummary)
                    ? matchedCard.LoreSummary
                    : $"Sigil bound to {record.cardName}. Flip pages or draw new forms on the ritual floor.";
            }

            if (rarityAccentImage != null)
            {
                rarityAccentImage.color = record.auraColor;
            }

            if (cardArtworkImage != null)
            {
                bool hasArtwork = matchedCard != null && matchedCard.Artwork != null;
                cardArtworkImage.gameObject.SetActive(hasArtwork);
                if (hasArtwork)
                {
                    cardArtworkImage.sprite = matchedCard.Artwork;
                }
            }

            if (sigilPreviewImage != null)
            {
                sigilPreviewImage.gameObject.SetActive(record.sigilPreviewTexture != null);
                sigilPreviewImage.texture = record.sigilPreviewTexture;
            }
        }

        private SummonCardSO LookupCardAsset(string cardId, RarityTier tier)
        {
            if (rarityBoxCatalog == null || string.IsNullOrEmpty(cardId))
            {
                return null;
            }

            for (int i = 0; i < rarityBoxCatalog.Length; i++)
            {
                RarityBoxSO box = rarityBoxCatalog[i];
                if (box != null && box.RarityTier == tier && box.TryGetCardById(cardId, out SummonCardSO found))
                {
                    return found;
                }
            }

            for (int i = 0; i < rarityBoxCatalog.Length; i++)
            {
                RarityBoxSO box = rarityBoxCatalog[i];
                if (box != null && box.TryGetCardById(cardId, out SummonCardSO fallbackFound))
                {
                    return fallbackFound;
                }
            }

            return null;
        }

        private void EnsureWorldSpaceCanvasConfigured()
        {
            if (notebookWorldCanvas == null)
            {
                notebookWorldCanvas = GetComponentInChildren<Canvas>(true);
            }

            if (notebookWorldCanvas == null)
            {
                return;
            }

            notebookWorldCanvas.renderMode = RenderMode.WorldSpace;
            if (notebookWorldCanvas.worldCamera == null)
            {
                notebookWorldCanvas.worldCamera = Camera.main;
            }
        }

        private void WireUiButtons()
        {
            if (previousPageButton != null)
            {
                previousPageButton.onClick.AddListener(TurnPreviousPage);
            }

            if (nextPageButton != null)
            {
                nextPageButton.onClick.AddListener(TurnNextPage);
            }
        }

        private void ConfigureFallbackInputs()
        {
            if (pageTurnAxisAction.action == null || pageTurnAxisAction.action.bindings.Count == 0)
            {
                _fallbackThumbstickAction = new InputAction("FallbackNotebookThumbstick", InputActionType.Value);
                _fallbackThumbstickAction.AddBinding("<XRController>{LeftHand}/thumbstick");
            }

            if (previousPageInputAction.action == null || previousPageInputAction.action.bindings.Count == 0)
            {
                _fallbackPrevButtonAction = new InputAction("FallbackNotebookPrev", InputActionType.Button);
                _fallbackPrevButtonAction.AddBinding("<XRController>{LeftHand}/primaryButton");
                _fallbackPrevButtonAction.AddBinding("<Keyboard>/leftArrow");
            }

            if (nextPageInputAction.action == null || nextPageInputAction.action.bindings.Count == 0)
            {
                _fallbackNextButtonAction = new InputAction("FallbackNotebookNext", InputActionType.Button);
                _fallbackNextButtonAction.AddBinding("<XRController>{LeftHand}/secondaryButton");
                _fallbackNextButtonAction.AddBinding("<Keyboard>/rightArrow");
            }
        }

        private void ToggleInputActions(bool enable)
        {
            SetActionState(pageTurnAxisAction.action, enable);
            SetActionState(previousPageInputAction.action, enable);
            SetActionState(nextPageInputAction.action, enable);
            SetActionState(_fallbackThumbstickAction, enable);
            SetActionState(_fallbackPrevButtonAction, enable);
            SetActionState(_fallbackNextButtonAction, enable);
        }

        private static void SetActionState(InputAction action, bool enable)
        {
            if (action == null)
            {
                return;
            }

            if (enable)
            {
                action.Enable();
            }
            else
            {
                action.Disable();
            }
        }

        private static InputAction ResolveAction(InputActionProperty prop, InputAction fallback)
        {
            if (prop.action != null && prop.action.bindings.Count > 0)
            {
                return prop.action;
            }

            return fallback;
        }

        private void BuildTutorialTextures()
        {
            if (starterTutorialTemplates == null)
            {
                return;
            }

            for (int i = 0; i < starterTutorialTemplates.Length; i++)
            {
                RitualTemplateSO template = starterTutorialTemplates[i];
                Texture2D tex = CreateBlankSigilTexture();
                if (template != null)
                {
                    RenderStrokesIntoTexture(tex, new[] { template.GetOrBuildPoints() }, template.StrokePreviewColor);
                }

                _tutorialPreviewTextures.Add(tex);
            }
        }

        private int FindDiscoveryIndexByCardId(string cardId)
        {
            if (string.IsNullOrEmpty(cardId))
            {
                return -1;
            }

            for (int i = 0; i < _discoveredRecords.Count; i++)
            {
                if (string.Equals(_discoveredRecords[i].cardId, cardId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        private static Vector2[][] CopyStrokeList(IReadOnlyList<Vector2[]> source)
        {
            if (source == null || source.Count == 0)
            {
                return Array.Empty<Vector2[]>();
            }

            var copy = new Vector2[source.Count][];
            for (int i = 0; i < source.Count; i++)
            {
                Vector2[] s = source[i];
                if (s == null)
                {
                    copy[i] = Array.Empty<Vector2>();
                    continue;
                }

                copy[i] = new Vector2[s.Length];
                Array.Copy(s, copy[i], s.Length);
            }

            return copy;
        }

        private static Texture2D CreateBlankSigilTexture()
        {
            var tex = new Texture2D(SigilTexResolution, SigilTexResolution, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            return tex;
        }

        private void RenderStrokesIntoTexture(Texture2D target, Vector2[][] strokes, Color strokeColor)
        {
            var bg = new Color32(16, 14, 24, 235);
            for (int i = 0; i < _pixelScratch.Length; i++)
            {
                _pixelScratch[i] = bg;
            }

            Color32 ink = new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(strokeColor.r * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(strokeColor.g * 255f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(strokeColor.b * 255f), 0, 255),
                255);

            if (strokes != null)
            {
                const float margin = 0.42f;
                for (int s = 0; s < strokes.Length; s++)
                {
                    Vector2[] pts = strokes[s];
                    if (pts == null || pts.Length < 2)
                    {
                        continue;
                    }

                    for (int p = 0; p < pts.Length - 1; p++)
                    {
                        int x0 = Mathf.RoundToInt((pts[p].x * margin + 0.5f) * (SigilTexResolution - 1));
                        int y0 = Mathf.RoundToInt((pts[p].y * margin + 0.5f) * (SigilTexResolution - 1));
                        int x1 = Mathf.RoundToInt((pts[p + 1].x * margin + 0.5f) * (SigilTexResolution - 1));
                        int y1 = Mathf.RoundToInt((pts[p + 1].y * margin + 0.5f) * (SigilTexResolution - 1));
                        RasterizeThickSegment(x0, y0, x1, y1, ink);
                    }
                }
            }

            target.SetPixels32(_pixelScratch);
            target.Apply(false, false);
        }

        private void RasterizeThickSegment(int x0, int y0, int x1, int y1, Color32 color)
        {
            int dx = Mathf.Abs(x1 - x0);
            int dy = Mathf.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;

            while (true)
            {
                StampDisc(x0, y0, 1, color);
                if (x0 == x1 && y0 == y1)
                {
                    break;
                }

                int e2 = 2 * err;
                if (e2 > -dy)
                {
                    err -= dy;
                    x0 += sx;
                }

                if (e2 < dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        private void StampDisc(int cx, int cy, int radius, Color32 color)
        {
            for (int oy = -radius; oy <= radius; oy++)
            {
                int py = cy + oy;
                if (py < 0 || py >= SigilTexResolution)
                {
                    continue;
                }

                for (int ox = -radius; ox <= radius; ox++)
                {
                    int px = cx + ox;
                    if (px < 0 || px >= SigilTexResolution)
                    {
                        continue;
                    }

                    _pixelScratch[(py * SigilTexResolution) + px] = color;
                }
            }
        }
    }
}
