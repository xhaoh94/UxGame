using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ux
{
    /// <summary>
    /// 嵌套滚动仲裁：一次手势只判定一次，判定后把 pointerDrag 重定向到获胜的 ScrollRect。
    /// 之所以不采用“内层代理转发”，是因为父列表滚动时内层 Item 会被虚拟列表回收/禁用；
    /// 重定向后 EventSystem 直接驱动获胜者，内层失活不会中断拖拽，也不会漏掉 OnEndDrag。
    /// </summary>
    public partial class UIVirtualListScrollRect
    {
        private enum DragOwner
        {
            None = 0,
            Undecided = 1,
            Self = 2,
            Ancestor = 3,
        }

        private const int MaxAncestorDepth = 16;
        private const float SizeEpsilon = 0.5f;

        // 嵌套配置由列表组件统一写入；ScrollRect 自身不再暴露 Inspector 入口，避免重复配置。
        [HideInInspector] [SerializeField] private bool _enableNestedScroll = true;
        [HideInInspector] [SerializeField] private bool _allowEdgeHandoff;

        private readonly List<ScrollRect> _ancestorScrolls = new();
        private Transform _ancestorCacheRoot;
        private bool _ancestorCacheDirty = true;

        private DragOwner _dragOwner = DragOwner.Undecided;
        private ScrollRect _dragOwnerScroll;
        private bool _gestureActive;
        private bool _interruptedNotified;
        private int _gesturePointerId;
        private Vector2 _gestureStartPosition;
        private Vector2 _previousDragPosition;
        // 本次手势的主轴：true=横向，false=纵向。判定后固定，边界接力沿用同一方向。
        private bool _gestureHorizontal;

        /// <summary>嵌套滚动开关；关闭后不查父链、不重定向 pointerDrag。</summary>
        public bool EnableNestedScroll
        {
            get => _enableNestedScroll;
            set => _enableNestedScroll = value;
        }

        /// <summary>开启后当前层滚到边界时，把剩余手势交给父链上最近的可拖同方向层。</summary>
        public bool AllowEdgeHandoff
        {
            get => _allowEdgeHandoff;
            set => _allowEdgeHandoff = value;
        }

        private bool NestedRoutingEnabled => _enableNestedScroll;

        private void BeginGesture(PointerEventData eventData)
        {
            _gestureActive = true;
            _gesturePointerId = eventData.pointerId;
            // 方向从 OnBeginDrag 时刻起算：EventSystem 已经按 pixelDragThreshold 过滤过起手位移，
            // 这里不重复使用 pressPosition，避免手动调用或不同输入模块下 pressPosition 不可靠。
            _gestureStartPosition = eventData.position;
            _previousDragPosition = eventData.position;
            _gestureHorizontal = false;
            _dragOwner = DragOwner.Undecided;
            _dragOwnerScroll = null;
            _interruptedNotified = false;

            if (!NestedRoutingEnabled)
            {
                // 保持旧行为：轴都关闭时不吃事件，也不触发拖拽开始。
                if (!horizontal && !vertical || content == null)
                {
                    _dragOwner = DragOwner.None;
                    return;
                }
                _dragOwner = DragOwner.Self;
                BeginSelfDrag(eventData);
                return;
            }

            // 起手即打断所有层的自动滚动；最终归属在位移足够后判定。
            NotifyInterruptedAlongPath(null);
            TryResolveDragOwner(eventData);
        }

        /// <summary>返回 true 表示本次手势已有结论（自己/祖先/无人接管）。</summary>
        private bool TryResolveDragOwner(PointerEventData eventData)
        {
            Vector2 delta = eventData.position - _gestureStartPosition;
            bool? horizontalAxis = ResolveGestureAxis(delta);
            if (!horizontalAxis.HasValue)
                return false;

            _gestureHorizontal = horizontalAxis.Value;
            ScrollRect owner = FindDragOwner(horizontalAxis.Value);
            if (owner == null)
            {
                _dragOwner = DragOwner.None;
                _dragOwnerScroll = null;
                NotifyInterruptedAlongPath(null);
                return true;
            }

            if (ReferenceEquals(owner, this))
            {
                _dragOwner = DragOwner.Self;
                BeginSelfDrag(eventData);
                return true;
            }

            _dragOwner = DragOwner.Ancestor;
            _dragOwnerScroll = owner;
            RouteDragTo(owner, eventData, _gestureStartPosition);
            return true;
        }

        /// <summary>返回 true=横向，false=纵向，null=方向尚不明确。</summary>
        private bool? ResolveGestureAxis(Vector2 delta)
        {
            float ax = Mathf.Abs(delta.x);
            float ay = Mathf.Abs(delta.y);
            if (ax < 0.001f && ay < 0.001f)
                return null;
            return ax >= ay;
        }

        /// <summary>从自身开始沿父链找第一个方向匹配且内容可拖的 ScrollRect。</summary>
        private ScrollRect FindDragOwner(bool horizontalAxis)
        {
            if (CanDragAlong(this, horizontalAxis))
                return this;

            EnsureAncestorCache();
            for (int i = 0; i < _ancestorScrolls.Count; i++)
            {
                ScrollRect candidate = _ancestorScrolls[i];
                if (CanDragAlong(candidate, horizontalAxis))
                    return candidate;
            }
            return null;
        }

        /// <summary>
        /// 可拖 = 轴开启且内容尺寸大于视口。只看“能不能拖”，不看是否已到边界：
        /// 到边界仍归当前层（Clamped 停住 / Elastic 回弹），不把剩余手势让给父层。
        /// </summary>
        private static bool CanDragAlong(ScrollRect scroll, bool horizontalAxis)
        {
            if (scroll == null || !scroll.isActiveAndEnabled || scroll.content == null || scroll.viewport == null)
                return false;

            Rect contentRect = scroll.content.rect;
            Rect viewportRect = scroll.viewport.rect;
            if (horizontalAxis)
                return scroll.horizontal && contentRect.width > viewportRect.width + SizeEpsilon;
            return scroll.vertical && contentRect.height > viewportRect.height + SizeEpsilon;
        }

        /// <summary>
        /// 沿父链找下一个可拖的同方向层，用于边界接力。方向不同或内容不足的层会跳过。
        /// </summary>
        private ScrollRect FindNextHandoffOwner(bool horizontal)
        {
            EnsureAncestorCache();
            for (int i = 0; i < _ancestorScrolls.Count; i++)
            {
                ScrollRect candidate = _ancestorScrolls[i];
                if (CanDragAlong(candidate, horizontal))
                    return candidate;
            }
            return null;
        }

        /// <summary>
        /// 自身已到边界时把剩余手势交给父链。判定依据：本帧有拖动位移，但 base.OnDrag 后
        /// 主轴位置没有变化（被 Clamped 夹住）。Elastic 回弹期间位置仍在变，不触发接力。
        /// </summary>
        private void TryDragWithEdgeHandoff(PointerEventData eventData, Vector2 frameDelta)
        {
            if (content == null)
            {
                base.OnDrag(eventData);
                return;
            }

            Vector2 before = content.anchoredPosition;
            base.OnDrag(eventData);
            Vector2 moved = content.anchoredPosition - before;

            bool horizontal = _gestureHorizontal;
            float movedMain = horizontal ? Mathf.Abs(moved.x) : Mathf.Abs(moved.y);
            if (movedMain > 0.01f)
                return;

            float frameMain = horizontal ? Mathf.Abs(frameDelta.x) : Mathf.Abs(frameDelta.y);
            if (frameMain < 0.001f)
                return;

            ScrollRect next = FindNextHandoffOwner(horizontal);
            if (next == null)
                return;

            // 当前层不触发正常 DragEnded（起手时已通过 DragInterrupted 取消自动滚动），
            // 避免轮播在父层滚动期间又排队吸附。
            base.OnEndDrag(eventData);
            _dragging = false;
            NotifyInterrupted();
            _dragOwner = DragOwner.Ancestor;
            _dragOwnerScroll = next;
            // 接力从当前指针位置起算，父层不会把当前层已经消费过的位移再跳一遍。
            RouteDragTo(next, eventData, eventData.position);
        }

        private void RouteDragTo(ScrollRect target, PointerEventData eventData, Vector2 startPosition)
        {
            // 先打断自身和中间被跳过层的自动滚动；目标层的拖拽开始事件由 BeginDragFromChild 触发。
            NotifyInterruptedAlongPath(target);
            // 关键：把后续 drag/endDrag 直接交给获胜者，内层之后被回收也不影响父层拖拽。
            eventData.pointerDrag = target.gameObject;
            Vector2 currentPosition = eventData.position;
            if (target is UIVirtualListScrollRect nested)
            {
                // 把子层的手势起点和方向交给父层：初始路由用整个手势起点，边界接力用接力时刻的位置。
                nested._gestureStartPosition = startPosition;
                nested._gestureHorizontal = _gestureHorizontal;
                nested.BeginDragFromChild(eventData);
            }
            else
            {
                eventData.position = startPosition;
                try
                {
                    target.OnBeginDrag(eventData);
                }
                finally
                {
                    eventData.position = currentPosition;
                }
            }
            StopMovement();
        }

        /// <summary>
        /// 由子层在方向仲裁后调用：父层直接接管本次手势，不再做二次仲裁。
        /// 业务层不要主动调用。
        /// </summary>
        public void BeginDragFromChild(PointerEventData eventData)
        {
            if (!IsActive() || content == null)
                return;
            _gestureActive = true;
            _gesturePointerId = eventData.pointerId;
            _previousDragPosition = eventData.position;
            _dragOwner = DragOwner.Self;
            _dragOwnerScroll = null;
            BeginSelfDrag(eventData);
        }

        private void BeginSelfDrag(PointerEventData eventData)
        {
            _dragOwner = DragOwner.Self;
            // base.OnBeginDrag 会按 eventData.position 记录拖拽起点。
            // 临时把位置改回手势起点，第一次 base.OnDrag 才能一次补齐判定前的位移，
            // 不会出现“起手丢一截”的顿挫。
            Vector2 currentPosition = eventData.position;
            eventData.position = _gestureStartPosition;
            try
            {
                base.OnBeginDrag(eventData);
            }
            finally
            {
                eventData.position = currentPosition;
            }
            _dragging = true;
            _previousSamplePosition = content.anchoredPosition;
            UpdatePrevData();
            DragStarted?.Invoke();
        }

        private void EndSelfDrag(PointerEventData eventData)
        {
            base.OnEndDrag(eventData);
            if (!_dragging)
                return;
            _dragging = false;
            DragEnded?.Invoke();
        }

        private void ResetGesture()
        {
            _gestureActive = false;
            _interruptedNotified = false;
            _dragOwner = DragOwner.Undecided;
            _dragOwnerScroll = null;
        }

        private void NotifyInterrupted()
        {
            if (_interruptedNotified)
                return;
            _interruptedNotified = true;
            DragInterrupted?.Invoke();
        }

        /// <summary>通知自身到 stopAt（不含）之间的所有虚拟列表：手势已打断，取消自动滚动。</summary>
        private void NotifyInterruptedAlongPath(ScrollRect stopAt)
        {
            NotifyInterrupted();
            EnsureAncestorCache();
            for (int i = 0; i < _ancestorScrolls.Count; i++)
            {
                ScrollRect scroll = _ancestorScrolls[i];
                if (ReferenceEquals(scroll, stopAt))
                    break;
                if (scroll is UIVirtualListScrollRect nested)
                    nested.NotifyInterrupted();
            }
        }

        private void StopAncestorMovement()
        {
            EnsureAncestorCache();
            for (int i = 0; i < _ancestorScrolls.Count; i++)
                _ancestorScrolls[i].StopMovement();
        }

        private void EnsureAncestorCache()
        {
            Transform root = transform.parent;
            if (!_ancestorCacheDirty && _ancestorCacheRoot == root)
                return;

            _ancestorCacheRoot = root;
            _ancestorCacheDirty = false;
            _ancestorScrolls.Clear();
            Transform current = root;
            int depth = 0;
            while (current != null && depth++ < MaxAncestorDepth)
            {
                ScrollRect scroll = current.GetComponent<ScrollRect>();
                if (scroll != null && !ReferenceEquals(scroll, this))
                    _ancestorScrolls.Add(scroll);
                current = current.parent;
            }
        }

        private void OnTransformParentChanged()
        {
            _ancestorCacheDirty = true;
        }

        private void OnValidate()
        {
            if (_allowEdgeHandoff && movementType != ScrollRect.MovementType.Clamped)
            {
                Debug.LogError($"边界接力只在 Movement Type = Clamped 时生效；当前为 {movementType}。" +
                               "请改为 Clamped，或关闭边界接力。", this);
            }
        }
    }
}