using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Event Channel raised when a normalized stroke completes capture on the ritual floor plane.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_StrokeCompleted",
        menuName = "Ritual Summoning/Events/Stroke Completed Event Channel")]
    public sealed class StrokeCompletedEventChannelSO : GameEventChannelSO<StrokeCompletedData>
    {
    }
}
