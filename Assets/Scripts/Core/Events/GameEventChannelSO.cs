using System;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Generic typed Event Channel base class avoiding heap allocations when raising events.
    /// Concrete asset types subclass this with serializable struct/value payloads.
    /// </summary>
    public abstract class GameEventChannelSO<T> : EventChannelBaseSO
    {
        /// <summary>Direct C# event subscription; callers must unsubscribe in OnDisable/OnDestroy.</summary>
        public event Action<T> OnEventRaised;

        /// <summary>Broadcasts <paramref name="payload"/> to all active listeners.</summary>
        public void RaiseEvent(T payload)
        {
            OnEventRaised?.Invoke(payload);
        }

        public override void ClearAllListeners()
        {
            OnEventRaised = null;
        }
    }
}
