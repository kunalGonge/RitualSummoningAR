using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using RitualSummoning.Core;
using RitualSummoning.Core.Events;
using RitualSummoning.Ritual;

namespace RitualSummoning.VR
{
    /// <summary>
    /// Controls how the brush traces onto the Floor Ritual Plane.
    /// </summary>
    public enum BrushTraceMode : byte
    {
        HybridTipOrRay = 0,
        PhysicalTipOnly = 1,
        RaycastOnly = 2
    }

    /// <summary>
    /// Dominant-hand VR Ritual Brush controller. Projects tip or ray hits onto the Floor Ritual Plane,
    /// applies exponential moving average smoothing to remove VR hand jitter, and drives <see cref="StrokeRecorder"/>.
    /// </summary>
    public sealed class RitualBrush : MonoBehaviour
    {
        [Header("Core Dependencies")]
        [SerializeField] private RitualStateMachine stateMachine = null;
        [SerializeField] private StrokeRecorder strokeRecorder = null;
        [SerializeField] private BrushStyleSO defaultBrushStyle = null;
        [SerializeField] private VoidEventChannelSO ritualSubmittedChannel = null;

        [Header("Floor Plane & Tip References")]
        [SerializeField] private Transform brushTip = null;
        [SerializeField] private Transform ritualPlaneTransform = null;
        [SerializeField] private Transform floorAimReticle = null;
        [SerializeField] private LineRenderer aimLaserLine = null;
        [SerializeField] private BrushTraceMode traceMode = BrushTraceMode.HybridTipOrRay;

        [Header("Dual Hand & Controller Tracking")]
        [SerializeField] private RitualHandTracker dominantHandTracker = null;
        [SerializeField] private RitualHandTracker offHandTracker = null;

        [Header("Tracing Bounds")]
        [SerializeField, Min(0.1f)] private float ritualCircleRadius = 1.25f;
        [SerializeField, Min(0.01f)] private float physicalTipDistance = 0.08f;
        [SerializeField, Min(0.5f)] private float maxRayDistance = 5.0f;
        [SerializeField] private LayerMask floorCollisionMask = 0;
        [SerializeField] private bool allowDrawingDismissCardReveal = true;

        [Header("VR Input Actions (Dominant Hand)")]
        [SerializeField] private XRNode dominantHandNode = XRNode.RightHand;
        [SerializeField] private InputActionProperty drawInputAction = default;
        [SerializeField] private InputActionProperty submitRitualInputAction = default;
        [SerializeField] private InputActionProperty clearInputAction = default;
        [SerializeField, Range(0.05f, 0.9f)] private float drawPressThreshold = 0.25f;

        [Header("Feedback")]
        [SerializeField, Range(0f, 0.5f)] private float strokeTickHapticAmplitude = 0.08f;
        [SerializeField, Range(0.01f, 0.1f)] private float strokeTickHapticDuration = 0.02f;

        /// <summary>Invoked when the player completes a drawing session and requests evaluation.</summary>
        public event Action OnRitualSubmitted;

        private readonly RaycastHit[] _raycastScratch = new RaycastHit[8];

        private IBrushStyle _activeBrushStyle;
        private RuntimeFallbackBrush _runtimeFallbackBrush;
        private Material _runtimeFallbackMaterial;
        private InputAction _fallbackDrawAction;
        private InputAction _fallbackSubmitAction;
        private InputAction _fallbackClearAction;

        private Vector3 _smoothedFloorPoint;
        private bool _hasSmoothedSample;
        private bool _isTriggerHeld;
        private bool _wasDrawPressed;
        private bool _consumedPressOnButton;
        private RitualActionButton _hoveredButton;

        public IBrushStyle ActiveBrushStyle => _activeBrushStyle;
        public Vector3 CurrentFloorHitPoint => _smoothedFloorPoint;
        public bool HasValidFloorTarget { get; private set; }

        private Transform TipTransform => brushTip != null ? brushTip : transform;
        private Transform PlaneTransform => ritualPlaneTransform != null ? ritualPlaneTransform : null;

        private void Awake()
        {
            if (defaultBrushStyle != null)
            {
                _activeBrushStyle = defaultBrushStyle;
            }
            else
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
                if (shader == null)
                {
                    shader = Shader.Find("Sprites/Default");
                }

                _runtimeFallbackMaterial = new Material(shader);
                _runtimeFallbackBrush = new RuntimeFallbackBrush(_runtimeFallbackMaterial);
                _activeBrushStyle = _runtimeFallbackBrush;
            }

            if (strokeRecorder != null && ritualPlaneTransform != null)
            {
                strokeRecorder.SetRitualPlane(ritualPlaneTransform);
            }

            ConfigureFallbackActions();
        }

        private void OnEnable()
        {
            EnableInputActions(true);
        }

        private void OnDisable()
        {
            if (strokeRecorder != null && strokeRecorder.IsRecordingStroke)
            {
                strokeRecorder.EndStroke();
            }

            _isTriggerHeld = false;
            _hasSmoothedSample = false;
            EnableInputActions(false);
        }

        private void OnDestroy()
        {
            _fallbackDrawAction?.Dispose();
            _fallbackSubmitAction?.Dispose();
            _fallbackClearAction?.Dispose();

            if (_runtimeFallbackMaterial != null)
            {
                Destroy(_runtimeFallbackMaterial);
                _runtimeFallbackMaterial = null;
            }
        }

        /// <summary>
        /// Swaps the active <see cref="IBrushStyle"/> at runtime (e.g. unlockable/subscription brushes in Phase 2+).
        /// </summary>
        public void SetBrushStyle(IBrushStyle newStyle)
        {
            if (newStyle == null)
            {
                return;
            }

            _activeBrushStyle = newStyle;
        }

        /// <summary>
        /// Explicitly submits the drawn floor strokes for Phase 3 evaluation.
        /// </summary>
        public bool TrySubmitRitual()
        {
            if (stateMachine == null || strokeRecorder == null)
            {
                return false;
            }

            if (strokeRecorder.IsRecordingStroke)
            {
                strokeRecorder.EndStroke();
            }

            if (strokeRecorder.ActiveStrokeCount <= 0)
            {
                return false;
            }

            if (stateMachine.CurrentState != RitualState.Drawing)
            {
                return false;
            }

            if (!stateMachine.BeginEvaluation())
            {
                return false;
            }

            OnRitualSubmitted?.Invoke();
            ritualSubmittedChannel?.RaiseEvent();
            return true;
        }

        /// <summary>
        /// Clears all active floor strokes and returns the state machine cleanly to <see cref="RitualState.Idle"/>.
        /// </summary>
        public void ClearDrawing()
        {
            if (strokeRecorder != null)
            {
                strokeRecorder.ClearAllStrokes();
            }

            _isTriggerHeld = false;
            if (stateMachine != null && stateMachine.CurrentState != RitualState.Idle)
            {
                stateMachine.ResetToIdle();
            }
        }

        private void Update()
        {
            if (stateMachine == null || strokeRecorder == null || PlaneTransform == null)
            {
                return;
            }

            bool pressedNow = IsDrawPressed();
            bool justPressed = pressedNow && !_wasDrawPressed;
            if (!pressedNow)
            {
                _consumedPressOnButton = false;
            }

            Ray aimRay = ResolveAimRay();
            RitualActionButton hitButton = TryRaycastActionButton(aimRay, out Vector3 buttonHitPoint);
            UpdateButtonHover(hitButton);

            if (hitButton != null)
            {
                UpdateReticle(false);
                UpdateAimLaser(true, aimRay.origin, buttonHitPoint, pressedNow);

                if (strokeRecorder.IsRecordingStroke)
                {
                    _isTriggerHeld = false;
                    strokeRecorder.EndStroke();
                }

                if (justPressed)
                {
                    _consumedPressOnButton = true;
                    hitButton.Activate();
                    SendControllerHaptic(strokeTickHapticAmplitude * 1.5f, strokeTickHapticDuration);
                }

                _wasDrawPressed = pressedNow;
                ProcessUtilityButtons();
                return;
            }

            RitualState currentState = stateMachine.CurrentState;
            bool canInteract = currentState == RitualState.Idle ||
                               currentState == RitualState.Drawing ||
                               (allowDrawingDismissCardReveal && currentState == RitualState.CardRevealed);

            if (!canInteract)
            {
                UpdateReticle(false);
                UpdateAimLaser(false, Vector3.zero, Vector3.zero, false);
                if (strokeRecorder.IsRecordingStroke)
                {
                    strokeRecorder.EndStroke();
                }

                _isTriggerHeld = false;
                _wasDrawPressed = pressedNow;
                return;
            }

            bool hitValid = TryTraceFloorPoint(aimRay, out Vector3 rawHitPoint);
            HasValidFloorTarget = hitValid;

            if (hitValid)
            {
                ApplyExponentialSmoothing(rawHitPoint);
            }
            else
            {
                _hasSmoothedSample = false;
            }

            UpdateReticle(hitValid);
            UpdateAimLaser(hitValid, aimRay.origin, _smoothedFloorPoint, pressedNow);
            ProcessDrawingInput(hitValid, pressedNow && !_consumedPressOnButton);
            ProcessUtilityButtons();
            _wasDrawPressed = pressedNow;
        }

        private Ray ResolveAimRay()
        {
            if (dominantHandTracker != null && dominantHandTracker.HasAimRay)
            {
                return new Ray(dominantHandTracker.AimRayOriginWorld, dominantHandTracker.AimRayDirectionWorld);
            }

            Transform tip = TipTransform;
            return new Ray(tip.position, tip.forward);
        }

        private RitualActionButton TryRaycastActionButton(Ray aimRay, out Vector3 hitPoint)
        {
            int hits = Physics.RaycastNonAlloc(aimRay, _raycastScratch, maxRayDistance, ~0, QueryTriggerInteraction.Collide);
            RitualActionButton closestBtn = null;
            float closestDist = float.MaxValue;
            hitPoint = default;

            for (int i = 0; i < hits; i++)
            {
                if (_raycastScratch[i].collider == null)
                {
                    continue;
                }

                var btn = _raycastScratch[i].collider.GetComponentInParent<RitualActionButton>();
                if (btn != null && btn.isActiveAndEnabled && _raycastScratch[i].distance < closestDist)
                {
                    closestDist = _raycastScratch[i].distance;
                    closestBtn = btn;
                    hitPoint = _raycastScratch[i].point;
                }
            }

            return closestBtn;
        }

        private void UpdateButtonHover(RitualActionButton newHovered)
        {
            if (_hoveredButton != null && _hoveredButton != newHovered)
            {
                _hoveredButton.SetHovered(false);
            }

            _hoveredButton = newHovered;
            if (_hoveredButton != null)
            {
                _hoveredButton.SetHovered(true);
            }
        }

        private bool TryTraceFloorPoint(Ray ray, out Vector3 hitPoint)
        {
            Transform planeXform = PlaneTransform;
            var floorPlane = new Plane(planeXform.up, planeXform.position);
            Transform tip = TipTransform;

            if (traceMode == BrushTraceMode.HybridTipOrRay || traceMode == BrushTraceMode.PhysicalTipOnly)
            {
                float signedDist = floorPlane.GetDistanceToPoint(tip.position);
                if (Mathf.Abs(signedDist) <= physicalTipDistance)
                {
                    Vector3 projected = floorPlane.ClosestPointOnPlane(tip.position);
                    if (IsInsideRitualCircle(projected, planeXform.position))
                    {
                        hitPoint = projected;
                        return true;
                    }
                }

                if (traceMode == BrushTraceMode.PhysicalTipOnly)
                {
                    hitPoint = default;
                    return false;
                }
            }

            if (floorCollisionMask.value != 0)
            {
                int hitCount = Physics.RaycastNonAlloc(ray, _raycastScratch, maxRayDistance, floorCollisionMask, QueryTriggerInteraction.Ignore);
                if (hitCount > 0 && IsInsideRitualCircle(_raycastScratch[0].point, planeXform.position))
                {
                    hitPoint = _raycastScratch[0].point;
                    return true;
                }
            }

            if (floorPlane.Raycast(ray, out float enterDist) && enterDist >= 0f && enterDist <= maxRayDistance)
            {
                Vector3 candidate = ray.GetPoint(enterDist);
                if (IsInsideRitualCircle(candidate, planeXform.position))
                {
                    hitPoint = candidate;
                    return true;
                }
            }

            hitPoint = default;
            return false;
        }

        private bool IsInsideRitualCircle(Vector3 worldPoint, Vector3 centerPoint)
        {
            Vector3 delta = worldPoint - centerPoint;
            delta.y = 0f;
            return delta.sqrMagnitude <= (ritualCircleRadius * ritualCircleRadius);
        }

        private void ApplyExponentialSmoothing(Vector3 rawWorldPoint)
        {
            if (!_hasSmoothedSample)
            {
                _smoothedFloorPoint = rawWorldPoint;
                _hasSmoothedSample = true;
                return;
            }

            float baseAlpha = _activeBrushStyle != null ? Mathf.Clamp(_activeBrushStyle.SmoothingFactor, 0.05f, 1f) : 0.35f;
            // Frame-rate normalize alpha from a 60 Hz baseline so 72/90 Hz PICO XR headsets feel consistent.
            float normalizedAlpha = 1f - Mathf.Pow(1f - baseAlpha, Mathf.Max(0.001f, Time.deltaTime * 60f));
            _smoothedFloorPoint = Vector3.Lerp(_smoothedFloorPoint, rawWorldPoint, normalizedAlpha);
        }

        private void ProcessDrawingInput(bool hasValidFloorTarget, bool pressed)
        {
            if (pressed && !_isTriggerHeld && hasValidFloorTarget)
            {
                if (stateMachine.CurrentState == RitualState.CardRevealed && allowDrawingDismissCardReveal)
                {
                    strokeRecorder.ClearAllStrokes();
                    stateMachine.ResetToIdle();
                }

                if (stateMachine.CurrentState == RitualState.Idle)
                {
                    stateMachine.BeginDrawing();
                }

                if (stateMachine.CurrentState == RitualState.Drawing)
                {
                    _isTriggerHeld = strokeRecorder.BeginStroke(_activeBrushStyle, _smoothedFloorPoint);
                    if (_isTriggerHeld)
                    {
                        SendControllerHaptic(strokeTickHapticAmplitude * 1.4f, strokeTickHapticDuration);
                    }
                }
                return;
            }

            if (pressed && _isTriggerHeld)
            {
                if (hasValidFloorTarget && strokeRecorder.AppendPoint(_smoothedFloorPoint))
                {
                    SendControllerHaptic(strokeTickHapticAmplitude, strokeTickHapticDuration);
                }
                return;
            }

            if (!pressed && _isTriggerHeld)
            {
                _isTriggerHeld = false;
                strokeRecorder.EndStroke();
            }
        }

        private void ProcessUtilityButtons()
        {
            if (WasActionTriggeredThisFrame(clearInputAction, _fallbackClearAction))
            {
                ClearDrawing();
                return;
            }

            if (WasActionTriggeredThisFrame(submitRitualInputAction, _fallbackSubmitAction))
            {
                TrySubmitRitual();
            }
        }

        private void UpdateReticle(bool visible)
        {
            if (floorAimReticle == null)
            {
                return;
            }

            if (floorAimReticle.gameObject.activeSelf != visible)
            {
                floorAimReticle.gameObject.SetActive(visible);
            }

            if (visible)
            {
                floorAimReticle.SetPositionAndRotation(_smoothedFloorPoint + (PlaneTransform.up * 0.004f), PlaneTransform.rotation);
            }
        }

        private void UpdateAimLaser(bool visible, Vector3 startPos, Vector3 endPos, bool activePress)
        {
            if (aimLaserLine == null)
            {
                return;
            }

            if (aimLaserLine.enabled != visible)
            {
                aimLaserLine.enabled = visible;
            }

            if (visible)
            {
                aimLaserLine.positionCount = 2;
                aimLaserLine.SetPosition(0, startPos);
                aimLaserLine.SetPosition(1, endPos);
                Color rayCol = activePress ? new Color(1f, 0.86f, 0.30f, 0.9f) : new Color(0.32f, 0.88f, 1.0f, 0.65f);
                aimLaserLine.startColor = rayCol;
                aimLaserLine.endColor = new Color(rayCol.r, rayCol.g, rayCol.b, 0.15f);
            }
        }

        private bool IsDrawPressed()
        {
            if (dominantHandTracker != null && dominantHandTracker.IsPinching)
            {
                return true;
            }

            if ((dominantHandTracker == null || !dominantHandTracker.IsTracked) &&
                offHandTracker != null && offHandTracker.IsPinching)
            {
                return true;
            }

            InputAction action = ResolveAction(drawInputAction, _fallbackDrawAction);
            if (action == null)
            {
                return false;
            }

            return action.ReadValue<float>() >= drawPressThreshold || action.IsPressed();
        }

        private static bool WasActionTriggeredThisFrame(InputActionProperty property, InputAction fallback)
        {
            InputAction action = ResolveAction(property, fallback);
            return action != null && action.WasPressedThisFrame();
        }

        private static InputAction ResolveAction(InputActionProperty property, InputAction fallback)
        {
            if (property.action != null && property.action.bindings.Count > 0)
            {
                return property.action;
            }

            return fallback;
        }

        private void ConfigureFallbackActions()
        {
            if (drawInputAction.action == null || drawInputAction.action.bindings.Count == 0)
            {
                _fallbackDrawAction = new InputAction("FallbackBrushDraw", InputActionType.Value);
                _fallbackDrawAction.AddBinding("<XRController>{RightHand}/trigger");
                _fallbackDrawAction.AddBinding("<Mouse>/leftButton");
            }

            if (submitRitualInputAction.action == null || submitRitualInputAction.action.bindings.Count == 0)
            {
                _fallbackSubmitAction = new InputAction("FallbackBrushSubmit", InputActionType.Button);
                _fallbackSubmitAction.AddBinding("<XRController>{RightHand}/primaryButton");
                _fallbackSubmitAction.AddBinding("<XRController>{RightHand}/gripPressed");
                _fallbackSubmitAction.AddBinding("<Keyboard>/space");
            }

            if (clearInputAction.action == null || clearInputAction.action.bindings.Count == 0)
            {
                _fallbackClearAction = new InputAction("FallbackBrushClear", InputActionType.Button);
                _fallbackClearAction.AddBinding("<XRController>{RightHand}/secondaryButton");
                _fallbackClearAction.AddBinding("<Keyboard>/backspace");
            }
        }

        private void EnableInputActions(bool enable)
        {
            ToggleAction(drawInputAction.action, enable);
            ToggleAction(submitRitualInputAction.action, enable);
            ToggleAction(clearInputAction.action, enable);
            ToggleAction(_fallbackDrawAction, enable);
            ToggleAction(_fallbackSubmitAction, enable);
            ToggleAction(_fallbackClearAction, enable);
        }

        private static void ToggleAction(InputAction action, bool enable)
        {
            if (action == null)
            {
                return;
            }

            if (enable)
            {
                action.Enable();
            }
            else
            {
                action.Disable();
            }
        }

        private void SendControllerHaptic(float amplitude, float duration)
        {
            if (amplitude <= 0f)
            {
                return;
            }

            UnityEngine.XR.InputDevice device = InputDevices.GetDeviceAtXRNode(dominantHandNode);
            if (!device.isValid)
            {
                return;
            }

            if (device.TryGetHapticCapabilities(out HapticCapabilities capabilities) && capabilities.supportsImpulse)
            {
                device.SendHapticImpulse(0u, amplitude, duration);
            }
        }

        private sealed class RuntimeFallbackBrush : IBrushStyle
        {
            public RuntimeFallbackBrush(Material mat) => Material = mat;
            public string BrushId => "runtime_fallback_ink";
            public string DisplayName => "Arcane Ink";
            public Material Material { get; }
            public float Width => 0.018f;
            public Color GlowColor => new Color(0.32f, 0.88f, 1.0f, 1.0f);
            public float GlowIntensity => 2.2f;
            public float MinVertexDistance => 0.01f;
            public float SmoothingFactor => 0.35f;
        }
    }
}
