using System;
using UnityEngine;
using RitualSummoning.Core.Events;

namespace RitualSummoning.Core
{
    /// <summary>
    /// Authoritative single-player ritual lifecycle state machine:
    /// <c>Idle -&gt; Drawing -&gt; Evaluating -&gt; Channeling -&gt; CardRevealed -&gt; Idle</c>.
    /// Event-driven with zero per-frame allocations in Update().
    /// </summary>
    public sealed class RitualStateMachine : MonoBehaviour
    {
        [Header("Event Channels")]
        [SerializeField] private RitualStateEventChannelSO stateChangedChannel = null;

        [Header("Diagnostics")]
        [SerializeField] private RitualState initialState = RitualState.Idle;

        /// <summary>Direct C# event invoked immediately after a valid transition commits.</summary>
        public event Action<RitualStateTransition> OnStateChanged;

        public RitualState CurrentState { get; private set; }
        public RitualState PreviousState { get; private set; }
        public float StateEnteredUnscaledTime { get; private set; }

        /// <summary>Elapsed unscaled seconds spent in <see cref="CurrentState"/>.</summary>
        public float TimeInCurrentState => Mathf.Max(0f, Time.unscaledTime - StateEnteredUnscaledTime);

        private void Awake()
        {
            CurrentState = initialState;
            PreviousState = initialState;
            StateEnteredUnscaledTime = Time.unscaledTime;
        }

        /// <summary>
        /// Checks whether transitioning from <paramref name="from"/> to <paramref name="to"/>
        /// respects the ritual flow graph.
        /// </summary>
        public static bool IsValidTransition(RitualState from, RitualState to)
        {
            if (from == to)
            {
                return false;
            }

            switch (from)
            {
                case RitualState.Idle:
                    return to == RitualState.Drawing;

                case RitualState.Drawing:
                    return to == RitualState.Evaluating || to == RitualState.Idle;

                case RitualState.Evaluating:
                    return to == RitualState.Channeling || to == RitualState.Idle;

                case RitualState.Channeling:
                    return to == RitualState.CardRevealed || to == RitualState.Idle;

                case RitualState.CardRevealed:
                    return to == RitualState.Idle;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Attempts to transition to <paramref name="nextState"/>.
        /// Returns <c>true</c> and notifies listeners on success; <c>false</c> if rejected.
        /// </summary>
        public bool TryTransitionTo(RitualState nextState)
        {
            if (!IsValidTransition(CurrentState, nextState))
            {
                return false;
            }

            CommitTransition(nextState);
            return true;
        }

        /// <summary>Convenience transition: <c>Idle -&gt; Drawing</c>.</summary>
        public bool BeginDrawing() => TryTransitionTo(RitualState.Drawing);

        /// <summary>Convenience transition: <c>Drawing -&gt; Evaluating</c>.</summary>
        public bool BeginEvaluation() => TryTransitionTo(RitualState.Evaluating);

        /// <summary>Convenience transition: <c>Evaluating -&gt; Channeling</c>.</summary>
        public bool BeginChanneling() => TryTransitionTo(RitualState.Channeling);

        /// <summary>Convenience transition: <c>Channeling -&gt; CardRevealed</c>.</summary>
        public bool RevealCard() => TryTransitionTo(RitualState.CardRevealed);

        /// <summary>Returns cleanly to <c>Idle</c> from any non-Idle state.</summary>
        public bool ResetToIdle() => TryTransitionTo(RitualState.Idle);

        /// <summary>
        /// Forces state synchronization for Phase 2/5 authoritative host replication.
        /// Avoid calling directly in local gameplay loops; prefer <see cref="TryTransitionTo"/>.
        /// </summary>
        public void ForceApplyNetworkState(RitualState authoritativeState)
        {
            if (CurrentState == authoritativeState)
            {
                return;
            }

            CommitTransition(authoritativeState);
        }

        private void CommitTransition(RitualState nextState)
        {
            PreviousState = CurrentState;
            CurrentState = nextState;
            StateEnteredUnscaledTime = Time.unscaledTime;

            var transition = new RitualStateTransition(PreviousState, CurrentState, StateEnteredUnscaledTime);
            OnStateChanged?.Invoke(transition);
            stateChangedChannel?.RaiseEvent(transition);
        }
    }
}
