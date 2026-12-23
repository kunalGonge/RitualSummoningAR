using System;
using System.Collections.Generic;
using UnityEngine;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;

namespace RitualSummoning.Ritual
{
    /// <summary>
    /// Captures smooth floor-plane brush strokes using an object-pooled set of <see cref="LineRenderer"/>s,
    /// outputs normalized <c>List&lt;Vector2&gt;</c> points via <see cref="OnStrokeCompleted"/>, and maintains
    /// the current drawing session without per-frame heap allocations.
    /// </summary>
    public sealed class StrokeRecorder : MonoBehaviour
    {
        private static readonly int BaseColorShaderId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorShaderId = Shader.PropertyToID("_Color");
        private static readonly int GlowColorShaderId = Shader.PropertyToID("_GlowColor");
        private static readonly int EmissionColorShaderId = Shader.PropertyToID("_EmissionColor");
        private static readonly int GlowIntensityShaderId = Shader.PropertyToID("_GlowIntensity");

        [Header("Scene & Event Wiring")]
        [SerializeField] private Transform ritualPlaneTransform = null;
        [SerializeField] private StrokeCompletedEventChannelSO strokeCompletedChannel = null;
        [SerializeField] private VoidEventChannelSO clearFloorChannel = null;

        [Header("Pool & Geometry")]
        [SerializeField, Min(1)] private int initialPoolSize = 12;
        [SerializeField, Min(4)] private int maxPoolSize = 24;
        [SerializeField, Range(32, 512)] private int maxPointsPerStroke = 256;
        [SerializeField, Range(0f, 0.02f)] private float floorSurfaceOffsetMeters = 0.003f;
        [SerializeField, Range(0.01f, 0.25f)] private float minStrokeWorldLength = 0.05f;
        [SerializeField, Range(0.02f, 0.25f)] private float loopClosureThresholdMeters = 0.11f;

        [Header("Fallback Rendering")]
        [SerializeField] private Material fallbackStrokeMaterial = null;
        [SerializeField, Range(1, 4)] private int catmullRomSubdivisions = 2;

        /// <summary>Fired whenever a valid stroke completes, providing reused normalized [-1, 1] 2D coordinates.</summary>
        public event Action<List<Vector2>> OnStrokeCompleted;

        /// <summary>Fired alongside <see cref="OnStrokeCompleted"/> with brush/length metadata.</summary>
        public event Action<StrokeCompletedData> OnStrokeCompletedDetailed;

        private readonly List<LineRenderer> _pooledLines = new List<LineRenderer>(24);
        private readonly List<LineRenderer> _activeLines = new List<LineRenderer>(16);
        private readonly List<Vector3> _rawWorldPoints = new List<Vector3>(256);
        private readonly List<Vector3> _smoothedWorldPoints = new List<Vector3>(512);
        private readonly List<Vector2> _normalizedOutputBuffer = new List<Vector2>(256);
        private readonly List<Vector2[]> _sessionStrokes = new List<Vector2[]>(16);

        private MaterialPropertyBlock _propertyBlock;
        private Material _defaultFallbackMaterial;
        private LineRenderer _currentLine;
        private IBrushStyle _activeBrushStyle;
        private Vector3 _lastRawPoint;
        private float _currentStrokeWorldLength;
        private bool _isRecordingStroke;
        private bool _isInitialized;

        public bool IsRecordingStroke => _isRecordingStroke;
        public int ActiveStrokeCount => _sessionStrokes.Count;
        public float TotalSessionWorldLength { get; private set; }
        public IReadOnlyList<Vector2[]> ActiveSessionStrokes => _sessionStrokes;

        private Transform PlaneReference => ritualPlaneTransform != null ? ritualPlaneTransform : transform;

        private void Awake()
        {
            EnsureInitialized();
        }

        private void EnsureInitialized()
        {
            if (_isInitialized)
            {
                return;
            }

            _isInitialized = true;
            _propertyBlock = new MaterialPropertyBlock();
            maxPoolSize = Mathf.Max(initialPoolSize, maxPoolSize);
            PrewarmPool();
        }

        private void OnEnable()
        {
            if (clearFloorChannel != null)
            {
                clearFloorChannel.OnEventRaised += ClearAllStrokes;
            }
        }

        private void OnDisable()
        {
            if (clearFloorChannel != null)
            {
                clearFloorChannel.OnEventRaised -= ClearAllStrokes;
            }
        }

        private void OnDestroy()
        {
            if (_defaultFallbackMaterial != null)
            {
                Destroy(_defaultFallbackMaterial);
                _defaultFallbackMaterial = null;
            }
        }

        /// <summary>
        /// Assigns the floor plane transform used to project 3D points into local 2D rune space.
        /// </summary>
        public void SetRitualPlane(Transform planeTransform)
        {
            ritualPlaneTransform = planeTransform;
        }

        /// <summary>
        /// Starts a new stroke on the floor plane using <paramref name="brushStyle"/> and returns <c>true</c> if acquired.
        /// </summary>
        public bool BeginStroke(IBrushStyle brushStyle, Vector3 startWorldPoint)
        {
            EnsureInitialized();
            if (_isRecordingStroke || brushStyle == null)
            {
                return false;
            }

            LineRenderer line = AcquireLineRenderer();
            if (line == null)
            {
                return false;
            }

            _activeBrushStyle = brushStyle;
            _currentLine = line;
            _isRecordingStroke = true;
            _currentStrokeWorldLength = 0f;

            _rawWorldPoints.Clear();
            _smoothedWorldPoints.Clear();

            ConfigureLineRenderer(_currentLine, brushStyle);

            Vector3 elevated = ElevatePoint(startWorldPoint);
            _rawWorldPoints.Add(elevated);
            _smoothedWorldPoints.Add(elevated);
            _lastRawPoint = elevated;

            _currentLine.positionCount = 1;
            _currentLine.SetPosition(0, elevated);
            _currentLine.gameObject.SetActive(true);
            return true;
        }

        /// <summary>
        /// Appends a smoothed floor-plane sample during active stroke capture. Zero heap allocations per call.
        /// </summary>
        public bool AppendPoint(Vector3 worldPoint)
        {
            if (!_isRecordingStroke || _currentLine == null || _activeBrushStyle == null)
            {
                return false;
            }

            if (_rawWorldPoints.Count >= maxPointsPerStroke)
            {
                return false;
            }

            Vector3 elevated = ElevatePoint(worldPoint);
            float minDist = Mathf.Max(0.002f, _activeBrushStyle.MinVertexDistance);
            float distSqr = (elevated - _lastRawPoint).sqrMagnitude;
            if (distSqr < (minDist * minDist))
            {
                return false;
            }

            _currentStrokeWorldLength += Mathf.Sqrt(distSqr);
            _lastRawPoint = elevated;
            _rawWorldPoints.Add(elevated);

            AppendCatmullRomSegment();
            SyncLineRendererTrailingPositions();
            return true;
        }

        /// <summary>
        /// Finalizes the active stroke, normalizes points into local 2D plane space, and fires <see cref="OnStrokeCompleted"/>.
        /// Tiny accidental taps below <see cref="minStrokeWorldLength"/> are discarded back into the pool.
        /// </summary>
        public bool EndStroke()
        {
            if (!_isRecordingStroke || _currentLine == null)
            {
                return false;
            }

            _isRecordingStroke = false;

            if (_rawWorldPoints.Count < 3 || _currentStrokeWorldLength < minStrokeWorldLength)
            {
                ReturnLineRenderer(_currentLine);
                _currentLine = null;
                return false;
            }

            bool isClosedLoop = Vector3.Distance(_rawWorldPoints[0], _rawWorldPoints[_rawWorldPoints.Count - 1]) <=
                                loopClosureThresholdMeters;

            BuildNormalized2DPoints(_rawWorldPoints, _normalizedOutputBuffer);

            var strokeCopy = new Vector2[_normalizedOutputBuffer.Count];
            for (int i = 0; i < _normalizedOutputBuffer.Count; i++)
            {
                strokeCopy[i] = _normalizedOutputBuffer[i];
            }

            _sessionStrokes.Add(strokeCopy);
            TotalSessionWorldLength += _currentStrokeWorldLength;
            _activeLines.Add(_currentLine);
            _currentLine = null;

            OnStrokeCompleted?.Invoke(_normalizedOutputBuffer);

            var payload = new StrokeCompletedData
            {
                brushId = _activeBrushStyle != null ? _activeBrushStyle.BrushId : string.Empty,
                normalizedPoints = strokeCopy,
                worldLength = _currentStrokeWorldLength,
                isClosedLoop = isClosedLoop,
                completedAtTime = Time.unscaledTime
            };

            OnStrokeCompletedDetailed?.Invoke(payload);
            strokeCompletedChannel?.RaiseEvent(payload);
            return true;
        }

        /// <summary>
        /// Cancels an in-progress stroke without recording it to the session.
        /// </summary>
        public void CancelCurrentStroke()
        {
            if (!_isRecordingStroke)
            {
                return;
            }

            _isRecordingStroke = false;
            if (_currentLine != null)
            {
                ReturnLineRenderer(_currentLine);
                _currentLine = null;
            }
        }

        /// <summary>
        /// Returns all active floor stroke renderers back to the object pool and resets session counters.
        /// </summary>
        public void ClearAllStrokes()
        {
            CancelCurrentStroke();

            for (int i = _activeLines.Count - 1; i >= 0; i--)
            {
                ReturnLineRenderer(_activeLines[i]);
            }

            _activeLines.Clear();
            _sessionStrokes.Clear();
            TotalSessionWorldLength = 0f;
        }

        /// <summary>
        /// Replays normalized [-1, 1] 2D stroke coordinates onto the local floor circle (ready for Phase 5 remote player sync).
        /// </summary>
        public bool ReplayNormalizedStroke(Vector2[] normalizedPoints, IBrushStyle brushStyle, float floorRadiusMeters)
        {
            EnsureInitialized();
            if (normalizedPoints == null || normalizedPoints.Length < 2 || brushStyle == null)
            {
                return false;
            }

            LineRenderer line = AcquireLineRenderer();
            if (line == null)
            {
                return false;
            }

            ConfigureLineRenderer(line, brushStyle);
            Transform plane = PlaneReference;
            int count = normalizedPoints.Length;
            line.positionCount = count;

            for (int i = 0; i < count; i++)
            {
                Vector2 p = normalizedPoints[i] * floorRadiusMeters;
                Vector3 localPos = new Vector3(p.x, floorSurfaceOffsetMeters, p.y);
                line.SetPosition(i, plane.TransformPoint(localPos));
            }

            line.gameObject.SetActive(true);
            _activeLines.Add(line);
            return true;
        }

        /// <summary>
        /// Copies all normalized strokes captured during the current ritual into <paramref name="destination"/>.
        /// </summary>
        public void CopySessionStrokesTo(List<Vector2[]> destination)
        {
            if (destination == null)
            {
                return;
            }

            destination.Clear();
            for (int i = 0; i < _sessionStrokes.Count; i++)
            {
                destination.Add(_sessionStrokes[i]);
            }
        }

        private void PrewarmPool()
        {
            for (int i = 0; i < initialPoolSize; i++)
            {
                LineRenderer lr = CreatePooledLineRenderer(i);
                lr.gameObject.SetActive(false);
                _pooledLines.Add(lr);
            }
        }

        private LineRenderer AcquireLineRenderer()
        {
            if (_pooledLines.Count > 0)
            {
                int lastIndex = _pooledLines.Count - 1;
                LineRenderer recycled = _pooledLines[lastIndex];
                _pooledLines.RemoveAt(lastIndex);
                return recycled;
            }

            int totalAllocated = _activeLines.Count + (_currentLine != null ? 1 : 0);
            if (totalAllocated >= maxPoolSize)
            {
                return null;
            }

            return CreatePooledLineRenderer(totalAllocated);
        }

        private void ReturnLineRenderer(LineRenderer line)
        {
            if (line == null)
            {
                return;
            }

            line.positionCount = 0;
            line.gameObject.SetActive(false);
            _pooledLines.Add(line);
        }

        private LineRenderer CreatePooledLineRenderer(int index)
        {
            var go = new GameObject($"PooledRitualStroke_{index}");
            go.transform.SetParent(transform, false);
            // Align TransformZ so line geometry lies flat against the Floor Ritual Plane normal.
            Transform plane = PlaneReference;
            go.transform.rotation = Quaternion.LookRotation(-plane.up, plane.forward);

            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.loop = false;
            lr.numCapVertices = 4;
            lr.numCornerVertices = 4;
            lr.textureMode = LineTextureMode.Tile;
            lr.alignment = LineAlignment.TransformZ;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = 0;
            return lr;
        }

        private void ConfigureLineRenderer(LineRenderer line, IBrushStyle brush)
        {
            Transform plane = PlaneReference;
            line.transform.rotation = Quaternion.LookRotation(-plane.up, plane.forward);

            Material mat = brush.Material != null ? brush.Material : GetOrCreateFallbackMaterial();
            if (mat != null)
            {
                line.sharedMaterial = mat;
            }

            float width = Mathf.Max(0.002f, brush.Width);
            line.startWidth = width;
            line.endWidth = width;

            Color glow = brush.GlowColor;
            Color hdrGlow = glow * brush.GlowIntensity;
            line.startColor = glow;
            line.endColor = glow;

            _propertyBlock.Clear();
            _propertyBlock.SetColor(BaseColorShaderId, glow);
            _propertyBlock.SetColor(ColorShaderId, glow);
            _propertyBlock.SetColor(GlowColorShaderId, hdrGlow);
            _propertyBlock.SetColor(EmissionColorShaderId, hdrGlow);
            _propertyBlock.SetFloat(GlowIntensityShaderId, brush.GlowIntensity);
            line.SetPropertyBlock(_propertyBlock);
        }

        private Material GetOrCreateFallbackMaterial()
        {
            if (fallbackStrokeMaterial != null)
            {
                return fallbackStrokeMaterial;
            }

            if (_defaultFallbackMaterial == null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader == null)
                {
                    shader = Shader.Find("Sprites/Default");
                }

                if (shader != null)
                {
                    _defaultFallbackMaterial = new Material(shader);
                }
            }

            return _defaultFallbackMaterial;
        }

        private Vector3 ElevatePoint(Vector3 worldPoint)
        {
            Transform plane = PlaneReference;
            Vector3 local = plane.InverseTransformPoint(worldPoint);
            local.y = floorSurfaceOffsetMeters;
            return plane.TransformPoint(local);
        }

        private void AppendCatmullRomSegment()
        {
            int count = _rawWorldPoints.Count;
            if (count < 2)
            {
                return;
            }

            if (catmullRomSubdivisions <= 1 || count < 3)
            {
                _smoothedWorldPoints.Add(_rawWorldPoints[count - 1]);
                return;
            }

            Vector3 p0 = _rawWorldPoints[Mathf.Max(0, count - 4)];
            Vector3 p1 = _rawWorldPoints[Mathf.Max(0, count - 3)];
            Vector3 p2 = _rawWorldPoints[count - 2];
            Vector3 p3 = _rawWorldPoints[count - 1];

            // Refine the trailing finished segment [p1 -> p2] and end at raw p3 for low VR latency.
            for (int step = 1; step <= catmullRomSubdivisions; step++)
            {
                float t = (float)step / catmullRomSubdivisions;
                _smoothedWorldPoints.Add(EvaluateCatmullRom(p0, p1, p2, p3, t));
            }

            _smoothedWorldPoints.Add(p3);
        }

        private void SyncLineRendererTrailingPositions()
        {
            int targetCount = _smoothedWorldPoints.Count;
            int prevCount = _currentLine.positionCount;
            _currentLine.positionCount = targetCount;

            int dirtyStart = Mathf.Max(0, prevCount - 1);
            for (int i = dirtyStart; i < targetCount; i++)
            {
                _currentLine.SetPosition(i, _smoothedWorldPoints[i]);
            }
        }

        private static Vector3 EvaluateCatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t2 = t * t;
            float t3 = t2 * t;
            return 0.5f * (
                (2f * p1) +
                (-p0 + p2) * t +
                (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
                (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
        }

        private void BuildNormalized2DPoints(List<Vector3> worldPoints, List<Vector2> outNormalized)
        {
            outNormalized.Clear();
            Transform plane = PlaneReference;

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minZ = float.MaxValue;
            float maxZ = float.MinValue;

            for (int i = 0; i < worldPoints.Count; i++)
            {
                Vector3 local = plane.InverseTransformPoint(worldPoints[i]);
                var p2 = new Vector2(local.x, local.z);
                outNormalized.Add(p2);

                if (p2.x < minX) minX = p2.x;
                if (p2.x > maxX) maxX = p2.x;
                if (p2.y < minZ) minZ = p2.y;
                if (p2.y > maxZ) maxZ = p2.y;
            }

            Vector2 center = new Vector2((minX + maxX) * 0.5f, (minZ + maxZ) * 0.5f);
            float halfExtent = Mathf.Max(0.05f, Mathf.Max(maxX - minX, maxZ - minZ) * 0.5f);
            float invScale = 1f / halfExtent;

            for (int i = 0; i < outNormalized.Count; i++)
            {
                outNormalized[i] = (outNormalized[i] - center) * invScale;
            }
        }
    }
}
