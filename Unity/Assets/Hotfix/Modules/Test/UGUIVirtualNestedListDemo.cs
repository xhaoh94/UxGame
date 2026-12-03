using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Ux.UI
{
    /// <summary>
    /// 嵌套虚拟列表示例的数据源：外层竖向列表，Item 内嵌横向/竖向/内容不足三种内层列表。
    /// 布局、模板与滚动组件由 UxGame/工具/UI/虚拟列表/Create UI Nested VirtualList Demo 生成。
    /// </summary>
    public sealed class UGUIVirtualNestedListDemo : MonoBehaviour
    {
        [SerializeField] private UIVirtualListComponent _outerList;
        [Min(1)] [SerializeField] private int _outerCount = 60;

        private readonly List<object> _innerBuffer = new();

        private void Start()
        {
            if (_outerList == null)
            {
                Debug.LogError("请先执行 UxGame/工具/UI/虚拟列表/Create UI Nested VirtualList Demo 配置嵌套示例。", this);
                return;
            }

            _outerList.ItemTypeProvider = (index, data) => ((NestedRow)data).Kind;
            _outerList.ItemRenderer = BindOuterItem;

            var rows = new List<NestedRow>(_outerCount);
            for (int i = 0; i < _outerCount; i++)
                rows.Add(new NestedRow { Index = i, Kind = i % 3 });
            _outerList.SetDatas(rows);
        }

        private void BindOuterItem(int index, object data, GameObject item)
        {
            var row = (NestedRow)data;
            var title = item.transform.Find("Title");
            if (title != null)
            {
                var titleText = title.GetComponent<Text>();
                if (titleText != null)
                    titleText.text = $"外层 Item {row.Index} · {Describe(row.Kind)}";
            }

            var inner = item.GetComponentInChildren<UIVirtualListComponent>(true);
            if (inner == null)
                return;

            inner.ItemRenderer = BindInnerItem;
            // 横向/竖向内层给足内容；短列表只给 2 项，让内层因内容不足关闭滚动轴，验证让渡给外层。
            int count = row.Kind == NestedRow.ShortKind ? 2 : 14;
            _innerBuffer.Clear();
            for (int i = 0; i < count; i++)
                _innerBuffer.Add(new InnerRow { ParentIndex = row.Index, Index = i });
            inner.SetDatas(_innerBuffer, 0);
        }

        private static void BindInnerItem(int index, object data, GameObject item)
        {
            var row = (InnerRow)data;
            var text = item.GetComponentInChildren<Text>(true);
            if (text != null)
                text.text = $"内 {row.Index}";
            item.name = $"Inner Item [{index}] parent={row.ParentIndex}";
        }

        private static string Describe(int kind) => kind switch
        {
            NestedRow.HorizontalKind => "内层横向：横拖滚内层，竖拖滚外层",
            NestedRow.VerticalKind => "内层竖向：竖拖滚内层",
            _ => "内层内容不足：竖拖滚外层"
        };

        private sealed class NestedRow
        {
            public const int HorizontalKind = 0;
            public const int VerticalKind = 1;
            public const int ShortKind = 2;
            public int Index;
            public int Kind;
        }

        private sealed class InnerRow
        {
            public int ParentIndex;
            public int Index;
        }
    }
}