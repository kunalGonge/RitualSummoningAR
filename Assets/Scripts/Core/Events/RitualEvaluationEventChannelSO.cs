using UnityEngine;

namespace RitualSummoning.Core.Events
{
    /// <summary>
    /// Event Channel raised after evaluating player strokes prior to starting the cascade sequence.
    /// </summary>
    [CreateAssetMenu(
        fileName = "Event_RitualEvaluated",
        menuName = "Ritual Summoning/Events/Ritual Evaluation Event Channel")]
    public sealed class RitualEvaluationEventChannelSO : GameEventChannelSO<RitualEvaluationResult>
    {
    }
}
