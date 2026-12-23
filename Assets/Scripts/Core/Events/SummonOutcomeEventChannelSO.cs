using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Event Channel raised when the cascading container selects a winning summoning card.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_SummonOutcome",
        menuName = "Ritual Summoning/Events/Summon Outcome Event Channel")]
    public sealed class SummonOutcomeEventChannelSO : GameEventChannelSO<SummonOutcomeData>
    {
    }
}
