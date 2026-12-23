using System;
using UnityEngine;

namespace RitualSummoning.Core
{
    /// <summary>
    /// High-level lifecycle states for a single ritual attempt.
    /// Byte-backed so Phase 2 networking can serialize state with minimal bandwidth.
    /// </summary>
    public enum RitualState : byte
    {
        Idle = 0,
        Drawing = 1,
        Evaluating = 2,
        Channeling = 3,
        CardRevealed = 4
    }

    /// <summary>
    /// Rarity tiers matching the cascading box hierarchy (index 0 -> 3).
    /// </summary>
    public enum RarityTier : byte
    {
        Common = 0,
        Rare = 1,
        Epic = 2,
        Legendary = 3
    }

    /// <summary>
    /// Active evaluation strategy determined by player progression (tutorial vs open discovery).
    /// </summary>
    public enum RitualEvaluationMode : byte
    {
        TutorialTemplate = 0,
        FreeDiscovery = 1
    }

    /// <summary>
    /// Immutable payload emitted whenever <see cref="RitualStateMachine"/> completes a transition.
    /// </summary>
    [Serializable]
    public struct RitualStateTransition
    {
        public RitualState previousState;
        public RitualState currentState;
        public float unscaledTime;

        public RitualStateTransition(RitualState previousState, RitualState currentState, float unscaledTime)
        {
            this.previousState = previousState;
            this.currentState = currentState;
            this.unscaledTime = unscaledTime;
        }
    }

    /// <summary>
    /// Serializable normalized stroke payload produced on stroke completion.
    /// Designed for zero-refactor Netcode ServerRpc/ClientRpc transmission in Phase 5.
    /// </summary>
    [Serializable]
    public struct StrokeCompletedData
    {
        public string brushId;
        public Vector2[] normalizedPoints;
        public float worldLength;
        public bool isClosedLoop;
        public float completedAtTime;
    }

    /// <summary>
    /// Geometric signature extracted from player floor strokes during ritual evaluation.
    /// </summary>
    [Serializable]
    public struct RitualGeometricFeatures
    {
        public int strokeCount;
        public float totalLength;
        public float symmetryScore;
        public int closedLoopCount;
        public float boundingBoxRatio;
        public float angularComplexity;
        public int deterministicSeed;
        public float qualityScore;
    }

    /// <summary>
    /// Result emitted by the ritual evaluator before entering the channeling cascade.
    /// </summary>
    [Serializable]
    public struct RitualEvaluationResult
    {
        public bool isValidRitual;
        public RitualEvaluationMode mode;
        public float matchScore;
        public int discoverySignatureHash;
        public string matchedTemplateId;
        public RitualGeometricFeatures features;
    }

    /// <summary>
    /// Step-by-step telemetry emitted while cascading through rarity boxes so VFX/audio
    /// can pulse the floor ritual circle per tier.
    /// </summary>
    [Serializable]
    public struct CascadeRollStep
    {
        public int tierIndex;
        public RarityTier tier;
        public Color tierColor;
        public float effectiveCatchChance;
        public float rollValue;
        public bool didCatch;
        public int totalStepsAttempted;
    }

    /// <summary>
    /// Network-ready summon result identifying the winning card and tier by ID/index
    /// rather than direct Unity asset references.
    /// </summary>
    [Serializable]
    public struct SummonOutcomeData
    {
        public string cardId;
        public string cardName;
        public RarityTier rarityTier;
        public int tierIndex;
        public Color auraColor;
        public int discoverySignatureHash;
        public bool isNewDiscovery;
        public Vector3 ritualWorldOrigin;
    }
}
