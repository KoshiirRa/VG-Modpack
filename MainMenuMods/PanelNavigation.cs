using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MainMenuMods
{
    // Add a directional route from a vanilla button at the edge facing Mods.
    internal sealed class MenuEntry : MonoBehaviour, IMoveHandler
    {
        public Selectable Target { get; set; }
        public MoveDirection Direction { get; set; }

        public void OnMove(AxisEventData eventData)
        {
            if (eventData.moveDir == Direction && Target && Target.isActiveAndEnabled)
            {
                Target.Select();
                eventData.Use();
            }
        }
    }

    internal sealed class CancelButton : Button, ICancelHandler
    {
        public Action Cancel { get; set; }
        public Action Selected { get; set; }

        public override void OnSelect(BaseEventData eventData)
        {
            base.OnSelect(eventData);
            Selected?.Invoke();
        }

        public void OnCancel(BaseEventData eventData)
        {
            Cancel?.Invoke();
            eventData.Use();
        }
    }

    internal sealed class ScrollSelection : Selectable, ICancelHandler
    {
        public ScrollRect Scroll { get; set; }
        public Selectable Header { get; set; }
        public Action Cancel { get; set; }

        public override void OnMove(AxisEventData eventData)
        {
            if (eventData.moveDir == MoveDirection.Up || eventData.moveDir == MoveDirection.Down)
            {
                float overflow = Scroll.content.rect.height - Scroll.viewport.rect.height;
                if (eventData.moveDir == MoveDirection.Up && (overflow <= 0 || Scroll.verticalNormalizedPosition >= 0.999f))
                {
                    Header.Select();
                }
                else if (overflow > 0)
                {
                    float step = 48f / overflow;
                    if (eventData.moveDir == MoveDirection.Down)
                        step = -step;
                    Scroll.StopMovement();
                    Scroll.verticalNormalizedPosition = Mathf.Clamp01(Scroll.verticalNormalizedPosition + step);
                }
                eventData.Use();
            }
            else if (eventData.moveDir == MoveDirection.Left || eventData.moveDir == MoveDirection.Right)
            {
                Header.Select();
                eventData.Use();
            }
        }

        public void OnCancel(BaseEventData eventData)
        {
            Cancel?.Invoke();
            eventData.Use();
        }
    }
}
