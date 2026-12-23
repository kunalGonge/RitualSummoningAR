using System;
using System.Collections.Generic;
using UnityEngine;
using RitualSummoning.Core;

namespace RitualSummoning.Containers
{
    /// <summary>
    /// Isolated rarity tier container (<c>CommonBox</c>, <c>RareBox</c>, <c>EpicBox</c>, <c>LegendaryBox</c>).
    /// Tested sequentially by <c>CascadingSummonManager</c> until a box catches or hits the 100% ceiling.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Box_NewRarity",
        menuName = "Ritual Summoning/Containers/Rarity Box")]
    public sealed class RarityBoxSO : ScriptableObject
    {
        [Header("Tier Configuration")]
        [SerializeField, Min(0)] private int tierIndex;
        [SerializeField] private RarityTier rarityTier = RarityTier.Common;
        [SerializeField] private string boxName = "Common Box";
        [SerializeField, ColorUsage(true, true)] private Color tierColor = Color.white;

        [Header("Cascading Probability")]
        [SerializeField, Range(0f, 1f)] private float catchChance = 0.55f;

        [Tooltip("Signed adjustment scaled by normalized drawing quality [0..1]. Negative on Common allows complex drawings to escalate upward more often.")]
        [SerializeField, Range(-0.25f, 0.25f)] private float qualityInfluence = -0.08f;

        [Tooltip("When enabled (e.g. LegendaryBox), catchChance is locked to 1.0 (100%) as the cascade ceiling.")]
        [SerializeField] private bool isGuaranteedCeiling;

        [Header("Pool")]
        [SerializeField] private List<SummonCardSO> cards = new List<SummonCardSO>();

        public int TierIndex => tierIndex;
        public RarityTier RarityTier => rarityTier;
        public string BoxName => boxName;
        public Color TierColor => tierColor;
        public float BaseCatchChance => isGuaranteedCeiling ? 1f : catchChance;
        public float QualityInfluence => isGuaranteedCeiling ? 0f : qualityInfluence;
        public bool IsGuaranteedCeiling => isGuaranteedCeiling;
        public IReadOnlyList<SummonCardSO> Cards => cards;

        /// <summary>
        /// Computes clamped catch probability incorporating optional stroke quality/complexity.
        /// Guaranteed ceiling boxes always return <c>1.0f</c>.
        /// </summary>
        public float EvaluateCatchChance(float normalizedQuality)
        {
            if (isGuaranteedCeiling)
            {
                return 1f;
            }

            float clampedQuality = Mathf.Clamp01(normalizedQuality);
            return Mathf.Clamp01(catchChance + (clampedQuality * qualityInfluence));
        }

        /// <summary>
        /// Tests whether this container catches the ritual roll for a provided uniform <paramref name="roll01"/> in [0, 1].
        /// </summary>
        public bool TryRollCatch(float normalizedQuality, float roll01, out float effectiveChance)
        {
            effectiveChance = EvaluateCatchChance(normalizedQuality);
            if (isGuaranteedCeiling)
            {
                return true;
            }

            return Mathf.Clamp01(roll01) <= effectiveChance;
        }

        /// <summary>
        /// Zero-allocation weighted selection from <see cref="cards"/> using a caller-provided uniform value in [0, 1].
        /// Returns <c>null</c> only if no valid cards are configured.
        /// </summary>
        public SummonCardSO SelectCard(float uniform01)
        {
            if (cards == null || cards.Count == 0)
            {
                return null;
            }

            float totalWeight = 0f;
            SummonCardSO lastValid = null;

            for (int i = 0; i < cards.Count; i++)
            {
                SummonCardSO candidate = cards[i];
                if (candidate == null)
                {
                    continue;
                }

                lastValid = candidate;
                totalWeight += Mathf.Max(0.01f, candidate.SelectionWeight);
            }

            if (lastValid == null)
            {
                return null;
            }

            float cursor = Mathf.Clamp01(uniform01) * totalWeight;
            float accumulated = 0f;

            for (int i = 0; i < cards.Count; i++)
            {
                SummonCardSO candidate = cards[i];
                if (candidate == null)
                {
                    continue;
                }

                accumulated += Mathf.Max(0.01f, candidate.SelectionWeight);
                if (cursor <= accumulated)
                {
                    return candidate;
                }
            }

            return lastValid;
        }

        /// <summary>
        /// Resolves a card inside this container by <paramref name="cardId"/> without LINQ or allocations.
        /// Used by both local discovery records and Phase 5 client RPC resolution.
        /// </summary>
        public bool TryGetCardById(string cardId, out SummonCardSO foundCard)
        {
            foundCard = null;
            if (string.IsNullOrEmpty(cardId) || cards == null)
            {
                return false;
            }

            for (int i = 0; i < cards.Count; i++)
            {
                SummonCardSO candidate = cards[i];
                if (candidate != null && string.Equals(candidate.CardId, cardId, StringComparison.Ordinal))
                {
                    foundCard = candidate;
                    return true;
                }
            }

            return false;
        }

        private void OnValidate()
        {
            tierIndex = Mathf.Max(0, tierIndex);

            if (rarityTier == RarityTier.Legendary)
            {
                // Enforce the ceiling invariant cleanly so designers cannot break cascade termination.
                isGuaranteedCeiling = true;
            }

            if (isGuaranteedCeiling)
            {
                catchChance = 1f;
            }

            if (string.IsNullOrWhiteSpace(boxName))
            {
                boxName = $"{rarityTier} Box";
            }
        }
    }
}
