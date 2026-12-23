using UnityEngine;

namespace RitualSummoning.Core
{
    /// <summary>
    /// Default hand-drawn glowing ritual ink brush shipped with the single-player MVP.
    /// Additional brushes only need to implement <see cref="BrushStyleSO"/> or <see cref="IBrushStyle"/>.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Brush_DefaultInk",
        menuName = "Ritual Summoning/Brushes/Default Ink Brush")]
    public sealed class DefaultInkBrushSO : BrushStyleSO
    {
        [Header("Identity")]
        [SerializeField] private string brushId = "default_ritual_ink";
        [SerializeField] private string displayName = "Arcane Ink";

        [Header("Visuals")]
        [SerializeField] private Material brushMaterial = null;
        [SerializeField, Min(0.002f)] private float width = 0.018f;
        [SerializeField, ColorUsage(true, true)] private Color glowColor = new Color(0.32f, 0.88f, 1.0f, 1f);
        [SerializeField, Range(0.5f, 8f)] private float glowIntensity = 2.5f;

        [Header("VR Tracing & Smoothing")]
        [SerializeField, Range(0.003f, 0.05f)] private float minVertexDistance = 0.01f;
        [SerializeField, Range(0.05f, 1f)] private float smoothingFactor = 0.35f;

        public override string BrushId => brushId;
        public override string DisplayName => displayName;
        public override Material Material => brushMaterial;
        public override float Width => width;
        public override Color GlowColor => glowColor;
        public override float GlowIntensity => glowIntensity;
        public override float MinVertexDistance => minVertexDistance;
        public override float SmoothingFactor => smoothingFactor;

        private void OnValidate()
        {
            if (string.IsNullOrWhiteSpace(brushId))
            {
                brushId = string.IsNullOrWhiteSpace(name)
                    ? "default_ritual_ink"
                    : name.Trim().ToLowerInvariant().Replace(' ', '_');
            }

            width = Mathf.Max(0.002f, width);
            minVertexDistance = Mathf.Clamp(minVertexDistance, 0.003f, 0.05f);
            smoothingFactor = Mathf.Clamp(smoothingFactor, 0.05f, 1f);
            glowIntensity = Mathf.Clamp(glowIntensity, 0.5f, 8f);
        }
    }
}
