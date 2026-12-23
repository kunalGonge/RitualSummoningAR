using UnityEngine;

namespace RitualSummoning.Core
{
    /// <summary>
    /// Contract for all ritual drawing brushes (default ink now, unlockable/subscription styles in Phase 2).
    /// </summary>
    public interface IBrushStyle
    {
        /// <summary>Stable unique identifier used for persistence and multiplayer sync.</summary>
        string BrushId { get; }

        /// <summary>Human-readable name displayed in brush selectors or grimoire UI.</summary>
        string DisplayName { get; }

        /// <summary>Material applied to pooled floor stroke renderers.</summary>
        Material Material { get; }

        /// <summary>Base stroke width in world meters.</summary>
        float Width { get; }

        /// <summary>Primary emissive glow color passed into the stroke material/renderer.</summary>
        Color GlowColor { get; }

        /// <summary>Multiplier controlling HDR emissive boost.</summary>
        float GlowIntensity { get; }

        /// <summary>Minimum world-space distance (meters) before appending a new stroke point.</summary>
        float MinVertexDistance { get; }

        /// <summary>Exponential moving average weight in [0, 1] for VR hand jitter smoothing.</summary>
        float SmoothingFactor { get; }
    }

    /// <summary>
    /// Base ScriptableObject implementing <see cref="IBrushStyle"/> so brush variants can be
    /// assigned cleanly in Inspector slots while consumers remain coupled only to <see cref="IBrushStyle"/>.
    /// </summary>
    public abstract class BrushStyleSO : ScriptableObject, IBrushStyle
    {
        public abstract string BrushId { get; }
        public abstract string DisplayName { get; }
        public abstract Material Material { get; }
        public abstract float Width { get; }
        public abstract Color GlowColor { get; }
        public abstract float GlowIntensity { get; }
        public abstract float MinVertexDistance { get; }
        public abstract float SmoothingFactor { get; }
    }
}
