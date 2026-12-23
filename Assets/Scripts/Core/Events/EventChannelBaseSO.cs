using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Base ScriptableObject for decoupled Event Channels.
    /// Provides designer documentation and explicit cleanup hooks for domain-reload-disabled Play Mode.
    /// </summary>
    public abstract class EventChannelBaseSO : ScriptableObject
    {
        [SerializeField, TextArea(2, 4)]
        private string description = string.Empty;

        /// <summary>Designer notes describing event semantics and expected payload consumers.</summary>
        public string Description => description;

        /// <summary>Removes all runtime subscribers cleanly (useful during automated tests or teardown).</summary>
        public abstract void ClearAllListeners();
    }
}
