using System;
using TMPro;
using UnityEngine;
using RitualSummoning.Containers;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.Ritual
{
    /// <summary>
    /// Instantiates and presents the summoned 3D <see cref="SummonCardSO"/> prefab floating above
    /// the Floor Ritual Circle facing the VR camera, with smooth pop-in scaling and hover bobbing.
    /// Zero heap allocations in Update().
    /// </summary>
    public sealed class CardSpawner : MonoBehaviour
    {
        private static readonly int BaseColorShaderId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorShaderId = Shader.PropertyToID("_EmissionColor");

        [Header("Dependencies")]
        [SerializeField] private RitualStateMachine stateMachine = null;
        [SerializeField] private CascadingSummonManager summonManager = null;
        [SerializeField] private Transform ritualCenterTransform = null;
        [SerializeField] private SummonOutcomeEventChannelSO summonOutcomeChannel = null;
        [SerializeField] private RitualStateEventChannelSO stateChangedChannel = null;

        [Header("3D Reveal Layout & Animation")]
        [SerializeField, Min(0.3f)] private float hoverHeightMeters = 1.28f;
        [SerializeField, Range(0.15f, 1.5f)] private float revealScaleDuration = 0.45f;
        [SerializeField, Min(0f)] private float hoverBobAmplitude = 0.035f;
        [SerializeField, Min(0.1f)] private float hoverBobSpeed = 2.0f;
        [SerializeField] private float cardVisualScale = 1.0f;
        [SerializeField] private bool continuouslyTrackCameraYaw = true;

        [Header("Audio")]
        [SerializeField] private AudioSource revealAudioSource = null;

        public event Action<GameObject, SummonOutcomeData> OnCardObjectSpawned;

        private MaterialPropertyBlock _propertyBlock;
        private Material _fallbackFrameMaterial;
        private Material _fallbackFaceMaterial;
        private GameObject _activeCardObject;
        private Vector3 _anchorWorldPos;
        private Vector3 _targetScale = Vector3.one;
        private float _revealElapsed;
        private bool _isCardActive;

        public GameObject ActiveCardObject => _activeCardObject;

        private void Awake()
        {
            _propertyBlock = new MaterialPropertyBlock();
            if (revealAudioSource == null)
            {
                revealAudioSource = GetComponent<AudioSource>();
            }
        }

        private void OnEnable()
        {
            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised += HandleSummonOutcome;
            }

            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised += HandleStateChanged;
            }
            else if (stateMachine != null)
            {
                stateMachine.OnStateChanged += HandleStateChanged;
            }
        }

        private void OnDisable()
        {
            if (summonOutcomeChannel != null)
            {
                summonOutcomeChannel.OnEventRaised -= HandleSummonOutcome;
            }

            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised -= HandleStateChanged;
            }
            else if (stateMachine != null)
            {
                stateMachine.OnStateChanged -= HandleStateChanged;
            }
        }

        private void OnDestroy()
        {
            DespawnActiveCard();

            if (_fallbackFrameMaterial != null)
            {
                Destroy(_fallbackFrameMaterial);
            }

            if (_fallbackFaceMaterial != null)
            {
                Destroy(_fallbackFaceMaterial);
            }
        }

        private void Update()
        {
            if (!_isCardActive || _activeCardObject == null)
            {
                return;
            }

            _revealElapsed += Time.unscaledDeltaTime;
            float normT = Mathf.Clamp01(_revealElapsed / Mathf.Max(0.05f, revealScaleDuration));
            float easedScale = EvaluateOutBack(normT);
            _activeCardObject.transform.localScale = _targetScale * easedScale;

            float bobOffset = Mathf.Sin(_revealElapsed * hoverBobSpeed) * hoverBobAmplitude;
            _activeCardObject.transform.position = _anchorWorldPos + (Vector3.up * bobOffset);

            if (continuouslyTrackCameraYaw)
            {
                Quaternion targetRot = ComputeFacingCameraRotation(_anchorWorldPos);
                _activeCardObject.transform.rotation = Quaternion.Slerp(
                    _activeCardObject.transform.rotation,
                    targetRot,
                    1f - Mathf.Exp(-6f * Time.unscaledDeltaTime));
            }
        }

        /// <summary>
        /// Spawns or updates the floating 3D card for <paramref name="outcome"/>.
        /// </summary>
        public void SpawnForOutcome(SummonOutcomeData outcome)
        {
            if (_propertyBlock == null)
            {
                _propertyBlock = new MaterialPropertyBlock();
            }

            DespawnActiveCard();

            SummonCardSO cardAsset = null;
            if (summonManager != null)
            {
                summonManager.TryResolveCard(outcome.cardId, outcome.tierIndex, out cardAsset, out _);
            }

            Vector3 basePos = ritualCenterTransform != null
                ? ritualCenterTransform.position
                : outcome.ritualWorldOrigin;
            _anchorWorldPos = basePos + (Vector3.up * hoverHeightMeters);
            Quaternion facingRot = ComputeFacingCameraRotation(_anchorWorldPos);

            if (cardAsset != null && cardAsset.CardPrefab != null)
            {
                _activeCardObject = Instantiate(cardAsset.CardPrefab, _anchorWorldPos, facingRot);
                _targetScale = _activeCardObject.transform.localScale * cardVisualScale;
            }
            else
            {
                _activeCardObject = BuildProceduralCardObject(outcome, cardAsset, _anchorWorldPos, facingRot);
                _targetScale = Vector3.one * cardVisualScale;
            }

            _activeCardObject.transform.localScale = Vector3.zero;
            _revealElapsed = 0f;
            _isCardActive = true;

            if (revealAudioSource != null && cardAsset != null && cardAsset.RevealStinger != null)
            {
                revealAudioSource.PlayOneShot(cardAsset.RevealStinger);
            }

            OnCardObjectSpawned?.Invoke(_activeCardObject, outcome);
        }

        /// <summary>Removes the currently revealed 3D card from the ritual circle.</summary>
        public void DespawnActiveCard()
        {
            _isCardActive = false;
            if (_activeCardObject != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(_activeCardObject);
                }
                else
                {
                    DestroyImmediate(_activeCardObject);
                }

                _activeCardObject = null;
            }
        }

        private void HandleSummonOutcome(SummonOutcomeData outcome)
        {
            SpawnForOutcome(outcome);
        }

        private void HandleStateChanged(RitualStateTransition transition)
        {
            if (transition.previousState == RitualState.CardRevealed && transition.currentState != RitualState.CardRevealed)
            {
                DespawnActiveCard();
            }
        }

        private static Quaternion ComputeFacingCameraRotation(Vector3 fromWorldPos)
        {
            Camera cam = Camera.main;
            if (cam == null)
            {
                return Quaternion.identity;
            }

            Vector3 toCamera = cam.transform.position - fromWorldPos;
            toCamera.y *= 0.25f;
            if (toCamera.sqrMagnitude < 0.0001f)
            {
                return Quaternion.identity;
            }

            return Quaternion.LookRotation(-toCamera.normalized, Vector3.up);
        }

        private static float EvaluateOutBack(float t)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float u = t - 1f;
            return 1f + (c3 * u * u * u) + (c1 * u * u);
        }

        private GameObject BuildProceduralCardObject(
            SummonOutcomeData outcome,
            SummonCardSO cardAsset,
            Vector3 worldPos,
            Quaternion rotation)
        {
            var root = new GameObject($"SummonedCard_{outcome.cardId}");
            root.transform.SetPositionAndRotation(worldPos, rotation);

            EnsureFallbackMaterials();

            // Outer glowing frame slab.
            GameObject frame = GameObject.CreatePrimitive(PrimitiveType.Cube);
            frame.name = "CardFrame";
            frame.transform.SetParent(root.transform, false);
            frame.transform.localScale = new Vector3(0.34f, 0.48f, 0.018f);
            RemoveColliderIfPresent(frame);

            Renderer frameRenderer = frame.GetComponent<Renderer>();
            if (frameRenderer != null && _fallbackFrameMaterial != null)
            {
                frameRenderer.sharedMaterial = _fallbackFrameMaterial;
                _propertyBlock.Clear();
                _propertyBlock.SetColor(BaseColorShaderId, Color.Lerp(new Color(0.08f, 0.09f, 0.14f, 1f), outcome.auraColor, 0.35f));
                _propertyBlock.SetColor(EmissionColorShaderId, outcome.auraColor * 1.6f);
                frameRenderer.SetPropertyBlock(_propertyBlock);
            }

            // Inner artwork backing plate.
            GameObject face = GameObject.CreatePrimitive(PrimitiveType.Quad);
            face.name = "CardFace";
            face.transform.SetParent(root.transform, false);
            face.transform.localPosition = new Vector3(0f, 0.03f, -0.011f);
            face.transform.localRotation = Quaternion.identity;
            face.transform.localScale = new Vector3(0.28f, 0.32f, 1f);
            RemoveColliderIfPresent(face);

            Renderer faceRenderer = face.GetComponent<Renderer>();
            if (faceRenderer != null && _fallbackFaceMaterial != null)
            {
                faceRenderer.sharedMaterial = _fallbackFaceMaterial;
                _propertyBlock.Clear();
                _propertyBlock.SetColor(BaseColorShaderId, outcome.auraColor);
                faceRenderer.SetPropertyBlock(_propertyBlock);
            }

            // 3D title & rarity label using TMP.
            var labelGo = new GameObject("CardLabelTMP");
            labelGo.transform.SetParent(root.transform, false);
            labelGo.transform.localPosition = new Vector3(0f, -0.175f, -0.012f);
            labelGo.transform.localRotation = Quaternion.identity;
            labelGo.transform.localScale = Vector3.one * 0.025f;

            var tmp = labelGo.AddComponent<TextMeshPro>();
            tmp.text = $"{outcome.cardName}\n<size=70%>{outcome.rarityTier.ToString().ToUpperInvariant()}</size>";
            tmp.fontSize = 11f;
            tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = Color.white;
            tmp.rectTransform.sizeDelta = new Vector2(12f, 4f);

            if (cardAsset != null && cardAsset.Artwork != null)
            {
                var spriteGo = new GameObject("CardArtwork");
                spriteGo.transform.SetParent(root.transform, false);
                spriteGo.transform.localPosition = new Vector3(0f, 0.03f, -0.013f);
                spriteGo.transform.localScale = new Vector3(0.06f, 0.06f, 0.06f);
                var sr = spriteGo.AddComponent<SpriteRenderer>();
                sr.sprite = cardAsset.Artwork;
            }

            return root;
        }

        private void EnsureFallbackMaterials()
        {
            if (_fallbackFrameMaterial == null)
            {
                Shader lit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                if (lit != null)
                {
                    _fallbackFrameMaterial = new Material(lit);
                    _fallbackFrameMaterial.EnableKeyword("_EMISSION");
                }
            }

            if (_fallbackFaceMaterial == null)
            {
                Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
                if (unlit != null)
                {
                    _fallbackFaceMaterial = new Material(unlit);
                }
            }
        }

        private static void RemoveColliderIfPresent(GameObject go)
        {
            Collider col = go.GetComponent<Collider>();
            if (col != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(col);
                }
                else
                {
                    DestroyImmediate(col);
                }
            }
        }
    }
}
