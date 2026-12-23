using System;
using UnityEngine;
using RitualSummoning.Core;

namespace RitualSummoning.Containers
{
    /// <summary>
    /// Built-in canonical shapes available when auto-populating starter tutorial rune templates.
    /// </summary>
    public enum StarterRuneShape : byte
    {
        Custom = 0,
        Circle = 1,
        Triangle = 2,
        Diamond = 3
    }

    /// <summary>
    /// Defines a starter rune template displayed inside the Grimoire during the tutorial phase
    /// and matched by Phase 3 <c>RitualEvaluator</c> using $1 / $P recognition.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Template_NewTutorialRune",
        menuName = "Ritual Summoning/Containers/Ritual Tutorial Template")]
    public sealed class RitualTemplateSO : ScriptableObject
    {
        [Header("Identity")]
        [SerializeField] private string templateId = "tutorial_circle";
        [SerializeField] private string displayName = "Circle of Calling";
        [SerializeField] private RarityTier targetTierHint = RarityTier.Common;
        [SerializeField] private StarterRuneShape presetShape = StarterRuneShape.Circle;

        [Header("Grimoire Guidance")]
        [SerializeField, TextArea(2, 4)]
        private string tutorialGuidance =
            "Point your brush at the floor circle, hold Trigger to trace the rune, then press Summon.";

        [SerializeField] private Sprite previewSprite = null;
        [SerializeField, ColorUsage(true, true)] private Color strokePreviewColor = new Color(0.35f, 0.90f, 1.0f, 1.0f);

        [Header("Matching Geometry (Normalized [-1, 1])")]
        [SerializeField, Range(0.3f, 0.95f)] private float passThreshold = 0.65f;
        [SerializeField] private Vector2[] normalizedPoints = Array.Empty<Vector2>();

        public string TemplateId => templateId;
        public string DisplayName => displayName;
        public RarityTier TargetTierHint => targetTierHint;
        public string TutorialGuidance => tutorialGuidance;
        public Sprite PreviewSprite => previewSprite;
        public Color StrokePreviewColor => strokePreviewColor;
        public float PassThreshold => passThreshold;
        public Vector2[] NormalizedPoints => normalizedPoints;

        /// <summary>
        /// Ensures valid normalized sample points exist when configured with a built-in starter preset.
        /// </summary>
        public Vector2[] GetOrBuildPoints()
        {
            if (normalizedPoints != null && normalizedPoints.Length >= 4)
            {
                return normalizedPoints;
            }

            return BuildPresetPoints(presetShape == StarterRuneShape.Custom ? StarterRuneShape.Circle : presetShape);
        }

        private void OnValidate()
        {
            if (string.IsNullOrWhiteSpace(templateId) && !string.IsNullOrWhiteSpace(name))
            {
                templateId = name.Trim().ToLowerInvariant().Replace(' ', '_');
            }

            if (presetShape != StarterRuneShape.Custom &&
                (normalizedPoints == null || normalizedPoints.Length < 4))
            {
                normalizedPoints = BuildPresetPoints(presetShape);
            }
        }

        private static Vector2[] BuildPresetPoints(StarterRuneShape shape)
        {
            switch (shape)
            {
                case StarterRuneShape.Triangle:
                    return BuildPolygon(3, 36, Mathf.PI * 0.5f);

                case StarterRuneShape.Diamond:
                    return BuildPolygon(4, 40, Mathf.PI * 0.5f);

                case StarterRuneShape.Circle:
                default:
                    return BuildPolygon(36, 48, 0f);
            }
        }

        private static Vector2[] BuildPolygon(int sides, int totalSamples, float startAngleRad)
        {
            var points = new Vector2[totalSamples];
            for (int i = 0; i < totalSamples; i++)
            {
                float t = (float)i / (totalSamples - 1);
                float edgeFloat = t * sides;
                int edgeIndex = Mathf.Min(sides - 1, Mathf.FloorToInt(edgeFloat));
                float localT = edgeFloat - edgeIndex;

                float a0 = startAngleRad + (edgeIndex * 2f * Mathf.PI / sides);
                float a1 = startAngleRad + (((edgeIndex + 1) % sides) * 2f * Mathf.PI / sides);

                Vector2 p0 = new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * 0.82f;
                Vector2 p1 = new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * 0.82f;
                points[i] = Vector2.Lerp(p0, p1, localT);
            }

            return points;
        }
    }
}
