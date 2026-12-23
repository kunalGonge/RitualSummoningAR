using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Event Channel broadcasting validated transitions from <see cref="RitualStateMachine"/>.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_RitualStateChanged",
        menuName = "Ritual Summoning/Events/Ritual State Event Channel")]
    public sealed class RitualStateEventChannelSO : GameEventChannelSO<RitualStateTransition>
    {
    }
}
