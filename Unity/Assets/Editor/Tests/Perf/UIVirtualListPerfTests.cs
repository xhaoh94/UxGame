using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.PerformanceTesting;
using UnityEngine;
using UnityEngine.UI;

namespace Ux.Editor.Tests.Perf
{
    /// <summary>
    /// 性能回归：CLI 跑法见 README 或 Test Runner 的 Performance 分类。
    /// 只用小场景测本次改动的关键路径，数值用于同机前后对比，不是绝对性能承诺。
    /// </summary>
    [Explicit("性能测试，手动/CI 运行")]
    public sealed class UIVirtualListPerfTests
    {
        private const int DataCount = 100000;
        private const int SelectedCount = 10;

        [Test, Performance]
        public void SelectionKeyInsertRemove()
        {
            using var f = new SelectionFixture(useKeySelector: true);
            f.Select(SelectedCount);

            Measure.Method(() =>
                {
                    f.List.InsertData(0, new Row("perf-insert"));
                    f.List.RemoveAt(0);
                })
                .WarmupCount(5)
                .MeasurementCount(20)
                .IterationsPerMeasurement(1)
                .GC()
                .Run();
        }

        [Test, Performance]
        public void SelectionIndexInsertRemoveBaseline()
        {
            using var f = new SelectionFixture(useKeySelector: false);
            f.Select(SelectedCount);

            Measure.Method(() =>
                {
                    f.List.InsertData(0, new Row("perf-insert"));
                    f.List.RemoveAt(0);
                })
                .WarmupCount(5)
                .MeasurementCount(20)
                .IterationsPerMeasurement(1)
                .GC()
                .Run();
        }

        [Test, Performance]
        public void SelectionLegacyKeyRescanBaseline()
        {
            using var f = new SelectionFixture(useKeySelector: false);
            var keys = new List<string>(SelectedCount);
            for (int i = 0; i < SelectedCount; i++)
                keys.Add(((Row)f.List.GetData(i * (DataCount / SelectedCount))).Id);

            // 旧实现：每个选中 key 都从 0 扫到末尾。只作为对比基线，不参与生产路径。
            Measure.Method(() =>
                {
                    foreach (var key in keys)
                    {
                        for (int i = 0; i < DataCount; i++)
                        {
                            var data = f.List.GetData(i);
                            if (data != null && string.Equals(((Row)data).Id, key, StringComparison.Ordinal))
                                break;
                        }
                    }
                })
                .WarmupCount(2)
                .MeasurementCount(10)
                .IterationsPerMeasurement(1)
                .Run();
        }

        [Test, Performance]
        public void InsertDatasGetRangeVsSegment()
        {
            using var f = new SelectionFixture(useKeySelector: false);
            var source = new List<Row>(1000);
            for (int i = 0; i < 1000; i++) source.Add(new Row("ab-" + i));

            Measure.Method(() => f.List.InsertDatas(0, source.GetRange(0, source.Count)))
                .SampleGroup("GetRange")
                .CleanUp(() => f.List.RemoveRange(0, source.Count))
                .WarmupCount(3)
                .MeasurementCount(10)
                .IterationsPerMeasurement(1)
                .GC()
                .Run();

            Measure.Method(() => f.List.InsertDatas(0, source, 0, source.Count))
                .SampleGroup("Segment")
                .CleanUp(() => f.List.RemoveRange(0, source.Count))
                .WarmupCount(3)
                .MeasurementCount(10)
                .IterationsPerMeasurement(1)
                .GC()
                .Run();
        }

        [Test, Performance]
        public void InsertDatasSegmentAllocation()
        {
            using var f = new SelectionFixture(useKeySelector: false);
            var source = new List<Row>(1000);
            for (int i = 0; i < 1000; i++) source.Add(new Row("segment-" + i));

            Measure.Method(() => f.List.InsertDatas(0, source, 0, source.Count))
                .SetUp(() => { })
                .CleanUp(() => f.List.RemoveRange(0, 1000))
                .WarmupCount(3)
                .MeasurementCount(10)
                .IterationsPerMeasurement(1)
                .GC()
                .Run();
        }

        [Test, Performance]
        public void RelationLayoutConflictCachedVsFresh()
        {
            using var f = new RelationFixture();

            Measure.Method(() =>
                    UIRelationCore.DescribeLayoutConflict(f.Self, f.Item, f.Ignorer, f.Group))
                .SampleGroup("Cached")
                .WarmupCount(10)
                .MeasurementCount(20)
                .IterationsPerMeasurement(100)
                .Run();

            Measure.Method(() => UIRelationCore.DescribeLayoutConflict(f.Self, f.Item))
                .SampleGroup("Fresh")
                .WarmupCount(10)
                .MeasurementCount(20)
                .IterationsPerMeasurement(100)
                .Run();
        }

        private sealed class Row
        {
            public readonly string Id;
            public Row(string id) => Id = id;
        }

        private sealed class SelectionFixture : IDisposable, IUIVirtualListItemFactory
        {
            public readonly UIVirtualList List;
            public readonly UIVirtualSelection Selection;
            private readonly GameObject _root;

            public SelectionFixture(bool useKeySelector)
            {
                _root = new GameObject("Perf selection", typeof(RectTransform), typeof(UIVirtualListScrollRect));
                var scroll = _root.GetComponent<ScrollRect>();
                var viewport = new GameObject("Viewport", typeof(RectTransform));
                viewport.transform.SetParent(_root.transform, false);
                var viewportRect = (RectTransform)viewport.transform;
                viewportRect.sizeDelta = new Vector2(300, 300);
                scroll.viewport = viewportRect;
                var content = new GameObject("Content", typeof(RectTransform));
                content.transform.SetParent(viewport.transform, false);
                scroll.content = (RectTransform)content.transform;
                scroll.vertical = true;
                scroll.horizontal = false;
                scroll.movementType = ScrollRect.MovementType.Clamped;

                var rows = new List<Row>(DataCount);
                for (int i = 0; i < DataCount; i++) rows.Add(new Row("row-" + i));
                List = new UIVirtualList(scroll,
                    new UIFlowLayout(UIVirtualListAxis.Vertical, new Vector2(100, 50)),
                    this);
                List.SetDatas(rows);
                Selection = new UIVirtualSelection(List, UIVirtualSelectionMode.Multiple);
                if (useKeySelector) Selection.KeySelector = data => ((Row)data).Id;
            }

            public void Select(int count)
            {
                for (int i = 0; i < count; i++)
                    Selection.Select(i * (DataCount / count));
            }

            public int GetItemType(int index, object data) => 0;

            public IUIVirtualListItem Create(int itemType, Transform parent)
            {
                var go = new GameObject("Perf item", typeof(RectTransform));
                go.transform.SetParent(parent, false);
                return new PerfItem(go);
            }

            public void Destroy(IUIVirtualListItem item) =>
                UnityEngine.Object.DestroyImmediate(item.GameObject);

            public void Dispose()
            {
                Selection.Dispose();
                List.Dispose();
                UnityEngine.Object.DestroyImmediate(_root);
            }
        }

        private sealed class RelationFixture : IDisposable
        {
            public readonly RectTransform Self;
            public readonly UIRelationItem Item;
            public readonly ILayoutIgnorer Ignorer;
            public readonly LayoutGroup Group;
            private readonly GameObject _root;

            public RelationFixture()
            {
                _root = new GameObject("Perf relation", typeof(RectTransform));
                var panel = new GameObject("Panel", typeof(RectTransform));
                panel.transform.SetParent(_root.transform, false);
                ((RectTransform)panel.transform).sizeDelta = new Vector2(400, 300);
                Group = panel.AddComponent<HorizontalLayoutGroup>();
                ((HorizontalLayoutGroup)Group).childControlWidth = true;
                ((HorizontalLayoutGroup)Group).childControlHeight = false;

                var self = new GameObject("Self", typeof(RectTransform));
                self.transform.SetParent(panel.transform, false);
                Self = (RectTransform)self.transform;
                Ignorer = Self.GetComponent<ILayoutIgnorer>();

                var target = new GameObject("Target", typeof(RectTransform));
                target.transform.SetParent(_root.transform, false);
                Item = new UIRelationItem
                {
                    Target = (RectTransform)target.transform,
                    // HorizontalLayoutGroup 不控制高度：这条关联不冲突，测量不会走字符串分配分支。
                    FollowHeight = true,
                    Links = Array.Empty<UIRelationLink>(),
                };
            }

            public void Dispose() => UnityEngine.Object.DestroyImmediate(_root);
        }

        private sealed class PerfItem : IUIVirtualListItem
        {
            public GameObject GameObject { get; }
            public RectTransform RectTransform => (RectTransform)GameObject.transform;

            public PerfItem(GameObject gameObject) => GameObject = gameObject;

            public void Bind(int index, object data) { }
            public Vector2 Measure() => RectTransform.rect.size;
            public void OnRecycle() { }
            public void SetClickHandler(Action callback) { }
        }
    }
}