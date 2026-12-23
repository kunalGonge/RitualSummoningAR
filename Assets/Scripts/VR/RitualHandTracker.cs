using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
#if XR_HANDS
using UnityEngine.XR.Hands;
#endif
#if ENABLE_PICO_XR_SDK
using ByteDance.PICO.XR;
#endif

namespace RitualSummoning.VR
{
    /// <summary>
    /// Universal VR/AR Hand &amp; Controller pose and pinch/trigger driver for PICO OS 6:
    /// supports PICO Hand Tracking (<see cref="PicoHandInteraction"/>, OpenXR &lt;HandInteraction&gt;,
    /// <see cref="PXR_HandTracking"/>), Unity XR controllers, and comfortable resting anchors when an off-hand
    /// is untracked (e.g. PICO OS 6 Emulator single-hand eye_hand mode).
    /// Zero heap allocations in Update().
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class RitualHandTracker : MonoBehaviour
    {
        private const int SkeletalJointCount = 26;

        [Header("Hand Configuration")]
        [SerializeField] private XRNode handNode = XRNode.RightHand;
        [SerializeField] private Transform rigOriginOffset = null;
        [SerializeField] private Vector3 restingLocalPosition = new Vector3(0.26f, -0.20f, 0.52f);
        [SerializeField] private Vector3 restingLocalEulerAngles = new Vector3(24f, -10f, 0f);
        [SerializeField] private bool followCameraYawWhenUntracked = false;
        [SerializeField] private Vector3 untrackedHeadOffset = new Vector3(-0.38f, -0.14f, 0.68f);
        [SerializeField] private Vector3 untrackedHeadYawAngles = new Vector3(10f, -26f, 2f);

        [Header("Hand Tracking Visuals")]
        [SerializeField] private bool renderJointDotsWhenHandTracking = true;
        [SerializeField] private Material handJointMaterial = null;
        [SerializeField, Range(0.004f, 0.025f)] private float jointDotRadius = 0.0085f;
        [SerializeField] private Color handIdleColor = new Color(0.32f, 0.88f, 1.0f, 0.9f);
        [SerializeField] private Color handPinchColor = new Color(1.0f, 0.84f, 0.25f, 1.0f);

        [Header("Pinch Tuning")]
        [SerializeField, Range(0.2f, 0.95f)] private float pinchThreshold = 0.55f;

        private InputAction _aimPosAction;
        private InputAction _aimRotAction;
        private InputAction _gripPosAction;
        private InputAction _gripRotAction;
        private InputAction _handTrackedAction;
        private InputAction _handPinchBtnAction;
        private InputAction _handPinchValAction;

        private InputAction _controllerPosAction;
        private InputAction _controllerRotAction;
        private InputAction _controllerTrackedAction;

        private Transform[] _jointVisuals;
        private Renderer[] _jointRenderers;
        private MaterialPropertyBlock _jointPropBlock;
        private Material _runtimeJointMat;

#if XR_HANDS
        private static readonly List<XRHandSubsystem> HandSubsystemsScratch = new List<XRHandSubsystem>(2);
        private static bool s_AttemptedStartSubsystem;
#endif

#if ENABLE_PICO_XR_SDK
        private HandAimState _aimState;
        private HandJointLocations _jointLocations = new HandJointLocations();
#endif

        private bool _previousPinch;
        private string _lastLoggedSource;

        public XRNode HandNode => handNode;
        public bool IsTracked { get; private set; }
        public bool IsHandTrackingActive { get; private set; }
        public bool IsControllerActive { get; private set; }
        public bool IsPinching { get; private set; }
        public bool WasPinchPressedThisFrame { get; private set; }
        public float PinchStrength { get; private set; }
        public bool HasAimRay { get; private set; }
        public Vector3 AimRayOriginWorld { get; private set; }
        public Vector3 AimRayDirectionWorld { get; private set; } = Vector3.forward;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private void Awake()
        {
            if (rigOriginOffset == null)
            {
                rigOriginOffset = transform.parent;
            }

            string side = handNode == XRNode.LeftHand ? "LeftHand" : "RightHand";

            _aimPosAction = new InputAction($"{side}HandAimPos", InputActionType.Value);
            _aimPosAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pointer/position");
            _aimPosAction.AddBinding($"<HandInteraction>{{{side}}}/pointer/position");
            _aimPosAction.AddBinding($"<PicoAimHand>{{{side}}}/devicePosition");
            _aimPosAction.AddBinding($"<XRController>{{{side}}}/pointerPosition");

            _aimRotAction = new InputAction($"{side}HandAimRot", InputActionType.Value);
            _aimRotAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pointer/rotation");
            _aimRotAction.AddBinding($"<HandInteraction>{{{side}}}/pointer/rotation");
            _aimRotAction.AddBinding($"<PicoAimHand>{{{side}}}/deviceRotation");
            _aimRotAction.AddBinding($"<XRController>{{{side}}}/pointerRotation");

            _gripPosAction = new InputAction($"{side}HandGripPos", InputActionType.Value);
            _gripPosAction.AddBinding($"<PicoHandInteraction>{{{side}}}/devicePose/position");
            _gripPosAction.AddBinding($"<HandInteraction>{{{side}}}/devicePose/position");
            _gripPosAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pinchPose/position");
            _gripPosAction.AddBinding($"<HandInteraction>{{{side}}}/pinchPose/position");

            _gripRotAction = new InputAction($"{side}HandGripRot", InputActionType.Value);
            _gripRotAction.AddBinding($"<PicoHandInteraction>{{{side}}}/devicePose/rotation");
            _gripRotAction.AddBinding($"<HandInteraction>{{{side}}}/devicePose/rotation");
            _gripRotAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pinchPose/rotation");
            _gripRotAction.AddBinding($"<HandInteraction>{{{side}}}/pinchPose/rotation");

            _handTrackedAction = new InputAction($"{side}HandTracked", InputActionType.Button);
            _handTrackedAction.AddBinding($"<PicoHandInteraction>{{{side}}}/isTracked");
            _handTrackedAction.AddBinding($"<HandInteraction>{{{side}}}/isTracked");
            _handTrackedAction.AddBinding($"<PicoAimHand>{{{side}}}/isTracked");

            _handPinchBtnAction = new InputAction($"{side}HandPinchBtn", InputActionType.Button);
            _handPinchBtnAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pointerActivated");
            _handPinchBtnAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pinchTouched");
            _handPinchBtnAction.AddBinding($"<HandInteraction>{{{side}}}/pointerActivated");
            _handPinchBtnAction.AddBinding($"<HandInteraction>{{{side}}}/pinchTouched");
            _handPinchBtnAction.AddBinding($"<PicoAimHand>{{{side}}}/indexPressed");

            _handPinchValAction = new InputAction($"{side}HandPinchVal", InputActionType.Value);
            _handPinchValAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pointerActivateValue");
            _handPinchValAction.AddBinding($"<PicoHandInteraction>{{{side}}}/pinchValue");
            _handPinchValAction.AddBinding($"<HandInteraction>{{{side}}}/pointerActivateValue");
            _handPinchValAction.AddBinding($"<HandInteraction>{{{side}}}/pinchValue");
            _handPinchValAction.AddBinding($"<PicoAimHand>{{{side}}}/pinchStrengthIndex");

            _controllerPosAction = new InputAction($"{side}TrackerPos", InputActionType.Value, $"<XRController>{{{side}}}/devicePosition");
            _controllerRotAction = new InputAction($"{side}TrackerRot", InputActionType.Value, $"<XRController>{{{side}}}/deviceRotation");
            _controllerTrackedAction = new InputAction($"{side}TrackerTracked", InputActionType.Button, $"<XRController>{{{side}}}/isTracked");

            if (renderJointDotsWhenHandTracking)
            {
                CreateJointVisualPool();
            }
        }

        private void OnEnable()
        {
            _aimPosAction?.Enable();
            _aimRotAction?.Enable();
            _gripPosAction?.Enable();
            _gripRotAction?.Enable();
            _handTrackedAction?.Enable();
            _handPinchBtnAction?.Enable();
            _handPinchValAction?.Enable();
            _controllerPosAction?.Enable();
            _controllerRotAction?.Enable();
            _controllerTrackedAction?.Enable();

            EnsureHandSubsystemRunning();
        }

        private void OnDisable()
        {
            _aimPosAction?.Disable();
            _aimRotAction?.Disable();
            _gripPosAction?.Disable();
            _gripRotAction?.Disable();
            _handTrackedAction?.Disable();
            _handPinchBtnAction?.Disable();
            _handPinchValAction?.Disable();
            _controllerPosAction?.Disable();
            _controllerRotAction?.Disable();
            _controllerTrackedAction?.Disable();
            SetJointDotsVisible(false);
        }

        private void OnDestroy()
        {
            _aimPosAction?.Dispose();
            _aimRotAction?.Dispose();
            _gripPosAction?.Dispose();
            _gripRotAction?.Dispose();
            _handTrackedAction?.Dispose();
            _handPinchBtnAction?.Dispose();
            _handPinchValAction?.Dispose();
            _controllerPosAction?.Dispose();
            _controllerRotAction?.Dispose();
            _controllerTrackedAction?.Dispose();
            if (_runtimeJointMat != null)
            {
                Destroy(_runtimeJointMat);
            }
        }

        private void Update()
        {
            if (!s_AttemptedStartSubsystem)
            {
                EnsureHandSubsystemRunning();
            }

            IsTracked = false;
            IsHandTrackingActive = false;
            IsControllerActive = false;
            HasAimRay = false;
            PinchStrength = 0f;
            bool pinchingNow = false;

            Transform parentSpace = rigOriginOffset != null ? rigOriginOffset : transform.parent;
            string activeSource = "Untracked";

#if ENABLE_PICO_XR_SDK
            ActiveInputDevice activeInput = PXR_HandTracking.GetActiveInputDevice();
            bool preferHands = activeInput == ActiveInputDevice.HandTrackingActive;

            if (preferHands || !TryUpdateControllerPose(parentSpace))
            {
                if (TryUpdateHandPose(parentSpace, out pinchingNow, out float strength))
                {
                    IsTracked = true;
                    IsHandTrackingActive = true;
                    PinchStrength = strength;
                    activeSource = "HandTracking";
                }
                else if (TryUpdateControllerPose(parentSpace))
                {
                    IsTracked = true;
                    IsControllerActive = true;
                    activeSource = "Controller";
                }
            }
            else
            {
                IsTracked = true;
                IsControllerActive = true;
                activeSource = "Controller";
            }
#else
            if (TryUpdateControllerPose(parentSpace))
            {
                IsTracked = true;
                IsControllerActive = true;
                activeSource = "Controller";
            }
            else if (TryUpdateHandPose(parentSpace, out pinchingNow, out float strength))
            {
                IsTracked = true;
                IsHandTrackingActive = true;
                PinchStrength = strength;
                activeSource = "HandTracking";
            }
#endif

            if (!IsTracked)
            {
                ApplyUntrackedPose(parentSpace);
                AimRayOriginWorld = transform.position;
                AimRayDirectionWorld = transform.forward;
                HasAimRay = false;
            }

            IsPinching = pinchingNow;
            WasPinchPressedThisFrame = pinchingNow && !_previousPinch;
            _previousPinch = pinchingNow;

            if (_lastLoggedSource != activeSource)
            {
                _lastLoggedSource = activeSource;
                Debug.Log($"[RitualHandTracker:{handNode}] source={activeSource} hasAimRay={HasAimRay} pinch={IsPinching}");
            }

            UpdateJointVisuals(parentSpace, IsHandTrackingActive, pinchingNow);
        }

        private void ApplyUntrackedPose(Transform parentSpace)
        {
            if (followCameraYawWhenUntracked && Camera.main != null)
            {
                Transform cam = Camera.main.transform;
                float camYaw = cam.eulerAngles.y;
                Quaternion yawOnly = Quaternion.Euler(0f, camYaw, 0f);
                Vector3 targetWorldPos = cam.position + (yawOnly * untrackedHeadOffset);
                Quaternion targetWorldRot = yawOnly * Quaternion.Euler(untrackedHeadYawAngles);
                transform.SetPositionAndRotation(targetWorldPos, targetWorldRot);
                return;
            }

            transform.localPosition = restingLocalPosition;
            transform.localRotation = Quaternion.Euler(restingLocalEulerAngles);
        }

        private bool TryUpdateControllerPose(Transform parentSpace)
        {
            UnityEngine.XR.InputDevice xrDevice = InputDevices.GetDeviceAtXRNode(handNode);
            if (xrDevice.isValid &&
                xrDevice.TryGetFeatureValue(UnityEngine.XR.CommonUsages.isTracked, out bool tracked) &&
                tracked &&
                xrDevice.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out Vector3 devPos) &&
                devPos.sqrMagnitude > 0.0001f)
            {
                xrDevice.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out Quaternion devRot);
                ApplyLocalPose(parentSpace, devPos, devRot);
                AimRayOriginWorld = transform.position;
                AimRayDirectionWorld = transform.forward;
                HasAimRay = true;
                return true;
            }

            if (_controllerTrackedAction != null && _controllerTrackedAction.IsPressed())
            {
                Vector3 pos = _controllerPosAction.ReadValue<Vector3>();
                if (pos.sqrMagnitude > 0.0001f)
                {
                    Quaternion rot = _controllerRotAction.ReadValue<Quaternion>();
                    ApplyLocalPose(parentSpace, pos, rot);
                    AimRayOriginWorld = transform.position;
                    AimRayDirectionWorld = transform.forward;
                    HasAimRay = true;
                    return true;
                }
            }

            return false;
        }

        private bool TryUpdateHandPose(Transform parentSpace, out bool pinchingNow, out float strength)
        {
            pinchingNow = false;
            strength = 0f;

            bool gotAim = false;
            bool gotGrip = false;
            Vector3 aimLocalPos = Vector3.zero;
            Quaternion aimLocalRot = Quaternion.identity;
            Vector3 gripLocalPos = Vector3.zero;
            Quaternion gripLocalRot = Quaternion.identity;

            // 1. Unified InputSystem hand bindings (<PicoHandInteraction>, <HandInteraction>, <PicoAimHand>).
            Vector3 actAimPos = _aimPosAction != null ? _aimPosAction.ReadValue<Vector3>() : Vector3.zero;
            Quaternion actAimRot = _aimRotAction != null ? _aimRotAction.ReadValue<Quaternion>() : Quaternion.identity;
            if (actAimPos.sqrMagnitude > 0.0001f)
            {
                aimLocalPos = actAimPos;
                aimLocalRot = actAimRot;
                gotAim = true;
            }

            Vector3 actGripPos = _gripPosAction != null ? _gripPosAction.ReadValue<Vector3>() : Vector3.zero;
            Quaternion actGripRot = _gripRotAction != null ? _gripRotAction.ReadValue<Quaternion>() : Quaternion.identity;
            if (actGripPos.sqrMagnitude > 0.0001f)
            {
                gripLocalPos = actGripPos;
                gripLocalRot = actGripRot;
                gotGrip = true;
            }

            if (_handPinchValAction != null)
            {
                strength = Mathf.Max(strength, _handPinchValAction.ReadValue<float>());
            }

            if ((_handPinchBtnAction != null && _handPinchBtnAction.IsPressed()) || strength >= pinchThreshold)
            {
                pinchingNow = true;
                strength = Mathf.Max(strength, 1f);
            }

#if ENABLE_PICO_XR_SDK
            // 2. Direct PicoHandInteraction device read (explicitly reading pointer.position / pointer.rotation).
            PicoHandInteraction handDevice = handNode == XRNode.LeftHand
                ? PicoHandInteraction.left
                : PicoHandInteraction.right;

            if (handDevice != null)
            {
                if (!gotAim && handDevice.pointer != null)
                {
                    Vector3 pPos = handDevice.pointer.position.ReadValue();
                    Quaternion pRot = handDevice.pointer.rotation.ReadValue();
                    if (pPos.sqrMagnitude > 0.0001f)
                    {
                        aimLocalPos = pPos;
                        aimLocalRot = pRot;
                        gotAim = true;
                    }
                }

                if (!gotGrip && handDevice.devicePosition != null)
                {
                    Vector3 gPos = handDevice.devicePosition.ReadValue();
                    Quaternion gRot = handDevice.deviceRotation != null ? handDevice.deviceRotation.ReadValue() : Quaternion.identity;
                    if (gPos.sqrMagnitude > 0.0001f)
                    {
                        gripLocalPos = gPos;
                        gripLocalRot = gRot;
                        gotGrip = true;
                    }
                }

                float pinchVal = handDevice.pinchValue != null ? handDevice.pinchValue.ReadValue() : 0f;
                float activateVal = handDevice.pointerActivateValue != null ? handDevice.pointerActivateValue.ReadValue() : 0f;
                strength = Mathf.Max(strength, Mathf.Max(pinchVal, activateVal));
                bool btnPressed = (handDevice.pointerActivated != null && handDevice.pointerActivated.isPressed) ||
                                  (handDevice.pinchTouched != null && handDevice.pinchTouched.isPressed);
                if (btnPressed || strength >= pinchThreshold)
                {
                    pinchingNow = true;
                    strength = Mathf.Max(strength, 1f);
                }
            }

            // 3. Direct PXR_HandTracking API (native aim pose + skeletal joints).
            HandType pHand = handNode == XRNode.LeftHand ? HandType.HandLeft : HandType.HandRight;
            if (PXR_HandTracking.GetAimState(pHand, ref _aimState))
            {
                bool aimComputed = (_aimState.aimStatus & HandAimStatus.AimComputed) != 0;
                bool rayValid = (_aimState.aimStatus & HandAimStatus.AimRayValid) != 0;
                if (aimComputed || rayValid)
                {
                    Vector3 aPos = _aimState.aimRayPose.Position.ToVector3();
                    Quaternion aRot = _aimState.aimRayPose.Orientation.ToQuat();
                    if (aPos.sqrMagnitude > 0.0001f && !gotAim)
                    {
                        aimLocalPos = aPos;
                        aimLocalRot = aRot;
                        gotAim = true;
                    }

                    bool aimPinch = (_aimState.aimStatus & (HandAimStatus.AimRayTouched | HandAimStatus.AimIndexPinching)) != 0;
                    if (aimPinch || _aimState.touchStrengthRay >= pinchThreshold)
                    {
                        pinchingNow = true;
                        strength = Mathf.Max(strength, Mathf.Max(_aimState.touchStrengthRay, 1f));
                    }
                }
            }

            if (PXR_HandTracking.GetJointLocations(pHand, ref _jointLocations) &&
                _jointLocations.isActive != 0 &&
                _jointLocations.jointLocations != null &&
                _jointLocations.jointLocations.Length > (int)HandJoint.JointIndexTip)
            {
                Vector3 palmPos = _jointLocations.jointLocations[(int)HandJoint.JointPalm].pose.Position.ToVector3();
                Quaternion palmRot = _jointLocations.jointLocations[(int)HandJoint.JointPalm].pose.Orientation.ToQuat();
                if (palmPos.sqrMagnitude > 0.0001f)
                {
                    gripLocalPos = palmPos;
                    gripLocalRot = palmRot;
                    gotGrip = true;
                }

                Vector3 thumbTip = _jointLocations.jointLocations[(int)HandJoint.JointThumbTip].pose.Position.ToVector3();
                Vector3 indexTip = _jointLocations.jointLocations[(int)HandJoint.JointIndexTip].pose.Position.ToVector3();
                if (thumbTip.sqrMagnitude > 0.0001f && indexTip.sqrMagnitude > 0.0001f &&
                    Vector3.Distance(thumbTip, indexTip) < 0.026f)
                {
                    pinchingNow = true;
                    strength = Mathf.Max(strength, 1f);
                }
            }
#endif

            if (!gotAim && !gotGrip)
            {
                return false;
            }

            Vector3 chosenAimPos = gotAim ? aimLocalPos : gripLocalPos;
            Quaternion chosenAimRot = gotAim ? aimLocalRot : gripLocalRot;
            if (parentSpace != null)
            {
                AimRayOriginWorld = parentSpace.TransformPoint(chosenAimPos);
                AimRayDirectionWorld = (parentSpace.rotation * chosenAimRot) * Vector3.forward;
            }
            else
            {
                AimRayOriginWorld = chosenAimPos;
                AimRayDirectionWorld = chosenAimRot * Vector3.forward;
            }
            HasAimRay = true;

            // Keep 3D hand-held brush prop away from the HMD eyes when OS 6 eye_hand aims from near head/gaze origin.
            Camera mainCam = Camera.main;
            Vector3 propLocalPos = gotGrip ? gripLocalPos : aimLocalPos;
            Quaternion propLocalRot = gotAim ? aimLocalRot : gripLocalRot;
            if (mainCam != null && parentSpace != null)
            {
                Vector3 propWorld = parentSpace.TransformPoint(propLocalPos);
                if ((propWorld - mainCam.transform.position).sqrMagnitude < 0.05f)
                {
                    propLocalPos = restingLocalPosition;
                    if (gotAim)
                    {
                        propLocalRot = aimLocalRot;
                    }
                }
            }

            ApplyLocalPose(parentSpace, propLocalPos, propLocalRot);
            return true;
        }

        private static void EnsureHandSubsystemRunning()
        {
#if XR_HANDS
            s_AttemptedStartSubsystem = true;
            HandSubsystemsScratch.Clear();
            SubsystemManager.GetSubsystems(HandSubsystemsScratch);
            for (int i = 0; i < HandSubsystemsScratch.Count; i++)
            {
                XRHandSubsystem sub = HandSubsystemsScratch[i];
                if (sub != null && !sub.running)
                {
                    sub.Start();
                }
            }
#endif
        }

        private void ApplyLocalPose(Transform parentSpace, Vector3 localPos, Quaternion localRot)
        {
            if (parentSpace != null && transform.parent == parentSpace)
            {
                transform.localPosition = localPos;
                transform.localRotation = localRot;
            }
            else if (parentSpace != null)
            {
                transform.SetPositionAndRotation(parentSpace.TransformPoint(localPos), parentSpace.rotation * localRot);
            }
            else
            {
                transform.localPosition = localPos;
                transform.localRotation = localRot;
            }
        }

        private void CreateJointVisualPool()
        {
            _jointPropBlock = new MaterialPropertyBlock();
            if (handJointMaterial == null)
            {
                Shader sh = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
                _runtimeJointMat = new Material(sh);
                _runtimeJointMat.SetColor(BaseColorId, handIdleColor);
                _runtimeJointMat.SetColor(ColorId, handIdleColor);
                handJointMaterial = _runtimeJointMat;
            }

            _jointVisuals = new Transform[SkeletalJointCount];
            _jointRenderers = new Renderer[SkeletalJointCount];

            Transform parentTarget = rigOriginOffset != null ? rigOriginOffset : transform.parent;
            var group = new GameObject($"{name}_HandJoints");
            group.transform.SetParent(parentTarget, false);

            for (int i = 0; i < SkeletalJointCount; i++)
            {
                var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                dot.name = $"Joint_{i}";
                dot.transform.SetParent(group.transform, false);
                bool isTipOrPalm = i == 0 || i == 5 || i == 10 || i == 15 || i == 20 || i == 25;
                float r = isTipOrPalm ? jointDotRadius * 1.45f : jointDotRadius;
                dot.transform.localScale = new Vector3(r, r, r);
                Destroy(dot.GetComponent<Collider>());

                var rend = dot.GetComponent<Renderer>();
                rend.sharedMaterial = handJointMaterial;
                dot.SetActive(false);

                _jointVisuals[i] = dot.transform;
                _jointRenderers[i] = rend;
            }
        }

        private void UpdateJointVisuals(Transform parentSpace, bool handActive, bool pinching)
        {
            if (_jointVisuals == null)
            {
                return;
            }

#if ENABLE_PICO_XR_SDK
            if (handActive &&
                _jointLocations.isActive != 0 &&
                _jointLocations.jointLocations != null &&
                _jointLocations.jointLocations.Length >= SkeletalJointCount)
            {
                Color dotColor = pinching ? handPinchColor : handIdleColor;
                _jointPropBlock.Clear();
                _jointPropBlock.SetColor(BaseColorId, dotColor);
                _jointPropBlock.SetColor(ColorId, dotColor);
                _jointPropBlock.SetColor(EmissionColorId, dotColor * 1.4f);

                for (int i = 0; i < SkeletalJointCount; i++)
                {
                    Vector3 jPos = _jointLocations.jointLocations[i].pose.Position.ToVector3();
                    bool valid = jPos.sqrMagnitude > 0.0001f;
                    if (_jointVisuals[i].gameObject.activeSelf != valid)
                    {
                        _jointVisuals[i].gameObject.SetActive(valid);
                    }

                    if (valid)
                    {
                        _jointVisuals[i].localPosition = jPos;
                        _jointRenderers[i].SetPropertyBlock(_jointPropBlock);
                    }
                }
                return;
            }
#endif
            SetJointDotsVisible(false);
        }

        private void SetJointDotsVisible(bool visible)
        {
            if (_jointVisuals == null)
            {
                return;
            }

            for (int i = 0; i < _jointVisuals.Length; i++)
            {
                if (_jointVisuals[i] != null && _jointVisuals[i].gameObject.activeSelf != visible)
                {
                    _jointVisuals[i].gameObject.SetActive(visible);
                }
            }
        }
    }
}
