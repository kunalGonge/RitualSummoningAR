using System;
using System.Collections.Generic;
using UnityEngine;
using RitualSummoning.Containers;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.Ritual
{
    /// <summary>
    /// Evaluates completed player floor strokes from <see cref="StrokeRecorder"/>.
    /// <list type="bullet">
    /// <item><description><b>Tutorial Phase:</b> Matches against starter templates via a lightweight $1 / $P recognizer.</description></item>
    /// <item><description><b>Free-Discovery Phase:</b> Extracts geometric features (stroke count, length, symmetry,
    /// closed loops, bounding box ratio, angular complexity), computes a deterministic hash seed, and checks
    /// similarity against internal hidden rune archetypes without exposing templates.</description></item>
    /// </list>
    /// </summary>
    public sealed class RitualEvaluator : MonoBehaviour
    {
        private const int ResamplePointCount = 32;
        private const float GoldenRatioPhi = 0.6180339887f;

        private struct HiddenRuneProfile
        {
            public string ProfileName;
            public int TargetStrokesMin;
            public int TargetStrokesMax;
            public bool PrefersClosedLoop;
            public float TargetSymmetry;
            public float TargetAspectRatio;
            public float TargetComplexity;
        }

        // Hidden archetypes never shown to the player; used to bias Free-Discovery affinity and quality cleanly.
        private static readonly HiddenRuneProfile[] HiddenProfiles =
        {
            new HiddenRuneProfile
            {
                ProfileName = "Ouroboros Seal",
                TargetStrokesMin = 1, TargetStrokesMax = 2,
                PrefersClosedLoop = true,
                TargetSymmetry = 0.80f, TargetAspectRatio = 0.85f, TargetComplexity = 0.35f
            },
            new HiddenRuneProfile
            {
                ProfileName = "Shattered Blade",
                TargetStrokesMin = 1, TargetStrokesMax = 3,
                PrefersClosedLoop = false,
                TargetSymmetry = 0.35f, TargetAspectRatio = 0.35f, TargetComplexity = 0.65f
            },
            new HiddenRuneProfile
            {
                ProfileName = "Star Convergence",
                TargetStrokesMin = 1, TargetStrokesMax = 5,
                PrefersClosedLoop = true,
                TargetSymmetry = 0.72f, TargetAspectRatio = 0.88f, TargetComplexity = 0.78f
            },
            new HiddenRuneProfile
            {
                ProfileName = "Twin Crescent",
                TargetStrokesMin = 2, TargetStrokesMax = 4,
                PrefersClosedLoop = false,
                TargetSymmetry = 0.65f, TargetAspectRatio = 0.70f, TargetComplexity = 0.50f
            },
            new HiddenRuneProfile
            {
                ProfileName = "Abyssal Lattice",
                TargetStrokesMin = 3, TargetStrokesMax = 8,
                PrefersClosedLoop = true,
                TargetSymmetry = 0.58f, TargetAspectRatio = 0.75f, TargetComplexity = 0.82f
            }
        };

        [Header("Dependencies & Event Channels")]
        [SerializeField] private RitualStateMachine stateMachine = null;
        [SerializeField] private StrokeRecorder strokeRecorder = null;
        [SerializeField] private RitualEvaluationEventChannelSO evaluationChannel = null;
        [SerializeField] private RitualStateEventChannelSO stateChangedChannel = null;
        [SerializeField] private VoidEventChannelSO tutorialFailedChannel = null;

        [Header("Tutorial Configuration")]
        [SerializeField] private RitualTemplateSO[] starterTemplates = Array.Empty<RitualTemplateSO>();
        [SerializeField, Min(0)] private int tutorialSummonLimit = 2;
        [SerializeField, Range(0.35f, 0.9f)] private float fallbackTutorialPassScore = 0.55f;

        [Header("Free-Discovery Thresholds")]
        [SerializeField, Min(0.05f)] private float minDiscoveryWorldLength = 0.08f;

        public event Action<RitualEvaluationResult> OnRitualEvaluated;

        // Pre-allocated scratch buffers so evaluation causes near-zero GC churn.
        private readonly Vector2[] _candidateResample = new Vector2[ResamplePointCount];
        private readonly Vector2[] _templateResample = new Vector2[ResamplePointCount];
        private readonly Vector2[] _rotatedScratch = new Vector2[ResamplePointCount];
        private readonly List<Vector2> _mergedStrokeScratch = new List<Vector2>(256);

        private int _successfulSummonsObserved;
        private RitualTemplateSO _preferredTutorialTemplate;

        public bool IsTutorialActive =>
            _successfulSummonsObserved < tutorialSummonLimit &&
            starterTemplates != null &&
            starterTemplates.Length > 0;

        private void OnEnable()
        {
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
            if (stateChangedChannel != null)
            {
                stateChangedChannel.OnEventRaised -= HandleStateChanged;
            }
            else if (stateMachine != null)
            {
                stateMachine.OnStateChanged -= HandleStateChanged;
            }
        }

        /// <summary>Updates completed summon progression (e.g. synced from notebook or save data).</summary>
        public void SetCompletedSummonCount(int completedCount)
        {
            _successfulSummonsObserved = Mathf.Max(0, completedCount);
        }

        /// <summary>Optionally hints which starter template page the player currently has open.</summary>
        public void SetPreferredTutorialTemplate(RitualTemplateSO template)
        {
            _preferredTutorialTemplate = template;
        }

        /// <summary>
        /// Evaluates the currently buffered strokes on <see cref="strokeRecorder"/> and drives the state machine.
        /// </summary>
        public RitualEvaluationResult EvaluateCurrentSession()
        {
            if (strokeRecorder == null || strokeRecorder.ActiveStrokeCount == 0)
            {
                var emptyFail = new RitualEvaluationResult { isValidRitual = false };
                FinishEvaluation(emptyFail);
                return emptyFail;
            }

            RitualEvaluationResult result = EvaluateStrokes(
                strokeRecorder.ActiveSessionStrokes,
                strokeRecorder.TotalSessionWorldLength);

            FinishEvaluation(result);
            return result;
        }

        /// <summary>
        /// Pure evaluation routine shared by single-player and Phase 5 server authority.
        /// </summary>
        public RitualEvaluationResult EvaluateStrokes(IReadOnlyList<Vector2[]> strokes, float totalWorldLength)
        {
            RitualGeometricFeatures features = ExtractGeometricFeatures(strokes, totalWorldLength);

            if (IsTutorialActive)
            {
                return EvaluateTutorialTemplates(strokes, features);
            }

            return EvaluateFreeDiscovery(features);
        }

        private void HandleStateChanged(RitualStateTransition transition)
        {
            if (transition.currentState == RitualState.Evaluating)
            {
                EvaluateCurrentSession();
            }
            else if (transition.currentState == RitualState.CardRevealed)
            {
                _successfulSummonsObserved++;
            }
        }

        private void FinishEvaluation(RitualEvaluationResult result)
        {
            OnRitualEvaluated?.Invoke(result);
            evaluationChannel?.RaiseEvent(result);

            if (stateMachine == null || stateMachine.CurrentState != RitualState.Evaluating)
            {
                return;
            }

            if (result.isValidRitual)
            {
                stateMachine.BeginChanneling();
            }
            else
            {
                if (strokeRecorder != null)
                {
                    strokeRecorder.ClearAllStrokes();
                }

                tutorialFailedChannel?.RaiseEvent();
                stateMachine.ResetToIdle();
            }
        }

        private RitualEvaluationResult EvaluateTutorialTemplates(
            IReadOnlyList<Vector2[]> strokes,
            RitualGeometricFeatures features)
        {
            BuildMergedPoints(strokes, _mergedStrokeScratch);
            if (_mergedStrokeScratch.Count < 3)
            {
                return new RitualEvaluationResult
                {
                    isValidRitual = false,
                    mode = RitualEvaluationMode.TutorialTemplate,
                    features = features
                };
            }

            ResampleAndNormalize(_mergedStrokeScratch, _candidateResample);

            float bestScore = 0f;
            RitualTemplateSO bestTemplate = null;

            for (int i = 0; i < starterTemplates.Length; i++)
            {
                RitualTemplateSO candidate = starterTemplates[i];
                if (candidate == null)
                {
                    continue;
                }

                float score = ScoreAgainstTemplate(_candidateResample, candidate.GetOrBuildPoints());
                if (candidate == _preferredTutorialTemplate)
                {
                    score = Mathf.Clamp01(score + 0.04f);
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestTemplate = candidate;
                }
            }

            float threshold = bestTemplate != null ? bestTemplate.PassThreshold : fallbackTutorialPassScore;
            bool passed = bestTemplate != null && bestScore >= threshold;

            return new RitualEvaluationResult
            {
                isValidRitual = passed,
                mode = RitualEvaluationMode.TutorialTemplate,
                matchScore = bestScore,
                discoverySignatureHash = features.deterministicSeed,
                matchedTemplateId = bestTemplate != null ? bestTemplate.TemplateId : string.Empty,
                features = features
            };
        }

        private RitualEvaluationResult EvaluateFreeDiscovery(RitualGeometricFeatures features)
        {
            if (features.strokeCount == 0 || features.totalLength < minDiscoveryWorldLength)
            {
                return new RitualEvaluationResult
                {
                    isValidRitual = false,
                    mode = RitualEvaluationMode.FreeDiscovery,
                    features = features
                };
            }

            float bestProfileSimilarity = 0f;
            int bestProfileIndex = 0;

            for (int i = 0; i < HiddenProfiles.Length; i++)
            {
                float sim = ComputeHiddenProfileSimilarity(features, HiddenProfiles[i]);
                if (sim > bestProfileSimilarity)
                {
                    bestProfileSimilarity = sim;
                    bestProfileIndex = i;
                }
            }

            // Reward creative exploration: any substantive floor sigil resolves cleanly into a summonable quality score.
            float loopBonus = features.closedLoopCount > 0 ? 0.15f : 0f;
            float strokeVariety = Mathf.Clamp01(features.strokeCount / 4f) * 0.15f;
            features.qualityScore = Mathf.Clamp01(
                0.30f * features.symmetryScore +
                0.30f * features.angularComplexity +
                0.25f * bestProfileSimilarity +
                loopBonus +
                strokeVariety);

            return new RitualEvaluationResult
            {
                isValidRitual = true,
                mode = RitualEvaluationMode.FreeDiscovery,
                matchScore = bestProfileSimilarity,
                discoverySignatureHash = features.deterministicSeed ^ ((bestProfileIndex + 1) * 16777619),
                matchedTemplateId = string.Empty,
                features = features
            };
        }

        private float ScoreAgainstTemplate(Vector2[] candidate, Vector2[] templateRaw)
        {
            if (templateRaw == null || templateRaw.Length < 2)
            {
                return 0f;
            }

            ResampleAndNormalize(templateRaw, _templateResample);

            // $1 rotation-invariant Golden Section Search + $P symmetric point-cloud match.
            float d1 = GoldenSectionBestDistance(candidate, _templateResample);
            float dCloud = ComputePointCloudDistance(candidate, _templateResample);
            float blendedDist = Mathf.Min(d1, dCloud * 1.08f);

            const float halfDiagonal = 1.4142135f;
            return Mathf.Clamp01(1f - (blendedDist / halfDiagonal));
        }

        private float GoldenSectionBestDistance(Vector2[] points, Vector2[] template)
        {
            const float angleRange = 45f * Mathf.Deg2Rad;
            const float threshold = 2f * Mathf.Deg2Rad;

            float a = -angleRange;
            float b = angleRange;
            float x1 = (GoldenRatioPhi * a) + ((1f - GoldenRatioPhi) * b);
            float x2 = ((1f - GoldenRatioPhi) * a) + (GoldenRatioPhi * b);

            float f1 = DistanceAtAngle(points, template, x1);
            float f2 = DistanceAtAngle(points, template, x2);

            while (Mathf.Abs(b - a) > threshold)
            {
                if (f1 < f2)
                {
                    b = x2;
                    x2 = x1;
                    f2 = f1;
                    x1 = (GoldenRatioPhi * a) + ((1f - GoldenRatioPhi) * b);
                    f1 = DistanceAtAngle(points, template, x1);
                }
                else
                {
                    a = x1;
                    x1 = x2;
                    f1 = f2;
                    x2 = ((1f - GoldenRatioPhi) * a) + (GoldenRatioPhi * b);
                    f2 = DistanceAtAngle(points, template, x2);
                }
            }

            return Mathf.Min(f1, f2);
        }

        private float DistanceAtAngle(Vector2[] points, Vector2[] template, float radians)
        {
            float cos = Mathf.Cos(radians);
            float sin = Mathf.Sin(radians);

            float forwardSum = 0f;
            float reverseSum = 0f;

            for (int i = 0; i < ResamplePointCount; i++)
            {
                Vector2 p = points[i];
                var r = new Vector2((p.x * cos) - (p.y * sin), (p.x * sin) + (p.y * cos));
                _rotatedScratch[i] = r;

                forwardSum += Vector2.Distance(r, template[i]);
                reverseSum += Vector2.Distance(r, template[ResamplePointCount - 1 - i]);
            }

            return Mathf.Min(forwardSum, reverseSum) / ResamplePointCount;
        }

        private static float ComputePointCloudDistance(Vector2[] a, Vector2[] b)
        {
            float sum = 0f;
            for (int i = 0; i < ResamplePointCount; i++)
            {
                float bestDistSq = float.MaxValue;
                Vector2 p = a[i];
                for (int j = 0; j < ResamplePointCount; j++)
                {
                    float dSq = (p - b[j]).sqrMagnitude;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                    }
                }
                sum += Mathf.Sqrt(bestDistSq);
            }

            return sum / ResamplePointCount;
        }

        private static void BuildMergedPoints(IReadOnlyList<Vector2[]> strokes, List<Vector2> output)
        {
            output.Clear();
            if (strokes == null)
            {
                return;
            }

            for (int s = 0; s < strokes.Count; s++)
            {
                Vector2[] arr = strokes[s];
                if (arr == null)
                {
                    continue;
                }

                for (int p = 0; p < arr.Length; p++)
                {
                    output.Add(arr[p]);
                }
            }
        }

        private static void ResampleAndNormalize(IReadOnlyList<Vector2> source, Vector2[] dst)
        {
            if (source == null || source.Count == 0)
            {
                Array.Clear(dst, 0, dst.Length);
                return;
            }

            if (source.Count == 1)
            {
                for (int i = 0; i < ResamplePointCount; i++)
                {
                    dst[i] = Vector2.zero;
                }
                return;
            }

            float totalLen = 0f;
            for (int i = 1; i < source.Count; i++)
            {
                totalLen += Vector2.Distance(source[i - 1], source[i]);
            }

            float interval = totalLen / Mathf.Max(1, ResamplePointCount - 1);
            if (interval < 1e-5f)
            {
                for (int i = 0; i < ResamplePointCount; i++)
                {
                    dst[i] = Vector2.zero;
                }
                return;
            }

            dst[0] = source[0];
            int outIndex = 1;
            float accumulated = 0f;
            Vector2 prev = source[0];

            for (int i = 1; i < source.Count && outIndex < ResamplePointCount; i++)
            {
                Vector2 curr = source[i];
                float segLen = Vector2.Distance(prev, curr);

                while (accumulated + segLen >= interval && outIndex < ResamplePointCount)
                {
                    float t = (interval - accumulated) / Mathf.Max(1e-5f, segLen);
                    Vector2 interpolated = Vector2.Lerp(prev, curr, t);
                    dst[outIndex++] = interpolated;
                    prev = interpolated;
                    segLen = Vector2.Distance(prev, curr);
                    accumulated = 0f;
                }

                accumulated += segLen;
                prev = curr;
            }

            while (outIndex < ResamplePointCount)
            {
                dst[outIndex++] = source[source.Count - 1];
            }

            // Center and uniform-scale to [-1, 1] bounding square.
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 max = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < ResamplePointCount; i++)
            {
                if (dst[i].x < min.x) min.x = dst[i].x;
                if (dst[i].y < min.y) min.y = dst[i].y;
                if (dst[i].x > max.x) max.x = dst[i].x;
                if (dst[i].y > max.y) max.y = dst[i].y;
            }

            Vector2 center = (min + max) * 0.5f;
            float scale = 2f / Mathf.Max(0.001f, Mathf.Max(max.x - min.x, max.y - min.y));
            for (int i = 0; i < ResamplePointCount; i++)
            {
                dst[i] = (dst[i] - center) * scale;
            }
        }

        private RitualGeometricFeatures ExtractGeometricFeatures(IReadOnlyList<Vector2[]> strokes, float totalWorldLength)
        {
            if (strokes == null || strokes.Count == 0)
            {
                return default;
            }

            int closedLoops = 0;
            float totalAngles = 0f;
            int angleSamples = 0;

            Vector2 globalMin = new Vector2(float.MaxValue, float.MaxValue);
            Vector2 globalMax = new Vector2(float.MinValue, float.MinValue);

            for (int s = 0; s < strokes.Count; s++)
            {
                Vector2[] pts = strokes[s];
                if (pts == null || pts.Length < 2)
                {
                    continue;
                }

                if (Vector2.Distance(pts[0], pts[pts.Length - 1]) <= 0.38f)
                {
                    closedLoops++;
                }

                for (int i = 0; i < pts.Length; i++)
                {
                    Vector2 p = pts[i];
                    if (p.x < globalMin.x) globalMin.x = p.x;
                    if (p.y < globalMin.y) globalMin.y = p.y;
                    if (p.x > globalMax.x) globalMax.x = p.x;
                    if (p.y > globalMax.y) globalMax.y = p.y;

                    if (i >= 2)
                    {
                        Vector2 d0 = (pts[i - 1] - pts[i - 2]).normalized;
                        Vector2 d1 = (p - pts[i - 1]).normalized;
                        if (d0.sqrMagnitude > 0.5f && d1.sqrMagnitude > 0.5f)
                        {
                            float dot = Mathf.Clamp(Vector2.Dot(d0, d1), -1f, 1f);
                            totalAngles += Mathf.Acos(dot);
                            angleSamples++;
                        }
                    }
                }
            }

            float width = Mathf.Max(0.05f, globalMax.x - globalMin.x);
            float height = Mathf.Max(0.05f, globalMax.y - globalMin.y);
            float aspectRatio = Mathf.Min(width, height) / Mathf.Max(width, height);
            float angularComplexity = angleSamples > 0
                ? Mathf.Clamp01(totalAngles / (Mathf.PI * 3.5f))
                : 0.1f;

            BuildMergedPoints(strokes, _mergedStrokeScratch);
            ResampleAndNormalize(_mergedStrokeScratch, _candidateResample);
            float symmetry = EstimateBilateralSymmetry(_candidateResample);

            int seed = ComputeDeterministicHash(strokes.Count, closedLoops, symmetry, aspectRatio, angularComplexity);
            float initialQuality = Mathf.Clamp01(
                0.35f * symmetry +
                0.35f * angularComplexity +
                0.15f * aspectRatio +
                (closedLoops > 0 ? 0.15f : 0f));

            return new RitualGeometricFeatures
            {
                strokeCount = strokes.Count,
                totalLength = totalWorldLength,
                symmetryScore = symmetry,
                closedLoopCount = closedLoops,
                boundingBoxRatio = aspectRatio,
                angularComplexity = angularComplexity,
                deterministicSeed = seed,
                qualityScore = initialQuality
            };
        }

        private static float EstimateBilateralSymmetry(Vector2[] normalizedPoints)
        {
            float mirrorXError = 0f;
            float mirrorYError = 0f;

            for (int i = 0; i < ResamplePointCount; i++)
            {
                Vector2 mx = new Vector2(-normalizedPoints[i].x, normalizedPoints[i].y);
                Vector2 my = new Vector2(normalizedPoints[i].x, -normalizedPoints[i].y);

                float bestX = float.MaxValue;
                float bestY = float.MaxValue;

                for (int j = 0; j < ResamplePointCount; j++)
                {
                    float dx = (mx - normalizedPoints[j]).sqrMagnitude;
                    float dy = (my - normalizedPoints[j]).sqrMagnitude;
                    if (dx < bestX) bestX = dx;
                    if (dy < bestY) bestY = dy;
                }

                mirrorXError += Mathf.Sqrt(bestX);
                mirrorYError += Mathf.Sqrt(bestY);
            }

            float avgMinMirrorErr = Mathf.Min(mirrorXError, mirrorYError) / ResamplePointCount;
            return Mathf.Clamp01(1f - (avgMinMirrorErr * 1.15f));
        }

        private static float ComputeHiddenProfileSimilarity(RitualGeometricFeatures f, HiddenRuneProfile p)
        {
            float strokeFit = (f.strokeCount >= p.TargetStrokesMin && f.strokeCount <= p.TargetStrokesMax)
                ? 1f
                : Mathf.Max(0f, 1f - 0.25f * Mathf.Min(
                    Mathf.Abs(f.strokeCount - p.TargetStrokesMin),
                    Mathf.Abs(f.strokeCount - p.TargetStrokesMax)));

            float loopFit = (p.PrefersClosedLoop == (f.closedLoopCount > 0)) ? 1f : 0.45f;
            float symFit = 1f - Mathf.Abs(f.symmetryScore - p.TargetSymmetry);
            float ratioFit = 1f - Mathf.Abs(f.boundingBoxRatio - p.TargetAspectRatio);
            float angleFit = 1f - Mathf.Abs(f.angularComplexity - p.TargetComplexity);

            return Mathf.Clamp01((strokeFit + loopFit + symFit + ratioFit + angleFit) / 5f);
        }

        private static int ComputeDeterministicHash(
            int strokes,
            int closedLoops,
            float symmetry,
            float aspectRatio,
            float complexity)
        {
            unchecked
            {
                int hash = (int)2166136261;
                hash = (hash * 16777619) ^ strokes;
                hash = (hash * 16777619) ^ closedLoops;
                hash = (hash * 16777619) ^ Mathf.RoundToInt(symmetry * 10f);
                hash = (hash * 16777619) ^ Mathf.RoundToInt(aspectRatio * 10f);
                hash = (hash * 16777619) ^ Mathf.RoundToInt(complexity * 10f);
                return hash;
            }
        }
    }
}
