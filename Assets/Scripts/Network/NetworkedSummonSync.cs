using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;
using RitualSummoning.Core;
using RitualSummoning.Ritual;
using RitualSummoning.VR;

namespace RitualSummoning.Network
{
    /// <summary>
    /// Additive Phase 5 multiplayer coordinator:
    /// compresses finished <see cref="Vector2"/> strokes and sends them to the Server via ServerRpc,
    /// executes <see cref="RitualEvaluator"/> + <see cref="CascadingSummonManager"/> authoritatively on Server/Host,
    /// and broadcasts only <c>cardId</c> and <c>tierIndex</c> to all clients via ClientRpc.
    /// </summary>
    public sealed class NetworkedSummonSync : NetworkBehaviour
    {
        private const int MaxResampledPointsPerStroke = 24;

        [Header("Single-Player System References")]
        [SerializeField] private RitualStateMachine stateMachine = null;
        [SerializeField] private RitualBrush ritualBrush = null;
        [SerializeField] private StrokeRecorder strokeRecorder = null;
        [SerializeField] private RitualEvaluator ritualEvaluator = null;
        [SerializeField] private CascadingSummonManager summonManager = null;
        [SerializeField] private float replayFloorRadiusMeters = 0.85f;

        private readonly List<Vector2> _compressedPointsScratch = new List<Vector2>(256);
        private readonly List<int> _strokeLengthsScratch = new List<int>(16);
        private readonly List<CascadeRollStep> _serverStepsScratch = new List<CascadeRollStep>(8);

        public override void OnNetworkSpawn()
        {
            if (summonManager != null)
            {
                summonManager.DeferToServerAuthority = true;
            }

            if (ritualBrush != null)
            {
                ritualBrush.OnRitualSubmitted += HandleLocalRitualSubmitted;
            }
        }

        public override void OnNetworkDespawn()
        {
            if (summonManager != null)
            {
                summonManager.DeferToServerAuthority = false;
            }

            if (ritualBrush != null)
            {
                ritualBrush.OnRitualSubmitted -= HandleLocalRitualSubmitted;
            }
        }

        private void HandleLocalRitualSubmitted()
        {
            if (!IsSpawned || strokeRecorder == null)
            {
                return;
            }

            CompressSessionStrokes(
                strokeRecorder.ActiveSessionStrokes,
                _compressedPointsScratch,
                _strokeLengthsScratch);

            if (_compressedPointsScratch.Count == 0)
            {
                return;
            }

            string brushId = ritualBrush != null && ritualBrush.ActiveBrushStyle != null
                ? ritualBrush.ActiveBrushStyle.BrushId
                : "default_ritual_ink";

            SubmitCompressedStrokesServerRpc(
                _compressedPointsScratch.ToArray(),
                _strokeLengthsScratch.ToArray(),
                strokeRecorder.TotalSessionWorldLength,
                brushId);
        }

        [ServerRpc(InvokePermission = RpcInvokePermission.Everyone)]
        private void SubmitCompressedStrokesServerRpc(
            Vector2[] compressedPoints,
            int[] strokeLengths,
            float totalWorldLength,
            string brushId,
            ServerRpcParams rpcParams = default)
        {
            if (compressedPoints == null || strokeLengths == null || strokeLengths.Length == 0)
            {
                return;
            }

            List<Vector2[]> unpackedStrokes = UnpackStrokes(compressedPoints, strokeLengths);
            if (unpackedStrokes.Count == 0)
            {
                return;
            }

            ReplayStrokesClientRpc(compressedPoints, strokeLengths, brushId, rpcParams.Receive.SenderClientId);

            if (ritualEvaluator == null || summonManager == null)
            {
                return;
            }

            RitualEvaluationResult evalResult = ritualEvaluator.EvaluateStrokes(unpackedStrokes, totalWorldLength);
            if (!evalResult.isValidRitual)
            {
                RejectRitualClientRpc();
                if (!IsClient)
                {
                    stateMachine?.ResetToIdle();
                }
                return;
            }

            int serverSeed = evalResult.discoverySignatureHash ^ Environment.TickCount ^ Time.frameCount;
            if (!summonManager.ResolveCascadeSynchronous(evalResult, serverSeed, _serverStepsScratch, out SummonOutcomeData outcome))
            {
                return;
            }

            // Apply on Host/Server immediately and broadcast ONLY cardId + tierIndex + signatureHash to remote clients.
            summonManager.ApplyAuthoritativeClientOutcome(outcome.cardId, outcome.tierIndex, outcome.discoverySignatureHash);
            BroadcastSummonOutcomeClientRpc(outcome.cardId, outcome.tierIndex, outcome.discoverySignatureHash);
        }

        [ClientRpc]
        private void ReplayStrokesClientRpc(
            Vector2[] compressedPoints,
            int[] strokeLengths,
            string brushId,
            ulong drawerClientId)
        {
            if (NetworkManager.Singleton != null && NetworkManager.Singleton.LocalClientId == drawerClientId)
            {
                return;
            }

            if (strokeRecorder == null || ritualBrush == null)
            {
                return;
            }

            List<Vector2[]> unpacked = UnpackStrokes(compressedPoints, strokeLengths);
            for (int i = 0; i < unpacked.Count; i++)
            {
                strokeRecorder.ReplayNormalizedStroke(unpacked[i], ritualBrush.ActiveBrushStyle, replayFloorRadiusMeters);
            }
        }

        [ClientRpc]
        private void BroadcastSummonOutcomeClientRpc(string cardId, int tierIndex, int discoverySignatureHash)
        {
            if (IsServer)
            {
                // Host already applied outcome during authoritative resolve.
                return;
            }

            summonManager?.ApplyAuthoritativeClientOutcome(cardId, tierIndex, discoverySignatureHash);
        }

        [ClientRpc]
        private void RejectRitualClientRpc()
        {
            strokeRecorder?.ClearAllStrokes();
            stateMachine?.ResetToIdle();
        }

        private static void CompressSessionStrokes(
            IReadOnlyList<Vector2[]> strokes,
            List<Vector2> outFlattened,
            List<int> outLengths)
        {
            outFlattened.Clear();
            outLengths.Clear();

            if (strokes == null)
            {
                return;
            }

            for (int s = 0; s < strokes.Count; s++)
            {
                Vector2[] pts = strokes[s];
                if (pts == null || pts.Length < 2)
                {
                    continue;
                }

                int targetCount = Mathf.Min(MaxResampledPointsPerStroke, pts.Length);
                for (int i = 0; i < targetCount; i++)
                {
                    float t = targetCount == 1 ? 0f : (float)i / (targetCount - 1);
                    int srcIndex = Mathf.Clamp(Mathf.RoundToInt(t * (pts.Length - 1)), 0, pts.Length - 1);
                    outFlattened.Add(pts[srcIndex]);
                }

                outLengths.Add(targetCount);
            }
        }

        private static List<Vector2[]> UnpackStrokes(Vector2[] flattened, int[] lengths)
        {
            var result = new List<Vector2[]>(lengths.Length);
            int cursor = 0;

            for (int i = 0; i < lengths.Length; i++)
            {
                int len = Mathf.Max(0, lengths[i]);
                if (cursor + len > flattened.Length || len < 2)
                {
                    cursor += len;
                    continue;
                }

                var stroke = new Vector2[len];
                Array.Copy(flattened, cursor, stroke, 0, len);
                result.Add(stroke);
                cursor += len;
            }

            return result;
        }
    }
}
