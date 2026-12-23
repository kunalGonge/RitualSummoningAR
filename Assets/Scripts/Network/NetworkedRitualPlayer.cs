using System;
using Unity.Netcode;
using UnityEngine;

namespace RitualSummoning.Network
{
    /// <summary>
    /// Compact network-serializable snapshot of a VR player's Head, Dominant Brush, and Off-Hand Notebook poses.
    /// </summary>
    [Serializable]
    public struct RitualAvatarPosePayload : INetworkSerializable, IEquatable<RitualAvatarPosePayload>
    {
        public Vector3 headPosition;
        public Quaternion headRotation;
        public Vector3 brushPosition;
        public Quaternion brushRotation;
        public Vector3 notebookPosition;
        public Quaternion notebookRotation;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref headPosition);
            serializer.SerializeValue(ref headRotation);
            serializer.SerializeValue(ref brushPosition);
            serializer.SerializeValue(ref brushRotation);
            serializer.SerializeValue(ref notebookPosition);
            serializer.SerializeValue(ref notebookRotation);
        }

        public bool Equals(RitualAvatarPosePayload other)
        {
            return headPosition == other.headPosition &&
                   headRotation == other.headRotation &&
                   brushPosition == other.brushPosition &&
                   brushRotation == other.brushRotation &&
                   notebookPosition == other.notebookPosition &&
                   notebookRotation == other.notebookRotation;
        }
    }

    /// <summary>
    /// Additive Phase 5 multiplayer transform synchronizer for Head, Brush, and Notebook VR anchors.
    /// Remains completely inert when running in single-player MVP mode without an active network spawn.
    /// </summary>
    public sealed class NetworkedRitualPlayer : NetworkBehaviour
    {
        [Header("Local VR Sources (Owner)")]
        [SerializeField] private Transform localHeadSource = null;
        [SerializeField] private Transform localBrushSource = null;
        [SerializeField] private Transform localNotebookSource = null;

        [Header("Remote Proxy Visuals (Non-Owner)")]
        [SerializeField] private Transform remoteHeadProxy = null;
        [SerializeField] private Transform remoteBrushProxy = null;
        [SerializeField] private Transform remoteNotebookProxy = null;

        [Header("Replication Tuning")]
        [SerializeField, Range(5f, 60f)] private float sendRateHz = 30f;
        [SerializeField, Range(5f, 35f)] private float remoteSmoothingSpeed = 18f;

        private readonly NetworkVariable<RitualAvatarPosePayload> _networkPose =
            new NetworkVariable<RitualAvatarPosePayload>(
                default,
                NetworkVariableReadPermission.Everyone,
                NetworkVariableWritePermission.Owner);

        private float _nextSendTime;

        /// <summary>Binds local XR tracking sources at runtime after XR rig instantiation.</summary>
        public void BindLocalSources(Transform head, Transform brush, Transform notebook)
        {
            localHeadSource = head;
            localBrushSource = brush;
            localNotebookSource = notebook;
        }

        public override void OnNetworkSpawn()
        {
            bool showRemoteMeshes = !IsOwner;
            SetProxyActive(remoteHeadProxy, showRemoteMeshes);
            SetProxyActive(remoteBrushProxy, showRemoteMeshes);
            SetProxyActive(remoteNotebookProxy, showRemoteMeshes);
        }

        private void Update()
        {
            if (!IsSpawned)
            {
                return;
            }

            if (IsOwner)
            {
                PublishOwnerPose();
            }
            else
            {
                InterpolateRemoteProxies();
            }
        }

        private void PublishOwnerPose()
        {
            if (Time.unscaledTime < _nextSendTime)
            {
                return;
            }

            _nextSendTime = Time.unscaledTime + (1f / Mathf.Max(1f, sendRateHz));

            var payload = new RitualAvatarPosePayload
            {
                headPosition = localHeadSource != null ? localHeadSource.position : Vector3.zero,
                headRotation = localHeadSource != null ? localHeadSource.rotation : Quaternion.identity,
                brushPosition = localBrushSource != null ? localBrushSource.position : Vector3.zero,
                brushRotation = localBrushSource != null ? localBrushSource.rotation : Quaternion.identity,
                notebookPosition = localNotebookSource != null ? localNotebookSource.position : Vector3.zero,
                notebookRotation = localNotebookSource != null ? localNotebookSource.rotation : Quaternion.identity
            };

            _networkPose.Value = payload;
        }

        private void InterpolateRemoteProxies()
        {
            RitualAvatarPosePayload target = _networkPose.Value;
            float t = 1f - Mathf.Exp(-remoteSmoothingSpeed * Time.deltaTime);

            LerpTransform(remoteHeadProxy, target.headPosition, target.headRotation, t);
            LerpTransform(remoteBrushProxy, target.brushPosition, target.brushRotation, t);
            LerpTransform(remoteNotebookProxy, target.notebookPosition, target.notebookRotation, t);
        }

        private static void LerpTransform(Transform target, Vector3 pos, Quaternion rot, float t)
        {
            if (target == null)
            {
                return;
            }

            target.SetPositionAndRotation(
                Vector3.Lerp(target.position, pos, t),
                Quaternion.Slerp(target.rotation, rot, t));
        }

        private static void SetProxyActive(Transform proxy, bool visible)
        {
            if (proxy != null && proxy.gameObject.activeSelf != visible)
            {
                proxy.gameObject.SetActive(visible);
            }
        }
    }
}
