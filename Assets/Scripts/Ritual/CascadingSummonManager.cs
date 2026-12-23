using System;
using System.Collections.Generic;
using UnityEngine;
using RitualSummoning.Containers;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.Ritual
{
    /// <summary>
    /// Executes the cascading rarity container flow (<c>CommonBox -&gt; RareBox -&gt; EpicBox -&gt; LegendaryBox</c>).
    /// Emits step-by-step <see cref="CascadeRollStep"/> events so floor VFX pulses escalate tension before reveal.
    /// Zero per-frame heap allocations during channeling.
    /// </summary>
    public sealed class CascadingSummonManager : MonoBehaviour
    {
        [Header("Core Dependencies")]
        [SerializeField] private RitualStateMachine stateMachine = null;
        [SerializeField] private Transform ritualOriginTransform = null;
        [SerializeField] private RarityBoxSO[] orderedRarityBoxes = Array.Empty<RarityBoxSO>();

        [Header("Event Channels")]
        [SerializeField] private RitualEvaluationEventChannelSO evaluationChannel = null;
        [SerializeField] private TierEscalationEventChannelSO tierEscalationChannel = null;
        [SerializeField] private SummonOutcomeEventChannelSO summonOutcomeChannel = null;
        [SerializeField] private VoidEventChannelSO clearFloorChannel = null;

        [Header("Channeling Pacing")]
        [SerializeField, Range(0.05f, 1.5f)] private float stepIntervalSeconds = 0.42f;
        [SerializeField] private bool deferToServerAuthorityWhenNetworked = false;

        public event Action<CascadeRollStep> OnTierEscalated;
        public event Action<SummonOutcomeData> OnSummonCompleted;

        private readonly List<CascadeRollStep> _pendingCascadeSteps = new List<CascadeRollStep>(8);
        private readonly HashSet<string> _discoveredCardIds = new HashSet<string>(StringComparer.Ordinal);

        private SummonOutcomeData _pendingOutcome;
        private int _playbackIndex;
        private float _stepTimer;
        private bool _isPlayingCascade;

        public IReadOnlyList<RarityBoxSO> OrderedRarityBoxes => orderedRarityBoxes;
        public bool IsChannelingSequenceActive => _isPlayingCascade;
        public bool DeferToServerAuthority
        {
            get => deferToServerAuthorityWhenNetworked;
            set => deferToServerAuthorityWhenNetworked = value;
        }

        private void OnEnable()
        {
            if (evaluationChannel != null)
            {
                evaluationChannel.OnEventRaised += HandleEvaluationCompleted;
            }
        }

        private void OnDisable()
        {
            if (evaluationChannel != null)
            {
                evaluationChannel.OnEventRaised -= HandleEvaluationCompleted;
            }
        }

        private void Update()
        {
            if (!_isPlayingCascade)
            {
                return;
            }

            _stepTimer -= Time.unscaledDeltaTime;
            if (_stepTimer > 0f)
            {
                return;
            }

            if (_playbackIndex < _pendingCascadeSteps.Count)
            {
                CascadeRollStep step = _pendingCascadeSteps[_playbackIndex];
                _playbackIndex++;

                OnTierEscalated?.Invoke(step);
                tierEscalationChannel?.RaiseEvent(step);

                _stepTimer = stepIntervalSeconds;
                return;
            }

            CompleteCascadeReveal();
        }

        /// <summary>
        /// Assigns ordered <see cref="RarityBoxSO"/> containers at runtime or editor setup.
        /// </summary>
        public void ConfigureBoxes(RarityBoxSO[] boxes)
        {
            orderedRarityBoxes = boxes ?? Array.Empty<RarityBoxSO>();
        }

        /// <summary>
        /// Triggers the cascading roll sequence locally for a validated <see cref="RitualEvaluationResult"/>.
        /// </summary>
        public void BeginCascade(RitualEvaluationResult evaluationResult)
        {
            if (!evaluationResult.isValidRitual || orderedRarityBoxes == null || orderedRarityBoxes.Length == 0)
            {
                stateMachine?.ResetToIdle();
                return;
            }

            int runtimeSeed = evaluationResult.discoverySignatureHash ^ Environment.TickCount ^ Time.frameCount;
            if (!ResolveCascadeSynchronous(evaluationResult, runtimeSeed, _pendingCascadeSteps, out _pendingOutcome))
            {
                stateMachine?.ResetToIdle();
                return;
            }

            _playbackIndex = 0;
            _stepTimer = 0.05f;
            _isPlayingCascade = true;
        }

        /// <summary>
        /// Computes the complete cascading roll (`CommonBox -> ... -> LegendaryBox`) deterministically
        /// from <paramref name="seed"/>. Shared between local play and Phase 5 Server Authority.
        /// </summary>
        public bool ResolveCascadeSynchronous(
            RitualEvaluationResult evaluationResult,
            int seed,
            List<CascadeRollStep> outSteps,
            out SummonOutcomeData outcome)
        {
            outSteps?.Clear();
            outcome = default;

            if (orderedRarityBoxes == null || orderedRarityBoxes.Length == 0)
            {
                return false;
            }

            var rng = new System.Random(seed);
            float quality = Mathf.Clamp01(evaluationResult.features.qualityScore);

            RarityBoxSO winningBox = null;
            int winningIndex = orderedRarityBoxes.Length - 1;

            for (int i = 0; i < orderedRarityBoxes.Length; i++)
            {
                RarityBoxSO box = orderedRarityBoxes[i];
                if (box == null)
                {
                    continue;
                }

                bool isLastBox = i == orderedRarityBoxes.Length - 1;
                float roll = (float)rng.NextDouble();
                bool caught = box.TryRollCatch(quality, roll, out float effectiveChance) || isLastBox;

                outSteps?.Add(new CascadeRollStep
                {
                    tierIndex = box.TierIndex,
                    tier = box.RarityTier,
                    tierColor = box.TierColor,
                    effectiveCatchChance = isLastBox ? 1f : effectiveChance,
                    rollValue = roll,
                    didCatch = caught,
                    totalStepsAttempted = i + 1
                });

                if (caught)
                {
                    winningBox = box;
                    winningIndex = box.TierIndex;
                    break;
                }
            }

            if (winningBox == null)
            {
                return false;
            }

            SummonCardSO selectedCard = winningBox.SelectCard((float)rng.NextDouble());
            if (selectedCard == null)
            {
                // Fallback scan downward if a high-tier box has no cards configured yet.
                for (int i = orderedRarityBoxes.Length - 1; i >= 0 && selectedCard == null; i--)
                {
                    if (orderedRarityBoxes[i] != null)
                    {
                        selectedCard = orderedRarityBoxes[i].SelectCard((float)rng.NextDouble());
                        if (selectedCard != null)
                        {
                            winningBox = orderedRarityBoxes[i];
                            winningIndex = winningBox.TierIndex;
                        }
                    }
                }
            }

            string resolvedId = selectedCard != null ? selectedCard.CardId : $"fallback_{winningBox.RarityTier.ToString().ToLowerInvariant()}";
            string resolvedName = selectedCard != null ? selectedCard.CardName : $"{winningBox.RarityTier} Relic";
            Color resolvedAura = selectedCard != null ? selectedCard.AuraColor : winningBox.TierColor;
            bool isNew = _discoveredCardIds.Add(resolvedId);

            Vector3 origin = ritualOriginTransform != null ? ritualOriginTransform.position : Vector3.zero;
            outcome = new SummonOutcomeData
            {
                cardId = resolvedId,
                cardName = resolvedName,
                rarityTier = winningBox.RarityTier,
                tierIndex = winningIndex,
                auraColor = resolvedAura,
                discoverySignatureHash = evaluationResult.discoverySignatureHash,
                isNewDiscovery = isNew,
                ritualWorldOrigin = origin
            };

            return true;
        }

        /// <summary>
        /// Looks up a <see cref="SummonCardSO"/> by <paramref name="cardId"/> and <paramref name="tierIndex"/>.
        /// </summary>
        public bool TryResolveCard(string cardId, int tierIndex, out SummonCardSO card, out RarityBoxSO box)
        {
            card = null;
            box = null;
            if (orderedRarityBoxes == null || string.IsNullOrEmpty(cardId))
            {
                return false;
            }

            for (int i = 0; i < orderedRarityBoxes.Length; i++)
            {
                RarityBoxSO candidate = orderedRarityBoxes[i];
                if (candidate != null && candidate.TierIndex == tierIndex && candidate.TryGetCardById(cardId, out card))
                {
                    box = candidate;
                    return true;
                }
            }

            for (int i = 0; i < orderedRarityBoxes.Length; i++)
            {
                RarityBoxSO candidate = orderedRarityBoxes[i];
                if (candidate != null && candidate.TryGetCardById(cardId, out card))
                {
                    box = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Plays back an authoritative server outcome on remote multiplayer clients.
        /// </summary>
        public void ApplyAuthoritativeClientOutcome(string cardId, int tierIndex, int discoveryHash)
        {
            _isPlayingCascade = false;
            TryResolveCard(cardId, tierIndex, out SummonCardSO card, out RarityBoxSO box);

            Vector3 origin = ritualOriginTransform != null ? ritualOriginTransform.position : Vector3.zero;
            _pendingOutcome = new SummonOutcomeData
            {
                cardId = cardId,
                cardName = card != null ? card.CardName : cardId,
                rarityTier = card != null ? card.RarityTier : (box != null ? box.RarityTier : (RarityTier)Mathf.Clamp(tierIndex, 0, 3)),
                tierIndex = tierIndex,
                auraColor = card != null ? card.AuraColor : (box != null ? box.TierColor : Color.white),
                discoverySignatureHash = discoveryHash,
                isNewDiscovery = _discoveredCardIds.Add(cardId),
                ritualWorldOrigin = origin
            };

            CompleteCascadeReveal();
        }

        private void HandleEvaluationCompleted(RitualEvaluationResult result)
        {
            if (deferToServerAuthorityWhenNetworked || !result.isValidRitual)
            {
                return;
            }

            BeginCascade(result);
        }

        private void CompleteCascadeReveal()
        {
            _isPlayingCascade = false;
            clearFloorChannel?.RaiseEvent();

            if (stateMachine != null)
            {
                if (stateMachine.CurrentState == RitualState.Channeling)
                {
                    stateMachine.RevealCard();
                }
                else
                {
                    stateMachine.ForceApplyNetworkState(RitualState.CardRevealed);
                }
            }

            OnSummonCompleted?.Invoke(_pendingOutcome);
            summonOutcomeChannel?.RaiseEvent(_pendingOutcome);
        }
    }
}
