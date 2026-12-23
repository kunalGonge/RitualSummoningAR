using System;
using UnityEngine;
using RitualSummoning.Core;

namespace RitualSummoning.Containers
{
    /// <summary>
    /// Immutable-at-runtime data definition for an individual summonable 3D card asset.
    /// Looked up across clients using <see cref="CardId"/> and tier index without sending asset refs.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Card_NewSummon",
        menuName = "Ritual Summoning/Containers/Summon Card")]
    public sealed class SummonCardSO : ScriptableObject
    {
        [Header("Identity & Rarity")]
        [SerializeField] private string cardId = string.Empty;
        [SerializeField] private string cardName = "Unnamed Relic";
        [SerializeField] private RarityTier rarityTier = RarityTier.Common;
        [SerializeField, Min(0.01f)] private float selectionWeight = 1f;

        [Header("Presentation")]
        [SerializeField] private Sprite artwork = null;
        [SerializeField, ColorUsage(true, true)] private Color auraColor = Color.white;
        [SerializeField] private GameObject cardPrefab = null;
        [SerializeField, TextArea(2, 4)] private string loreSummary = string.Empty;
        [SerializeField] private AudioClip revealStinger = null;

        /// <summary>Stable unique card ID for notebook discovery logs and NGO RPC sync.</summary>
        public string CardId => cardId;
        public string CardName => cardName;
        public RarityTier RarityTier => rarityTier;
        public float SelectionWeight => selectionWeight;
        public Sprite Artwork => artwork;
        public Color AuraColor => auraColor;
        public GameObject CardPrefab => cardPrefab;
        public string LoreSummary => loreSummary;
        public AudioClip RevealStinger => revealStinger;

        private void OnValidate()
        {
            if (string.IsNullOrWhiteSpace(cardId) && !string.IsNullOrWhiteSpace(name))
            {
                cardId = SanitizeId(name);
            }

            if (string.IsNullOrWhiteSpace(cardName))
            {
                cardName = name;
            }

            selectionWeight = Mathf.Max(0.01f, selectionWeight);
        }

        private static string SanitizeId(string rawName)
        {
            // Keep asset-derived IDs deterministic, URL/JSON-safe, and free of whitespace.
            return rawName.Trim().ToLowerInvariant().Replace(' ', '_');
        }
    }
}
