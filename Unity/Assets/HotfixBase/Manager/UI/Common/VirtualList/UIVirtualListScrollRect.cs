using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ux
{
    /// <summary>
    /// 可选的 ScrollRect 适配器：布局补偿同步更新拖拽起点，并排除补偿产生的伪速度。
    /// 支持嵌套滚动：按起手方向把整段手势交给自身或最近的可滚祖先，判定后不再改判。
    /// 不修改 Unity 包源码、不反射私有字段。
    /// </summary>
    [AddComponentMenu("Ux/UI/UI Virtual List Scroll Rect")]
    public partial class UIVirtualListScrollRect : ScrollRect
    {
        public event Action DragStarted;
        public event Action DragEnded;

        /// <summary>
        /// 手势被嵌套仲裁打断（让给祖先或无人接管）时触发。
        /// 只用于取消自动滚动，不表示用户开始滚动本列表；不会配对触发 DragEnded。
        /// </summary>
        public event Action DragInterrupted;

        private bool _dragging;
        private Vector2 _previousSamplePosition;

        public override void OnInitializePotentialDrag(PointerEventData eventData)
        {
            base.OnInitializePotentialDrag(eventData);
            if (eventData.button != PointerEventData.InputButton.Left || !NestedRoutingEnabled)
                return;

            // EventSystem 只把 initializePotentialDrag 发给命中的最近一层，
            // 祖先的惯性必须手动停，否则按住内层时外层还在滑。
            StopAncestorMovement();
        }

        public override void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left)
                return;
            if (!IsActive())
            {
                _dragOwner = DragOwner.None;
                return;
            }
            BeginGesture(eventData);
        }

        public override void OnDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !_gestureActive ||
                eventData.pointerId != _gesturePointerId)
                return;

            Vector2 frameDelta = eventData.position - _previousDragPosition;
            _previousDragPosition = eventData.position;

            if (_dragOwner == DragOwner.Undecided && !TryResolveDragOwner(eventData))
                return;

            if (_dragOwner == DragOwner.Self)
            {
                if (_allowEdgeHandoff && NestedRoutingEnabled)
                    TryDragWithEdgeHandoff(eventData, frameDelta);
                else
                    base.OnDrag(eventData);
            }
            else if (_dragOwner == DragOwner.Ancestor && _dragOwnerScroll != null)
                _dragOwnerScroll.OnDrag(eventData); // 正常收不到，防御性转发
        }

        public override void OnEndDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !_gestureActive ||
                eventData.pointerId != _gesturePointerId)
                return;

            if (_dragOwner == DragOwner.Self)
                EndSelfDrag(eventData);
            else if (_dragOwner == DragOwner.Ancestor && _dragOwnerScroll != null)
                _dragOwnerScroll.OnEndDrag(eventData); // 正常收不到，防御性转发
            else if (_dragOwner == DragOwner.Undecided && content != null && (horizontal || vertical))
            {
                // 未产生足够位移就结束（或测试/输入模块直接配对调用）：
                // 保持旧的 Started/Ended 成对语义，轮播吸附等依赖结束通知的逻辑仍能工作。
                BeginSelfDrag(eventData);
                EndSelfDrag(eventData);
            }

            ResetGesture();
        }

        /// <summary>只移动布局参考系，不停止现有惯性，不额外触发一次 OnDrag。</summary>
        public void ApplyLayoutShift(Vector2 shift)
        {
            if (content == null || shift == Vector2.zero)
                return;
            content.anchoredPosition += shift;
            m_ContentStartPosition += shift;
            _previousSamplePosition += shift;
            UpdateBounds();
        }

        protected override void LateUpdate()
        {
            // ScrollRect 的内部上一帧位置是私有字段。独立维护同坐标系下的采样点，
            // 使用与原版相同的速度平滑公式，避免布局重建重置内部采样点而产生伪速度。
            float delta = Time.unscaledDeltaTime;
            bool sampleDrag = _dragging && inertia && content != null && delta > 0f;
            Vector2 dragVelocity = velocity;
            if (sampleDrag)
            {
                Vector2 movement = content.anchoredPosition - _previousSamplePosition;
                dragVelocity = Vector2.Lerp(velocity, movement / delta, delta * 10f);
            }
            base.LateUpdate();
            if (sampleDrag && _dragging)
                velocity = dragVelocity;
            if (content != null)
                _previousSamplePosition = content.anchoredPosition;
        }

        protected override void OnDisable()
        {
            _dragging = false;
            _previousSamplePosition = Vector2.zero;
            ResetGesture();
            base.OnDisable();
        }
    }
}