using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Event Channel raised per tier roll as CascadingSummonManager escalates from Common up to Legendary.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_TierEscalation",
        menuName = "Ritual Summoning/Events/Tier Escalation Event Channel")]
    public sealed class TierEscalationEventChannelSO : GameEventChannelSO<CascadeRollStep>
    {
    }
}
