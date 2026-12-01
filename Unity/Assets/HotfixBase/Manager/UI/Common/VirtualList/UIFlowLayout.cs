using System;
using System.Collections.Generic;
using UnityEngine;

namespace Ux
{
    /// <summary>可选能力：由控制器传入视口尺寸，布局可据此改变每行/列的容量。</summary>
    public interface IUIVirtualListViewportLayout
    {
        bool SetViewportSize(Vector2 viewportSize);
    }

    /// <summary>
    /// 可选能力：内容长度不足一屏时，把整块内容在视口内居中。
    /// 偏移只在控制器确认布局收敛后通过 <see cref="RefreshCenterOffset"/> 一次性生效，
    /// 避免可变尺寸测量期间整排 Item 连续滑动。
    /// </summary>
    public interface IUIVirtualListCenterLayout
    {
        /// <summary>是否启用居中；关闭后偏移立即归零。</summary>
        bool CenterWhenContentFits { get; set; }
        /// <summary>按当前视口与内容长度重算偏移；返回是否发生变化。</summary>
        bool RefreshCenterOffset();
    }

    /// <summary>
    /// 统一的单轴流式布局。一列/行就是线性列表，多列/行按视口交叉轴空间自动换行。
    /// 固定尺寸走公式；可变尺寸缓存主轴尺寸，每行取最大高度或每列取最大宽度。
    /// </summary>
    public sealed class UIFlowLayout : IUIVirtualListLayout, IUIVirtualListViewportLayout, IUIVirtualListMutableLayout,
        IUIVirtualListCenterLayout
    {
        private readonly UIVirtualListAxis _axis;
        private readonly Vector2 _itemSize;
        private readonly bool _variableSize;
        private readonly bool _allowMultiple;
        private readonly int _maxCountPerLine;
        private readonly Vector2 _spacing;
        private readonly float _paddingStart;
        private readonly float _paddingEnd;
        private readonly List<float> _sizes;
        // 行高缓存：数据/换行变化时全量重建，单项尺寸变化时只更新所在行。
        private readonly List<float> _lineSizes;
        // 行起点缓存：只按需推进到可见位置。
        private readonly List<float> _lineStarts;
        private UIFixedGridLayout _fixedLayout;
        private int _count;
        private int _countPerLine = 1;
        private double _totalLineSize;
        // 居中偏移：由控制器在布局收敛后调用 RefreshCenterOffset 一次性写入，读取路径只做加法。
        private Vector2 _viewportSize;
        private float _mainOffset;
        private float _crossOffset;
        private bool _centerWhenContentFits;
        // 内容与视口差在半像素内时按“超出”处理，避免测量尾差导致居中状态反复横跳。
        private const float CenterEpsilon = 0.5f;

        public UIFlowLayout(UIVirtualListAxis axis, Vector2 itemSize,
            bool variableSize = false, bool allowMultiple = false, int maxCountPerLine = 0,
            Vector2 spacing = default, float paddingStart = 0f, float paddingEnd = 0f)
        {
            if (maxCountPerLine < 0)
                throw new ArgumentOutOfRangeException(nameof(maxCountPerLine));
            // 复用固定单元格的参数校验；单行同样走该快速路径，而不是另建一套算法。
            _fixedLayout = new UIFixedGridLayout(axis, itemSize, 1, spacing, paddingStart, paddingEnd);
            _axis = axis;
            _itemSize = itemSize;
            _variableSize = variableSize;
            _allowMultiple = allowMultiple;
            _maxCountPerLine = maxCountPerLine;
            _spacing = spacing;
            _paddingStart = paddingStart;
            _paddingEnd = paddingEnd;
            if (variableSize)
            {
                _sizes = new List<float>();
                _lineSizes = new List<float>();
                _lineStarts = new List<float>();
            }
        }

        public bool IsVertical => _axis == UIVirtualListAxis.Vertical;
        public bool SupportsDynamicSize => _variableSize;
        public int CountPerLine => _countPerLine;
        public float CrossSize => _fixedLayout.CrossSize;
        /// <summary>当前已应用的主轴偏移；仅供测试与诊断，外部布局计算不应依赖它。</summary>
        public float MainOffset => _mainOffset;

        public bool CenterWhenContentFits
        {
            get => _centerWhenContentFits;
            set
            {
                if (_centerWhenContentFits == value) return;
                _centerWhenContentFits = value;
                if (value) return;
                _mainOffset = 0f;
                _crossOffset = 0f;
            }
        }

        /// <summary>
        /// 重算居中偏移。只在内容确实放得下时生效：主轴按 Item 跨度（不含首尾留白）居中，
        /// 留白作为最小边距；交叉轴按整行/列的占用尺寸居中。
        /// </summary>
        public bool RefreshCenterOffset()
        {
            float main = 0f;
            float cross = 0f;
            if (_centerWhenContentFits && _count > 0)
            {
                float viewportMain = IsVertical ? _viewportSize.y : _viewportSize.x;
                float viewportCross = IsVertical ? _viewportSize.x : _viewportSize.y;
                float span = ContentLength - _paddingStart - _paddingEnd;
                if (viewportMain > 0f && span > 0f && span < viewportMain - CenterEpsilon)
                    main = Mathf.Max(0f, (viewportMain - span) * 0.5f - _paddingStart);
                if (viewportCross > 0f && CrossSize > 0f && CrossSize < viewportCross - CenterEpsilon)
                    cross = (viewportCross - CrossSize) * 0.5f;
            }
            if (Mathf.Abs(main - _mainOffset) <= 0.01f && Mathf.Abs(cross - _crossOffset) <= 0.01f)
                return false;
            _mainOffset = main;
            _crossOffset = cross;
            return true;
        }

        /// <summary>主轴间距。循环布局拼接周期时要把这段补进周期间隙，否则首尾两项会贴在一起。</summary>
        internal float MainSpacing => IsVertical ? _spacing.y : _spacing.x;
        private float DefaultMainSize => IsVertical ? _itemSize.y : _itemSize.x;

        public float ContentLength
        {
            get
            {
                if (!_variableSize)
                    return _fixedLayout.ContentLength;
                int lines = LineCount;
                if (lines <= 0) return _paddingStart + _paddingEnd;
                // 增量总长：O(1)，不再依赖任何全量遍历。
                return _paddingStart + _paddingEnd + (float)_totalLineSize + MainSpacing * (lines - 1);
            }
        }

        private int LineCount => _count <= 0 ? 0 : (_count + _countPerLine - 1) / _countPerLine;

        /// <summary>最大数量为 0 时不设上限；空间不足一项时仍保留一项，不缩放 Item。</summary>
        public static int CalculateCountPerLine(float available, float itemCrossSize, float crossSpacing,
            bool allowMultiple, int maxCountPerLine = 0)
        {
            if (itemCrossSize <= 0f || float.IsNaN(itemCrossSize) || float.IsInfinity(itemCrossSize))
                throw new ArgumentOutOfRangeException(nameof(itemCrossSize));
            if (crossSpacing < 0f || float.IsNaN(crossSpacing) || float.IsInfinity(crossSpacing))
                throw new ArgumentOutOfRangeException(nameof(crossSpacing));
            if (maxCountPerLine < 0)
                throw new ArgumentOutOfRangeException(nameof(maxCountPerLine));
            if (!allowMultiple || available <= 0f || float.IsNaN(available) || float.IsInfinity(available))
                return 1;
            double count = Math.Floor(((double)available + crossSpacing) / ((double)itemCrossSize + crossSpacing));
            int result = count >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)count);
            return maxCountPerLine > 0 ? Math.Min(result, maxCountPerLine) : result;
        }

        public bool SetViewportSize(Vector2 viewportSize)
        {
            // 居中偏移依赖视口尺寸，先记下来，等控制器在收敛点调用 RefreshCenterOffset 再生效。
            _viewportSize = viewportSize;
            int count = CalculateCountPerLine(IsVertical ? viewportSize.x : viewportSize.y,
                IsVertical ? _itemSize.x : _itemSize.y,
                IsVertical ? _spacing.x : _spacing.y, _allowMultiple, _maxCountPerLine);
            if (count == _countPerLine)
                return false;
            var layout = new UIFixedGridLayout(_axis, _itemSize, count, _spacing, _paddingStart, _paddingEnd);
            layout.SetItemCount(_count, false);
            _fixedLayout = layout;
            _countPerLine = count;
            RebuildLineMetrics();
            return true;
        }

        public void SetItemCount(int count, bool resetSizes)
        {
            _fixedLayout.SetItemCount(count, resetSizes);
            if (_variableSize)
            {
                if (resetSizes)
                    _sizes.Clear();
                if (_sizes.Count > count)
                    _sizes.RemoveRange(count, _sizes.Count - count);
                while (_sizes.Count < count)
                    _sizes.Add(DefaultMainSize);
            }
            _count = count;
            RebuildLineMetrics();
        }

        public void InsertItems(int index, int count)
        {
            if (index < 0 || index > _count)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (count < 0 || count > int.MaxValue - _count)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0)
                return;
            _fixedLayout.SetItemCount(_count + count, false);
            if (_variableSize)
            {
                if (count == 1)
                {
                    // 聊天逐条追加的常见路径：避免为单个默认尺寸分配临时数组。
                    _sizes.Insert(index, DefaultMainSize);
                }
                else
                {
                    var defaults = new float[count];
                    for (int i = 0; i < count; i++) defaults[i] = DefaultMainSize;
                    _sizes.InsertRange(index, defaults);
                }
            }
            _count += count;
            // 尾部追加只影响最后一个不完整行及其后新增行；中部插入仍需全量重建。
            if (_variableSize && index == _count - count && _count > count)
                RebuildLineMetricsFrom((_count - count) / _countPerLine);
            else
                RebuildLineMetrics();
        }

        public void RemoveItems(int index, int count)
        {
            if (index < 0 || index > _count)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (count < 0 || count > _count - index)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0)
                return;
            _fixedLayout.SetItemCount(_count - count, false);
            if (_variableSize)
                _sizes.RemoveRange(index, count);
            _count -= count;
            // 尾部删除只影响删除起点所在行及之后；中部删除仍需全量重建。
            if (_variableSize && index == _count && _count + count > 0)
                RebuildLineMetricsFrom(index / _countPerLine);
            else
                RebuildLineMetrics();
        }

        public void InvalidateItemSize(int index)
        {
            if (index < 0 || index >= _count)
                throw new ArgumentOutOfRangeException(nameof(index));
            if (_variableSize)
            {
                _sizes[index] = DefaultMainSize;
                UpdateLineForSizeChange(index);
            }
        }

        public UIVirtualListItemLayout GetItemLayout(int index)
        {
            if (!_variableSize)
                return ApplyCenterOffset(_fixedLayout.GetItemLayout(index));
            if (index < 0 || index >= _count)
                throw new ArgumentOutOfRangeException(nameof(index));
            int line = index / _countPerLine;
            EnsureLineStarts(line + 1);
            int crossIndex = index % _countPerLine;
            double crossSize = IsVertical ? _itemSize.x : _itemSize.y;
            double crossSpacing = IsVertical ? _spacing.x : _spacing.y;
            float cross = (float)(crossIndex * (crossSize + crossSpacing));
            return ApplyCenterOffset(new UIVirtualListItemLayout(
                IsVertical ? new Vector2(cross, -_lineStarts[line]) : new Vector2(_lineStarts[line], -cross),
                IsVertical ? new Vector2(_itemSize.x, _sizes[index]) : new Vector2(_sizes[index], _itemSize.y)));
        }

        /// <summary>居中只平移视觉坐标，行高与行起点缓存仍按原始坐标系维护。</summary>
        private UIVirtualListItemLayout ApplyCenterOffset(UIVirtualListItemLayout layout)
        {
            if (_mainOffset == 0f && _crossOffset == 0f)
                return layout;
            float main = (IsVertical ? -layout.Position.y : layout.Position.x) + _mainOffset;
            float cross = (IsVertical ? layout.Position.x : -layout.Position.y) + _crossOffset;
            return new UIVirtualListItemLayout(
                IsVertical ? new Vector2(cross, -main) : new Vector2(main, -cross),
                layout.Size);
        }

        public bool SetItemSize(int index, Vector2 size)
        {
            if (!_variableSize || index < 0 || index >= _count)
                return false;
            float main = IsVertical ? size.y : size.x;
            if (main <= 0f || float.IsNaN(main) || float.IsInfinity(main))
                throw new ArgumentOutOfRangeException(nameof(size));
            if (Mathf.Abs(_sizes[index] - main) < 0.01f)
                return false;
            _sizes[index] = main;
            UpdateLineForSizeChange(index);
            return true;
        }

        public UIVirtualListRange GetVisibleRange(float scrollPosition, float viewportLength, float bufferSize)
        {
            // 查询在未偏移坐标系里进行：把视口起点反向平移即可，行起点缓存不需要失效。
            float position = scrollPosition - _mainOffset;
            if (!_variableSize)
                return _fixedLayout.GetVisibleRange(position, viewportLength, bufferSize);
            if (_count == 0 || viewportLength <= 0f)
                return new UIVirtualListRange(0, -1);
            float start = position - Mathf.Max(0f, bufferSize);
            float end = position + viewportLength + Mathf.Max(0f, bufferSize);
            // 二分需要行起点覆盖 end，否则范围不完整。
            EnsureLineStartsToCover(end);
            int first = FindFirstLineEndingAfter(start);
            int last = FindFirstLineStartingAtOrAfter(end) - 1;
            if (first >= _lineSizes.Count || first > last)
                return new UIVirtualListRange(0, -1);
            return new UIVirtualListRange(first * _countPerLine,
                (int)Math.Min(_count - 1L, ((long)last + 1) * _countPerLine - 1));
        }

        /// <summary>数据/换行变化后重建行高与总长；行起点按需再推进。</summary>
        private void RebuildLineMetrics()
        {
            if (!_variableSize)
            {
                _totalLineSize = 0;
                return;
            }
            _lineSizes.Clear();
            _lineStarts.Clear();
            int lines = LineCount;
            _lineSizes.Capacity = Mathf.Max(_lineSizes.Capacity, lines);
            double total = 0;
            for (int first = 0; first < _count; first += _countPerLine)
            {
                int end = (int)Math.Min(_count, (long)first + _countPerLine);
                float height = 0f;
                for (int i = first; i < end; i++)
                    height = Mathf.Max(height, _sizes[i]);
                _lineSizes.Add(height);
                total += height;
            }
            _totalLineSize = total;
        }

        /// <summary>从受影响行开始重建行高；前面的行不变，行起点按需再推进。</summary>
        private void RebuildLineMetricsFrom(int firstLine)
        {
            if (!_variableSize)
            {
                _totalLineSize = 0;
                return;
            }
            int lines = LineCount;
            if (firstLine < 0) firstLine = 0;
            if (firstLine > lines) firstLine = lines;
            if (firstLine > _lineSizes.Count)
            {
                RebuildLineMetrics();
                return;
            }

            for (int i = firstLine; i < _lineSizes.Count; i++) _totalLineSize -= _lineSizes[i];
            _lineSizes.RemoveRange(firstLine, _lineSizes.Count - firstLine);
            // firstLine 自身的起点仍然有效，但它可能已经超出新的行数（尾删到只剩更少行）；
            // 必须按新行数截断，否则 _lineStarts 会比 _lineSizes 长。
            TrimLineStarts(Mathf.Min(firstLine + 1, lines));
            for (int first = firstLine * _countPerLine; first < _count; first += _countPerLine)
            {
                int end = (int)Math.Min(_count, (long)first + _countPerLine);
                float height = 0f;
                for (int i = first; i < end; i++)
                    height = Mathf.Max(height, _sizes[i]);
                _lineSizes.Add(height);
                _totalLineSize += height;
            }
        }

        /// <summary>单项尺寸变化后，只重算它所在行的行高和总长。</summary>
        private void UpdateLineForSizeChange(int index)
        {
            int line = index / _countPerLine;
            if (line >= _lineSizes.Count)
            {
                RebuildLineMetrics();
                return;
            }
            int first = line * _countPerLine;
            int end = Mathf.Min(_count, first + _countPerLine);
            float height = 0f;
            for (int i = first; i < end; i++)
                height = Mathf.Max(height, _sizes[i]);
            _totalLineSize += height - _lineSizes[line];
            _lineSizes[line] = height;
            // 本行起点仍然有效（只依赖前面的行），之后的行起点要重算。
            TrimLineStarts(line + 1);
        }

        private void EnsureLineStarts(int count)
        {
            int lines = LineCount;
            if (count > lines) count = lines;
            if (_lineStarts.Count >= count) return;

            _lineStarts.Capacity = Mathf.Max(_lineStarts.Capacity, lines);
            int line = _lineStarts.Count;
            float start = line == 0
                ? _paddingStart
                : _lineStarts[line - 1] + _lineSizes[line - 1] + MainSpacing;
            while (line < count)
            {
                _lineStarts.Add(start);
                start += _lineSizes[line] + MainSpacing;
                line++;
            }
        }

        /// <summary>丢弃 count 之后的行起点；它们依赖已变化的行高。</summary>
        private void TrimLineStarts(int count)
        {
            if (_lineStarts.Count <= count) return;
            _lineStarts.RemoveRange(count, _lineStarts.Count - count);
        }

        /// <summary>从当前水位往后推进，直到 position 落在已计算区间内。</summary>
        private void EnsureLineStartsToCover(float position)
        {
            while (_lineStarts.Count < LineCount)
            {
                int last = _lineStarts.Count - 1;
                if (last >= 0 && _lineStarts[last] + _lineSizes[last] + MainSpacing > position)
                    return;
                EnsureLineStarts(_lineStarts.Count + 1);
            }
        }

        private int FindFirstLineEndingAfter(float position)
        {
            // 只能二分已推进的起点区间（调用方保证它覆盖了 position）。
            int low = 0, high = _lineStarts.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (_lineStarts[middle] + _lineSizes[middle] > position) high = middle;
                else low = middle + 1;
            }
            return low;
        }

        private int FindFirstLineStartingAtOrAfter(float position)
        {
            int low = 0, high = _lineStarts.Count;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (_lineStarts[middle] >= position) high = middle;
                else low = middle + 1;
            }
            return low;
        }
    }
}
