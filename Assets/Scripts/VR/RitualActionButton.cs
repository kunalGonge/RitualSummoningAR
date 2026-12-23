using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

namespace RitualSummoning.VR
{
    /// <summary>
    /// Semantic action bound to an interactive 3D/World-Space VR button target.
    /// Responds cleanly to both ray-pinch/trigger hits from <see cref="RitualBrush"/>
    /// and standard XR UI clicks.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public sealed class RitualActionButton : MonoBehaviour
    {
        public enum ActionKind : byte
        {
            CustomEvent = 0,
            SubmitRitual = 1,
            ClearFloor = 2,
            NextPage = 3,
            PreviousPage = 4
        }

        [SerializeField] private ActionKind actionKind = ActionKind.CustomEvent;
        [SerializeField] private RitualBrush ritualBrush = null;
        [SerializeField] private RitualNotebook ritualNotebook = null;
        [SerializeField] private Graphic tintGraphic = null;
        [SerializeField] private Renderer tintRenderer = null;
        [SerializeField] private Color normalColor = new Color(0.16f, 0.25f, 0.42f, 1f);
        [SerializeField] private Color hoverColor = new Color(0.32f, 0.78f, 1.00f, 1f);
        [SerializeField] private UnityEvent onActivated = null;

        private MaterialPropertyBlock _propBlock;
        private bool _isHovered;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private void Awake()
        {
            _propBlock = new MaterialPropertyBlock();
            ApplyVisualColor(normalColor);

            if ((actionKind == ActionKind.SubmitRitual || actionKind == ActionKind.ClearFloor) &&
                TryGetComponent<Button>(out var uiBtn))
            {
                uiBtn.onClick.AddListener(Activate);
            }
        }

        public void Configure(
            ActionKind kind,
            RitualBrush brush,
            RitualNotebook notebook,
            Graphic uiGraphic,
            Color idleCol,
            Color hoveredCol)
        {
            actionKind = kind;
            ritualBrush = brush;
            ritualNotebook = notebook;
            tintGraphic = uiGraphic;
            normalColor = idleCol;
            hoverColor = hoveredCol;
            ApplyVisualColor(normalColor);
        }

        public void SetHovered(bool hovered)
        {
            if (_isHovered == hovered)
            {
                return;
            }

            _isHovered = hovered;
            ApplyVisualColor(hovered ? hoverColor : normalColor);
        }

        public void Activate()
        {
            switch (actionKind)
            {
                case ActionKind.SubmitRitual:
                    if (ritualBrush != null) ritualBrush.TrySubmitRitual();
                    break;
                case ActionKind.ClearFloor:
                    if (ritualBrush != null) ritualBrush.ClearDrawing();
                    break;
                case ActionKind.NextPage:
                    if (ritualNotebook != null) ritualNotebook.TurnNextPage();
                    break;
                case ActionKind.PreviousPage:
                    if (ritualNotebook != null) ritualNotebook.TurnPreviousPage();
                    break;
            }

            onActivated?.Invoke();
        }

        private void ApplyVisualColor(Color color)
        {
            if (tintGraphic != null)
            {
                tintGraphic.color = color;
            }

            if (tintRenderer != null)
            {
                if (_propBlock == null) _propBlock = new MaterialPropertyBlock();
                _propBlock.Clear();
                _propBlock.SetColor(BaseColorId, color);
                _propBlock.SetColor(ColorId, color);
                tintRenderer.SetPropertyBlock(_propBlock);
            }
        }
    }
}
