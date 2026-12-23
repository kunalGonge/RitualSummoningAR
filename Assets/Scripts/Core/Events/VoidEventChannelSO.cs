using System;
using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Parameterless Event Channel for high-level lifecycle signals (e.g., ClearFloor, CardDismissed).
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_Void",
        menuName = "Ritual Summoning/Events/Void Event Channel")]
    public sealed class VoidEventChannelSO : EventChannelBaseSO
    {
        public event Action OnEventRaised;

        public void RaiseEvent()
        {
            OnEventRaised?.Invoke();
        }

        public override void ClearAllListeners()
        {
            OnEventRaised = null;
        }
    }
}
