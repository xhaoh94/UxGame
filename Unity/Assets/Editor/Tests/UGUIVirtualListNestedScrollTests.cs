using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Ux.Editor.Tests
{
    /// <summary>
    /// 嵌套滚动仲裁的 EditMode 测试。直接用假 PointerEventData 调 OnBeginDrag/OnDrag，
    /// 模拟 EventSystem 已把 pointerDrag 指向命中的内层 ScrollRect。
    /// </summary>
    public sealed class UGUIVirtualListNestedScrollTests
    {
        [Test]
        public void InnerVerticalDragStaysOnInner()
        {
            using var f = new Fixture(outerHorizontal: true, innerVerticalContent: 600f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag, "方向匹配时应由内层独占");
            Assert.Greater(Mathf.Abs(f.Inner.Content.anchoredPosition.y), 0.01f, "内层内容应滚动");
            Assert.AreEqual(Vector2.zero, f.Outer.Content.anchoredPosition, "外层不应滚动");
        }

        [Test]
        public void DirectionMismatchRoutesToHorizontalOuter()
        {
            using var f = new Fixture(outerHorizontal: true, innerVerticalContent: 600f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(40, 100);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "横向手势应重定向到可横向滚动的外层");
            Assert.Greater(Mathf.Abs(f.Outer.Content.anchoredPosition.x), 0.01f, "外层应滚动");
            Assert.AreEqual(0f, f.Inner.Content.anchoredPosition.x, 0.01f, "内层不应横向移动");
        }

        [Test]
        public void ContentFitsInnerRoutesToOuter()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 200f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "内层内容不足时应让给外层");
            Assert.Greater(Mathf.Abs(f.Outer.Content.anchoredPosition.y), 0.01f, "外层应滚动");
        }

        [Test]
        public void InnerAtEdgeStillKeepsGesture()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            // 先把内层夹到合法边界，再继续朝越界方向拖。
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag, "到边界仍归内层，不接力给外层");
            Assert.AreEqual(Vector2.zero, f.Outer.Content.anchoredPosition, "外层不应滚动");
        }

        [Test]
        public void RoutedGestureDoesNotSwitchBack()
        {
            using var f = new Fixture(outerHorizontal: true, innerVerticalContent: 600f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(40, 100);
            f.Inner.Scroll.OnDrag(pointer);
            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag);

            // 切回竖向继续拖：EventSystem 只会把事件发给外层，内层不会再被调用。
            pointer.position = new Vector2(40, 40);
            f.Outer.Scroll.OnDrag(pointer);
            // 即使旧内层被误调，也只能防御性转发，不能改判。
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "本次手势锁定后不能切回内层");
        }

        [Test]
        public void ThreeLevelsSkipUndraggableMiddle()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 200f);
            // 在 Inner 与 Outer 之间插一层内容不足的 Middle。
            var middle = new NestedNode("Middle", f.Outer.Content, new Vector2(350, 350),
                new Vector2(350, 200), horizontal: false, vertical: true);
            f.Inner.Scroll.transform.SetParent(middle.Content, false);

            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "应跳过不可拖的中间层，直接给最近的可拖祖先");
        }

        [Test]
        public void NoCandidateKeepsEventWithoutScrolling()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 200f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(40, 100);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag, "无人可接时不应重定向");
            Assert.AreEqual(Vector2.zero, f.Outer.Content.anchoredPosition, "外层方向不匹配，不应滚动");
        }

        [Test]
        public void EdgeHandoffDisabledStopsAtBoundary()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag, "默认关闭时到边界仍归内层");
            Assert.AreEqual(Vector2.zero, f.Outer.Content.anchoredPosition, "外层不应滚动");
        }

        [Test]
        public void ElasticModeDoesNotHandoffAtBoundary()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            f.Inner.Scroll.AllowEdgeHandoff = true;
            f.Inner.Scroll.movementType = ScrollRect.MovementType.Elastic;
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);

            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag,
                "Elastic 会继续回弹位移，不触发边界接力");
        }

        [Test]
        public void EdgeHandoffEnabledRoutesToSameDirectionOuter()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            f.Inner.Scroll.AllowEdgeHandoff = true;
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "开启后到边界应接力给同方向外层");

            // 模拟下一帧，EventSystem 现在会把 drag 发给外层。
            pointer.position = new Vector2(100, 10);
            f.Outer.Scroll.OnDrag(pointer);
            Assert.Greater(Mathf.Abs(f.Outer.Content.anchoredPosition.y), 0.01f, "接力后外层应继续滚动");
        }

        [Test]
        public void EdgeHandoffDoesNotFireBeforeBoundary()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            f.Inner.Scroll.AllowEdgeHandoff = true;
            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Inner.Scroll.gameObject, pointer.pointerDrag, "内层还有余量时不应提前接力");
            Assert.Greater(Mathf.Abs(f.Inner.Content.anchoredPosition.y), 0.01f, "内层应正常滚动");
            Assert.AreEqual(Vector2.zero, f.Outer.Content.anchoredPosition, "外层不应滚动");
        }

        [Test]
        public void EdgeHandoffSkipsDifferentDirectionAncestor()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            var middle = new NestedNode("Middle", f.Outer.Content, new Vector2(350, 350),
                new Vector2(1000, 350), horizontal: true, vertical: false);
            f.Inner.Scroll.transform.SetParent(middle.Content, false);
            f.Inner.Scroll.AllowEdgeHandoff = true;
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);

            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);

            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "应跳过方向不同的中间层，接力给同方向外层");
        }

        [Test]
        public void EdgeHandoffChainsThroughMultipleLevels()
        {
            using var f = new Fixture(outerHorizontal: false, innerVerticalContent: 600f);
            var middle = new NestedNode("Middle", f.Outer.Content, new Vector2(350, 350),
                new Vector2(350, 600), horizontal: false, vertical: true);
            f.Inner.Scroll.transform.SetParent(middle.Content, false);
            f.Inner.Scroll.AllowEdgeHandoff = true;
            middle.Scroll.AllowEdgeHandoff = true;
            f.Inner.Content.anchoredPosition = new Vector2(0, -150f);
            // 提前把中间层放到边界，让 BeginDragFromChild 记录正确的拖拽起点。
            middle.Content.anchoredPosition = new Vector2(0, -125f);

            var pointer = f.BeginInnerDrag(new Vector2(100, 100));
            pointer.position = new Vector2(100, 40);
            f.Inner.Scroll.OnDrag(pointer);
            Assert.AreSame(middle.Scroll.gameObject, pointer.pointerDrag, "第一段应接力到中间层");

            pointer.position = new Vector2(100, 10);
            middle.Scroll.OnDrag(pointer);
            Assert.AreSame(f.Outer.Scroll.gameObject, pointer.pointerDrag, "中间层到边界后应继续接力到外层");
        }

        private sealed class Fixture : System.IDisposable
        {
            public readonly GameObject Root;
            public readonly GameObject EventSystemObject;
            public readonly NestedNode Outer;
            public readonly NestedNode Inner;

            public Fixture(bool outerHorizontal, float innerVerticalContent)
            {
                Root = new GameObject("Nested scroll test", typeof(RectTransform));
                EventSystemObject = new GameObject("Nested scroll EventSystem", typeof(EventSystem));
                Outer = new NestedNode("Outer", Root.transform, new Vector2(400, 400),
                    new Vector2(outerHorizontal ? 1000 : 400, 1000),
                    horizontal: outerHorizontal, vertical: true);
                Inner = new NestedNode("Inner", Outer.Content, new Vector2(300, 300),
                    new Vector2(300, innerVerticalContent), horizontal: false, vertical: true);
            }

            public PointerEventData BeginInnerDrag(Vector2 position)
            {
                var pointer = new PointerEventData(EventSystemObject.GetComponent<EventSystem>())
                {
                    button = PointerEventData.InputButton.Left,
                    pointerId = 0,
                    position = position,
                    pointerDrag = Inner.Scroll.gameObject
                };
                Inner.Scroll.OnBeginDrag(pointer);
                return pointer;
            }

            public void Dispose()
            {
                UnityEngine.Object.DestroyImmediate(EventSystemObject);
                UnityEngine.Object.DestroyImmediate(Root);
            }
        }

        private sealed class NestedNode
        {
            public readonly UIVirtualListScrollRect Scroll;
            public readonly RectTransform Content;

            public NestedNode(string name, Transform parent, Vector2 viewportSize, Vector2 contentSize,
                bool horizontal, bool vertical)
            {
                var go = new GameObject(name, typeof(RectTransform), typeof(UIVirtualListScrollRect));
                go.transform.SetParent(parent, false);
                var rect = (RectTransform)go.transform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
                rect.sizeDelta = viewportSize;

                var viewport = new GameObject("Viewport", typeof(RectTransform));
                viewport.transform.SetParent(go.transform, false);
                var viewportRect = (RectTransform)viewport.transform;
                viewportRect.sizeDelta = viewportSize;

                var content = new GameObject("Content", typeof(RectTransform));
                content.transform.SetParent(viewport.transform, false);
                var contentRect = (RectTransform)content.transform;
                contentRect.sizeDelta = contentSize;

                Scroll = go.GetComponent<UIVirtualListScrollRect>();
                Scroll.viewport = viewportRect;
                Scroll.content = contentRect;
                Scroll.horizontal = horizontal;
                Scroll.vertical = vertical;
                Scroll.movementType = ScrollRect.MovementType.Clamped;
                Content = contentRect;
            }
        }
    }
}