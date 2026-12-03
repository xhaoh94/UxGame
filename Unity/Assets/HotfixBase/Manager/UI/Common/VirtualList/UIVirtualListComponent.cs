using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Serialization;
using UnityEngine.UI;

namespace Ux
{
    public enum UIVirtualListLayoutMode
    {
        FixedLinear = 0,
        VariableLinear = 1,
    }

    public enum UIVirtualListItemSizeMode
    {
        Custom = 0,
        FromTemplate = 1
    }

    /// <summary>
    /// 可选的 Inspector 适配层。虚拟化逻辑仍由纯 C# UIVirtualList 执行。
    /// 模板既可以是 Project Prefab，也可以是场景中的 RectTransform 对象。
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Ux/UI/UI Virtual List")]
    public sealed partial class UIVirtualListComponent : MonoBehaviour
    {
        [Serializable]
        public sealed class ItemTemplate
        {
            [Tooltip("模板类型 ID，由 ItemTypeProvider 返回；不同模板不能重复。")]
            public int TypeId;

            [Tooltip("可拖入 Hierarchy 场景对象或 Project Prefab，根节点必须是 RectTransform。")]
            public GameObject Template;
        }

        [Header("滚动组件")]
        [SerializeField] private ScrollRect _scrollRect;

        [Header("嵌套滚动")]
        [Tooltip("开启后手指从本列表起手时，按方向决定归本列表还是最近的祖先列表；关闭则保持普通 ScrollRect 独占行为。")]
        [SerializeField] private bool _enableNestedScroll = true;
        [Tooltip("开启后本列表滚到边界时，把剩余手势交给父链上最近的可拖同方向列表。通常开在会先滚到边界的内层；默认关闭。")]
        [SerializeField] private bool _allowEdgeHandoff;

        [Header("布局（运行前配置）")]
        [SerializeField] private UIVirtualListLayoutMode _layoutMode;
        [SerializeField] private UIVirtualListAxis _axis;
        [Tooltip("Custom 自定义；FromTemplate 在初始化时读取默认模板根节点的 RectTransform 尺寸。")]
        [SerializeField] private UIVirtualListItemSizeMode _itemSizeMode;
        [Tooltip("固定布局为精确宽高；可变布局中主轴为初始估算尺寸，交叉轴为固定尺寸。")]
        [SerializeField] private Vector2 _itemSize = new Vector2(620f, 80f);
        [Min(0f)] [SerializeField] private float _spacing = 8f;
        [Tooltip("垂直方向允许多列，水平方向允许多行；容量由视口交叉轴空间自动计算。")]
        [SerializeField] private bool _allowMultiple;
        [Tooltip("最多行/列数；0 表示不限制，只按视口可用空间计算。")]
        [Min(0)] [SerializeField] private int _gridCount;
        [Tooltip("启用多行/列时使用。X 为水平间距，Y 为垂直间距。")]
        [SerializeField] private Vector2 _gridSpacing = new Vector2(8f, 8f);
        [Min(0f)] [SerializeField] private float _paddingStart;
        [Min(0f)] [SerializeField] private float _paddingEnd;
        [Tooltip("内容不足一屏时在视口内居中（主轴 + 交叉轴）；超出后恢复普通布局。" +
                 "仅普通列表、非循环、非轮播生效；可变尺寸在测量收敛后一次性应用。")]
        [SerializeField] private bool _centerWhenContentFits;
        [Tooltip("内容不足一屏时关闭 ScrollRect 的拖动与惯性（含弹性回弹）；超出后自动恢复。默认开启。")]
        [SerializeField] private bool _disableScrollWhenContentFits = true;
        [Min(0f)] [SerializeField] private float _bufferSize = 200f;
        [Tooltip("Item 之间的绘制顺序。中心排序跟随视口中心，适合循环列表让中间项压住两侧。")]
        [SerializeField] private UIVirtualListRenderOrder _renderOrder;
        [Tooltip("启用后单列/单行内容按周期无限循环；固定 3 个周期，内容长度必须大于视口。")]
        [SerializeField] private bool _loopEnabled;
        [Tooltip("可变尺寸布局重排时，保持首个可见 Item 相对视口的位置。")]
        [SerializeField] private bool _preserveScrollAnchor = true;
        [Tooltip("原本在末尾时继续贴底：数据增删或 Item 变高/视口变化前已在末尾才跟随。")]
        [FormerlySerializedAs("_keepEndOnSizeChange")]
        [SerializeField] private bool _keepEndOnChange;
        [Tooltip("测量前同步应用 Item 子树内的 UIRelation。高度/宽度由关联推导的模板需要打开；" +
                 "模板没有关联时关闭，走零额外开销路径。")]
        [SerializeField] private bool _applyRelationsOnMeasure;

        /// <summary>滑出视口再回来时复用已测尺寸（默认开启，不进 Inspector）。</summary>
        private bool _reuseMeasuredSize = true;

        [Tooltip("首次填充时按批次创建 Item，避免一屏十几项同帧实例化造成峰值。滚动复用池仍走同步。")]
        [SerializeField] private bool _incrementalCreate = true;
        [Tooltip("一批最多创建几项。")]
        [Min(1)] [SerializeField] private int _batchSize = 4;
        [Tooltip("两批之间的最小间隔（毫秒）。0 表示每帧都可以补一批。")]
        [Min(0f)] [SerializeField] private float _batchIntervalMs = 33f;
        [Tooltip("首帧同步创建的数量。>0 先建这么多再分批；0 首帧不建、等一个批次间隔；-1 跟随每批数量，第一批立即执行。")]
        [SerializeField] private int _initialCount = -1;
        [Tooltip("单批耗时上限（毫秒），0 表示不限制。防止个别重 Item 把整批拖到掉帧。")]
        [Min(0f)] [SerializeField] private float _frameBudgetMs;

        [SerializeField] private int _defaultItemType;
        [SerializeField] private ItemTemplate[] _itemTemplates = Array.Empty<ItemTemplate>();

        private readonly List<SceneTemplateState> _sceneTemplates = new();
        private readonly Dictionary<int, GameObject> _runtimeTemplates = new();
        private UIVirtualList _list;
        private UIVirtualList _retiringList;
        private UIFlowLayout _flowLayout;
        private bool _initializing;
        private bool _destroyed;
        private bool _releasing;
        private UIRelationMeasureExtension _relationMeasure;

        public ScrollRect ScrollRect => _scrollRect;
        public UIVirtualListLayoutMode LayoutMode => _layoutMode;
        public bool AllowMultiple => (_listType == UIVirtualListType.Flat || _listType == UIVirtualListType.Paged) &&
            _allowMultiple;
        /// <summary>内容不足一屏时是否居中（仅普通列表、非循环、非轮播实际生效）。</summary>
        public bool CenterWhenContentFits => _centerWhenContentFits;
        /// <summary>内容不足一屏时是否关闭滚动（滚动轴在内容超出后自动恢复）。</summary>
        public bool DisableScrollWhenContentFits => _disableScrollWhenContentFits;

        /// <summary>嵌套滚动开关；关闭后本列表保持普通 ScrollRect 独占行为。</summary>
        public bool EnableNestedScroll
        {
            get => _enableNestedScroll;
            set
            {
                _enableNestedScroll = value;
                if (_scrollRect is UIVirtualListScrollRect nested)
                    nested.EnableNestedScroll = value;
            }
        }

        /// <summary>边界接力开关；开启后本列表滚到边界时把剩余手势交给父链上最近的可拖同方向列表。</summary>
        public bool AllowEdgeHandoff
        {
            get => _allowEdgeHandoff;
            set
            {
                _allowEdgeHandoff = value;
                if (_scrollRect is UIVirtualListScrollRect nested)
                    nested.AllowEdgeHandoff = value;
            }
        }
        public int ActualCountPerLine => _flowLayout?.CountPerLine ?? 1;
        /// <summary>当前是否启用了无限循环（初始化后才有意义）。</summary>
        public bool IsLoop => _list != null && _list.IsLoop;
        /// <summary>最近一次成功初始化使用的实际尺寸；初始化前为零。</summary>
        public Vector2 ResolvedItemSize { get; private set; }
        public bool IsInitialized => _list != null;
        public int Count => _list?.Count ?? 0;
        /// <summary>渲染行数；循环列表是数据条数 × 周期数，滚动定位传入的就是这个索引。</summary>
        public int RenderCount => _list?.RenderCount ?? 0;

        // —— 分批生成 ——

        /// <summary>关闭后退回当帧全部创建，便于对比排查。</summary>
        public bool IncrementalCreate
        {
            get => _incrementalCreate;
            set
            {
                _incrementalCreate = value;
                if (_list != null) _list.IncrementalEnabled = value;
            }
        }

        public int BatchSize
        {
            get => _batchSize;
            set
            {
                _batchSize = Mathf.Max(1, value);
                if (_list != null) _list.BatchSize = _batchSize;
            }
        }

        public float BatchIntervalMs
        {
            get => _batchIntervalMs;
            set
            {
                _batchIntervalMs = Mathf.Max(0f, value);
                if (_list != null) _list.BatchIntervalMs = _batchIntervalMs;
            }
        }

        public int InitialCount
        {
            get => _initialCount;
            set
            {
                _initialCount = value;
                if (_list != null) _list.InitialCount = value;
            }
        }

        public float FrameBudgetMs
        {
            get => _frameBudgetMs;
            set
            {
                _frameBudgetMs = Mathf.Max(0f, value);
                if (_list != null) _list.FrameBudgetMs = _frameBudgetMs;
            }
        }

        public bool IsFilling => _list?.IsFilling ?? false;
        public int PendingCreateCount => _list?.PendingCreateCount ?? 0;

        /// <summary>
        /// 关联测量开关：测量前同步应用 Item 子树内的 UIRelation，用于高度/宽度由关联推导的模板。
        /// 切换立即对当前列表生效；列表重建（Release 后重新 SetDatas）时自动重新注册。
        /// </summary>
        public bool ApplyRelationsOnMeasure
        {
            get => _applyRelationsOnMeasure;
            set
            {
                if (_applyRelationsOnMeasure == value) return;
                _applyRelationsOnMeasure = value;
                SyncMeasureExtensions(_list);
                // 开/关都会改变尺寸来源：已测尺寸可能来自另一种路径，强制重测一次。
                if (_list != null) _list.Refresh();
            }
        }

        /// <summary>
        /// 复用已测尺寸开关：数据引用与交叉轴尺寸不变时，滑回视口不再重跑布局重建。
        /// 默认开启且不进 Inspector；只作为代码级的逃生口（排查时临时关闭对比）。
        /// 发布包也会校验复用结果，漏通知会告警并自动重测，不会静默错位。
        /// </summary>
        public bool ReuseMeasuredSize
        {
            get => _reuseMeasuredSize;
            set
            {
                if (_reuseMeasuredSize == value) return;
                _reuseMeasuredSize = value;
                if (_list != null) _list.ReuseMeasuredSize = value;
            }
        }

        /// <summary>
        /// 模板在运行时动态增删 UIRelation（例如按数据装配子模块）后调用，
        /// 丢弃该 item 实例的关系收集缓存。关系结构不变时不需要调用。
        /// </summary>
        public void InvalidateRelationMeasure(GameObject item)
        {
            if (item == null || _relationMeasure == null) return;
            _relationMeasure.Invalidate(item.transform as RectTransform);
        }

        /// <summary>按当前开关把测量扩展挂到列表上；未开启时保持列表原测量路径。</summary>
        private void SyncMeasureExtensions(UIVirtualList list)
        {
            if (list == null) return;
            if (_applyRelationsOnMeasure)
            {
                _relationMeasure ??= new UIRelationMeasureExtension();
                list.RegisterMeasureExtension(_relationMeasure);
            }
            else if (_relationMeasure != null)
            {
                list.UnregisterMeasureExtension(_relationMeasure);
                // 关闭后关系不能再由列表接管，否则 Driver 会继续按 ExternalDriven 跳过 relink。
                _relationMeasure.ResetAll();
            }
        }

        /// <summary>运行时切换绘制顺序，立即重排已激活的 Item。</summary>
        public UIVirtualListRenderOrder RenderOrder
        {
            get => _renderOrder;
            set
            {
                _renderOrder = value;
                if (_list != null) _list.RenderOrder = value;
            }
        }

        /// <summary>首次填充的分批队列清空时触发。</summary>
        public event Action FillingCompleted;

        /// <summary>
        /// 运行时快速配置入口。用于纯代码生成的 UI 列表，避免依赖 Inspector 拖拽引用。
        /// </summary>
        public void ConfigureRuntime(ScrollRect scrollRect, GameObject template, int defaultItemType = 0)
        {
            if (_list != null)
                throw new InvalidOperationException("列表已经初始化，不能重复配置。");
            if (scrollRect == null)
                throw new ArgumentNullException(nameof(scrollRect));
            if (template == null || !(template.transform is RectTransform))
                throw new ArgumentException("模板必须是带 RectTransform 的 GameObject。", nameof(template));

            _scrollRect = scrollRect;
            _layoutMode = UIVirtualListLayoutMode.FixedLinear;
            _axis = UIVirtualListAxis.Vertical;
            _itemSizeMode = UIVirtualListItemSizeMode.FromTemplate;
            _defaultItemType = defaultItemType;
            _itemTemplates = new[]
            {
                new ItemTemplate { TypeId = defaultItemType, Template = template }
            };
            _listTypeConfigured = true;
        }

        /// <summary>可选：返回模板 TypeId。未设置时使用 Default Item Type。</summary>
        public Func<int, object, int> ItemTypeProvider { get; set; }

        /// <summary>
        /// 可选：绑定数据。没有 Item 脚本时也可通过该回调设置克隆对象的文本、图片及尺寸。
        /// 如模板实现了 IUIVirtualListItem，则先执行其 Bind，再执行此回调。
        /// </summary>
        public Action<int, object, GameObject> ItemRenderer { get; set; }

        /// <summary>回收时清理异步任务、资源引用等。此时索引和数据仍对应上次绑定。</summary>
        public event Action<int, object, GameObject> ItemRecycled;
        public event Action<int, object> ItemClicked;

        /// <summary>需要底层高级 API 时使用。首次访问会初始化。</summary>
        public UIVirtualList Controller
        {
            get
            {
                Initialize();
                return _list;
            }
        }

        private void ApplyNestedScrollSettings()
        {
            if (_scrollRect == null)
                return;

            if (_scrollRect is UIVirtualListScrollRect nested)
            {
                nested.EnableNestedScroll = _enableNestedScroll;
                nested.AllowEdgeHandoff = _allowEdgeHandoff;
            }

            if (!_allowEdgeHandoff || !_enableNestedScroll)
                return;

            if (!(_scrollRect is UIVirtualListScrollRect))
            {
                Debug.LogError("边界接力需要 UIVirtualListScrollRect；当前是普通 ScrollRect，接力不会生效。" +
                               "请先升级滚动组件，或关闭边界接力。", this);
                return;
            }

            if (_scrollRect.movementType != ScrollRect.MovementType.Clamped)
            {
                Debug.LogError($"边界接力只在 Movement Type = Clamped 时生效；当前为 {_scrollRect.movementType}。" +
                               "请改为 Clamped，或关闭边界接力。", this);
            }
        }

        private void Reset()
        {
            _scrollRect = GetComponent<ScrollRect>();            
            _itemSizeMode = UIVirtualListItemSizeMode.FromTemplate;
            _listTypeConfigured = true;
        }

        private void Start()
        {
            Initialize();
        }

        private void LateUpdate()
        {
            // 消费视口缩放/旋转及上一帧未收敛的布局；换行不重新 Bind 或让令牌失效。
            _list?.RefreshViewportIfChanged();
            _list?.TickPendingCreate();
            TickPaging();
            TickGrouping();
            TickNavigation();
            TickCarousel();
        }

        private void OnEnable()
        {
            // 禁用组件时保留数据；重新显示时按当前视口重新布局。
            _list?.Refresh();
        }

        /// <summary>
        /// 幂等初始化。SetDatas 会主动调用，不依赖 Start 顺序。
        /// 初始化前完成 Inspector 配置；布局参数修改后需 Release 再重新 SetDatas。
        /// </summary>
        public void Initialize()
        {
            if (_destroyed)
                throw new ObjectDisposedException(nameof(UIVirtualListComponent));
            if (_releasing || (_retiringList != null && !_retiringList.IsDisposalComplete) ||
                (_retiringSticky != null && !_retiringSticky.IsDisposalComplete))
                throw new InvalidOperationException("列表仍在释放，不能在回收回调中重新初始化；请延后执行。");
            if (_list != null)
                return;
            _retiringList = null;
            _retiringSticky = null;
            if (_initializing)
                throw new InvalidOperationException("虚拟列表正在初始化，请勿在模板生命周期回调中重入初始化。");
            if (!Application.isPlaying)
                throw new InvalidOperationException("UIVirtualListComponent 仅在运行时初始化。");

            _initializing = true;
            try
            {
                if (_scrollRect == null)
                    _scrollRect = GetComponent<ScrollRect>();
                ApplyNestedScrollSettings();
                ValidateConfiguration();

                var prefabs = new Dictionary<int, GameObject>();
                foreach (var entry in _itemTemplates)
                    prefabs.Add(entry.TypeId, entry.Template);
                foreach (var pair in _runtimeTemplates)
                    prefabs[pair.Key] = pair.Value;

                Vector2 itemSize = ResolveItemSize(prefabs[_defaultItemType]);
                var layout = CreateLayout(itemSize);

                // 只修改场景实例，绝不 SetActive/Destroy Project 资源。
                foreach (var entry in _itemTemplates)
                {
                    var template = entry.Template;
                    if (!template.scene.IsValid())
                        continue;
                    _sceneTemplates.Add(new SceneTemplateState(template, template.activeSelf));
                    template.SetActive(false);
                }

                var factory = new UIVirtualListPrefabFactory(
                    prefabs,
                    (index, data) => ItemTypeProvider?.Invoke(index, data) ?? _defaultItemType,
                    (type, instance) => new ComponentItem(this, instance));

                _scrollRect.horizontal = EffectiveAxis == UIVirtualListAxis.Horizontal;
                _scrollRect.vertical = EffectiveAxis == UIVirtualListAxis.Vertical;
                _list = new UIVirtualList(_scrollRect, layout, factory)
                {
                    BufferSize = _bufferSize,
                    DisableScrollWhenContentFits = _disableScrollWhenContentFits,
                    RenderOrder = _renderOrder,
                    PreserveScrollAnchor = _layoutMode != UIVirtualListLayoutMode.VariableLinear || _preserveScrollAnchor,
                    // 组件层只暴露一个“末尾追随”开关，同时驱动数据变化与尺寸变化两条路径。
                    KeepEndOnSizeChange = _listType == UIVirtualListType.Flat && _keepEndOnChange,
                    KeepEndOnDataChange = _listType == UIVirtualListType.Flat && _keepEndOnChange,
                    IncrementalEnabled = _incrementalCreate,
                    BatchSize = _batchSize,
                    BatchIntervalMs = _batchIntervalMs,
                    InitialCount = _initialCount,
                    FrameBudgetMs = _frameBudgetMs,
                    ReuseMeasuredSize = _reuseMeasuredSize
                };
                _list.FillingCompleted += ForwardFillingCompleted;
                // 必须在任何数据/刷新入口（SetRoots / SetGroups / SetDatas）之前注册测量扩展。
                SyncMeasureExtensions(_list);
                if (_listType == UIVirtualListType.Tree)
                {
                    _treeAdapter = new UIVirtualTreeAdapter(_list);
                    _treeAdapter.SetRoots(null);
                }
                if (_listType == UIVirtualListType.Grouped)
                {
                    _groupAdapter = new UIVirtualGroupAdapter(_list, _showEmptyGroups);
                    _groupAdapter.SetGroups(null);
                    if (_stickyGroupHeaders)
                    {
                        var stickyFactory = new UIVirtualListPrefabFactory(prefabs,
                            (index, data) => ItemTypeProvider?.Invoke(index, data) ?? _defaultItemType,
                            (type, instance) => new ComponentItem(this, instance, true));
                        _stickyHeader = new UIVirtualStickyHeader(_list, _groupAdapter, stickyFactory);
                        _scrollRect.onValueChanged.AddListener(OnGroupScrolled);
                    }
                }
                _list.ItemClicked += ForwardClick;
                ResolvedItemSize = itemSize;
                _flowLayout = layout as UIFlowLayout;
                if (_carouselSnapMode != UIVirtualCarouselSnapMode.None) ApplyConfiguredCarousel();
            }
            catch
            {
                var failed = _list;
                _list = null;
                _flowLayout = null;
                DisposeOwnedAdapters();
                DisposeOwnedNavigation();
                DisposeOwnedCarousel();
                DisposeOwnedSelection();
                try { failed?.Dispose(); }
                finally { RestoreSceneTemplates(); }
                throw;
            }
            finally
            {
                _initializing = false;
            }
        }

        /// <summary>
        /// 注入运行时模板（通常由 UIVirtualListTemplateCache 异步加载后写入）。
        /// 必须在 Initialize 前调用；已初始化时请先 Release。
        /// </summary>
        public void SetRuntimeTemplate(int typeId, GameObject template)
        {
            if (_destroyed) throw new ObjectDisposedException(nameof(UIVirtualListComponent));
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (!(template.transform is RectTransform))
                throw new ArgumentException("运行时模板根节点必须是 RectTransform。", nameof(template));
            if (_list != null)
                throw new InvalidOperationException("列表已初始化，设置运行时模板前请先 Release。");
            _runtimeTemplates[typeId] = template;
        }

        /// <summary>清空运行时模板（资源释放由加载器负责）。</summary>
        public void ClearRuntimeTemplates()
        {
            if (_list != null && _runtimeTemplates.Count > 0)
                throw new InvalidOperationException("列表已初始化，清空运行时模板前请先 Release。");
            _runtimeTemplates.Clear();
        }

        public void SetDatas<T>(IEnumerable<T> datas, int scrollToIndex = -1)
        {
            RequireFlatMode();
            Controller.SetDatas(datas, scrollToIndex);
        }

        /// <summary>全量替换但保持当前滚动位置；适合改完数据整体刷新又不希望跳回顶部。</summary>
        public void UpdateDatas<T>(IEnumerable<T> datas)
        {
            RequireFlatMode();
            Controller.UpdateDatas(datas);
        }

        public int AddData<T>(T data) { RequireFlatMode(); return Controller.AddData(data); }
        public void AddDatas<T>(IEnumerable<T> datas) { RequireFlatMode(); Controller.AddDatas(datas); }
        public void InsertData<T>(int index, T data) { RequireFlatMode(); Controller.InsertData(index, data); }
        public void InsertDatas<T>(int index, IEnumerable<T> datas) { RequireFlatMode(); Controller.InsertDatas(index, datas); }
        public void RemoveAt(int index) { RequireFlatMode(); Controller.RemoveAt(index); }
        public void RemoveRange(int index, int count) { RequireFlatMode(); Controller.RemoveRange(index, count); }
        public void UpdateData<T>(int index, T data) { RequireFlatMode(); Controller.UpdateData(index, data); }
        public void Clear()
        {
            if (_listType == UIVirtualListType.Tree) TreeAdapter.SetRoots(null);
            else if (_listType == UIVirtualListType.Grouped) GroupAdapter.SetGroups(null);
            else if (_listType == UIVirtualListType.Paged)
                throw new InvalidOperationException("分页列表请使用 RefreshPagesAsync 刷新，或 Release 释放。");
            else Controller.Clear();
        }

        public object GetData(int index) => _list?.GetData(index);
        public void Refresh() => Controller.Refresh();
        public void RefreshLayout() => Controller.RefreshLayout();
        public void RefreshItem(int index) => Controller.RefreshItem(index);

        /// <summary>把某条数据对应的 Item 提到最上层/压到最下层，滚动复用后仍保持。</summary>
        public void BringToFront(int index) => _list?.BringToFront(index);
        public void BringToBack(int index) => _list?.BringToBack(index);
        /// <summary>清除全部提权记录，恢复 RenderOrder 的自然顺序。</summary>
        public void ClearPinned() => _list?.ClearPinned();

        // 通知入口不自动 Initialize，避免晚到的异步回调在 Release 后重新创建列表。
        public bool NotifyItemSizeChanged(int index) => _list != null && _list.NotifyItemSizeChanged(index);
        public bool NotifyItemSizeChanged(UIVirtualListItemToken token) => _list != null && _list.NotifyItemSizeChanged(token);
        public int NotifyVisibleItemSizesChanged() => _list?.NotifyVisibleItemSizesChanged() ?? 0;
        public bool TryGetItemToken(int index, out UIVirtualListItemToken token)
        {
            if (_list != null)
                return _list.TryGetItemToken(index, out token);
            token = default;
            return false;
        }

        public void ScrollToView(int index,
            UIVirtualListAlignment alignment = UIVirtualListAlignment.Nearest)
        {
            Controller.ScrollToView(index, alignment);
        }

        /// <summary>销毁生成的 Item，恢复场景模板的原始激活状态；不销毁模板和 Prefab。</summary>
        public void Release()
        {
            if (_releasing) return;
            if (_list == null)
            {
                DisposeOwnedNavigation();
                DisposeOwnedCarousel();
                DisposeOwnedSelection();
                var cleanup = DisposeOwnedAdapters();
                if (cleanup != null) throw new InvalidOperationException("数据适配器清理失败。", cleanup);
                return;
            }
            _releasing = true;
            var list = _list;
            _retiringList = list;
            _list = null;
            _flowLayout = null;
            // 列表释放后关系不再由测量链驱动，撤掉 ExternalDriven 让 Driver 恢复兜底。
            _relationMeasure?.ResetAll();
            try
            {
                var failure = DisposeOwnedAdapters();
                try { DisposeOwnedNavigation(); } catch (Exception ex) { failure ??= ex; }
                try { DisposeOwnedCarousel(); } catch (Exception ex) { failure ??= ex; }
                try { DisposeOwnedSelection(); } catch (Exception ex) { failure ??= ex; }
                list.ItemClicked -= ForwardClick;
                list.FillingCompleted -= ForwardFillingCompleted;
                try { list.Dispose(); } catch (Exception ex) { failure ??= ex; }
                if (failure != null) throw new InvalidOperationException("列表释放回调失败，其余资源已继续清理。", failure);
            }
            finally
            {
                try { RestoreSceneTemplates(); }
                finally
                {
                    _releasing = false;
                    if (list.IsDisposalComplete) _retiringList = null;
                }
            }
        }

        private void OnDestroy()
        {
            _destroyed = true;
            try { Release(); }
            finally
            {
                ItemTypeProvider = null;
                ItemRenderer = null;
                StickyHeaderRenderer = null;
                ItemClicked = null;
                ItemRecycled = null;
                StickyHeaderRecycled = null;
            }
        }

        private void ForwardClick(int index, object data)
        {
            var core = _list;
            if (core == null) return;
            if (_listType == UIVirtualListType.Paged && _pageStatusClick && data is UIVirtualPageItem page && page.IsStatus)
            {
                if (_pagedAdapter != null)
                {
                    if (page.Kind == UIVirtualPageItemKind.Error) ObservePageTask(_pagedAdapter.RetryAsync());
                    else if (page.Kind == UIVirtualPageItemKind.LoadMore) ObservePageTask(_pagedAdapter.LoadNextPageAsync());
                }
                return; // 状态点击可能同步追加并移动尾项，不能再发送旧 index 的业务点击。
            }
            if (_listType == UIVirtualListType.Tree && _treeToggleOnClick && _treeAdapter != null &&
                _treeAdapter.OwnsCurrentData && data is UIVirtualTreeItem item && item.HasChildren)
                _treeAdapter.Toggle(item.Id);
            if (ReferenceEquals(_list, core) && !core.IsDisposedOrDisposing)
                ItemClicked?.Invoke(index, data);
        }

        private void ForwardFillingCompleted()
        {
            FillingCompleted?.Invoke();
        }

        private IUIVirtualListLayout CreateLayout(Vector2 size)
        {
            bool multiple = AllowMultiple;
            // 循环只对普通列表的单列/单行生效；多列或非普通列表时隐藏字段，运行时也忽略残留开关。
            bool loopEnabled = _loopEnabled && _listType == UIVirtualListType.Flat && !multiple;
            // 最多行/列数 <= 0 表示不限制，只按视口空间计算。
            Vector2 spacing = multiple ? _gridSpacing
                : EffectiveAxis == UIVirtualListAxis.Vertical ? new Vector2(0f, _spacing) : new Vector2(_spacing, 0f);
            var flow = new UIFlowLayout(EffectiveAxis, size,
                variableSize: _layoutMode == UIVirtualListLayoutMode.VariableLinear,
                allowMultiple: multiple,
                maxCountPerLine: multiple && _gridCount > 0 ? _gridCount : 0,
                spacing: spacing,
                paddingStart: loopEnabled ? 0f : _paddingStart,
                paddingEnd: loopEnabled ? 0f : _paddingEnd);
            // 居中只对普通扁平列表有意义：循环布局的周期长度必须严格大于视口，
            // 轮播依赖内容超出后的吸附，二者都与“内容放得下”互斥。
            flow.CenterWhenContentFits = _centerWhenContentFits &&
                _listType == UIVirtualListType.Flat && !loopEnabled &&
                _carouselSnapMode == UIVirtualCarouselSnapMode.None;
            if (!loopEnabled) return flow;
            // 3 是硬下限：只有中间周期是安全区，少于 3 个周期会反复触发反向平移。
            return new UIVirtualLoopLayout(flow);
        }

        private Vector2 ResolveItemSize(GameObject defaultTemplate)
        {
            Vector2 size = _itemSizeMode == UIVirtualListItemSizeMode.FromTemplate
                ? ((RectTransform)defaultTemplate.transform).rect.size
                : _itemSize;
            if (size.x <= 0f || size.y <= 0f || float.IsNaN(size.x) || float.IsNaN(size.y) ||
                float.IsInfinity(size.x) || float.IsInfinity(size.y))
                throw new InvalidOperationException(_itemSizeMode == UIVirtualListItemSizeMode.FromTemplate
                    ? "默认模板的 RectTransform 尺寸无效。请设置模板根节点宽高，或切换 Manual 手动指定尺寸。"
                    : "Item Size 必须为有限正数。");
            return size;
        }

        private void ValidateConfiguration()
        {
            if (_scrollRect == null || _scrollRect.viewport == null || _scrollRect.content == null)
                throw new InvalidOperationException("请配置 ScrollRect 及其 Viewport / Content。");
            if (_listType != UIVirtualListType.Flat && _listType != UIVirtualListType.Tree &&
                _listType != UIVirtualListType.Paged && _listType != UIVirtualListType.Grouped)
                throw new InvalidOperationException("不支持的列表类型。");
            if (_layoutMode != UIVirtualListLayoutMode.FixedLinear &&
                _layoutMode != UIVirtualListLayoutMode.VariableLinear)
                throw new InvalidOperationException("不支持的虚拟列表布局方式。");
            if ((_listType == UIVirtualListType.Flat || _listType == UIVirtualListType.Paged) &&
                _axis != UIVirtualListAxis.Vertical && _axis != UIVirtualListAxis.Horizontal)
                throw new InvalidOperationException("不支持的滚动方向。");
            if (_itemSizeMode != UIVirtualListItemSizeMode.Custom &&
                _itemSizeMode != UIVirtualListItemSizeMode.FromTemplate)
                throw new InvalidOperationException("不支持的 Item 尺寸来源。");
            if (float.IsNaN(_bufferSize) || float.IsInfinity(_bufferSize))
                throw new InvalidOperationException("视口外缓冲距离必须是有限数值。");
            if (_listType == UIVirtualListType.Paged && (_pageSize < 1 || (_autoLoadPages && _pagePreloadItems < 0)))
                throw new InvalidOperationException("分页每页数量至少为 1，预加载项数不能为负数。");
            if (_itemTemplates == null || _itemTemplates.Length == 0)
                throw new InvalidOperationException("请至少配置一个 Item Template。");
            if (_scrollRect.content.GetComponent<LayoutGroup>() != null ||
                _scrollRect.content.GetComponent<ContentSizeFitter>() != null)
                throw new InvalidOperationException("Content 不能挂 LayoutGroup / ContentSizeFitter，列表会自行排布。");

            var ids = new HashSet<int>();
            var templates = new HashSet<GameObject>();
            foreach (var entry in _itemTemplates)
            {
                if (entry == null || entry.Template == null)
                    throw new InvalidOperationException("Item Template 不能为空。");
                if (!ids.Add(entry.TypeId))
                    throw new InvalidOperationException($"Item Template TypeId 重复：{entry.TypeId}");
                if (!templates.Add(entry.Template))
                    throw new InvalidOperationException("同一模板对象不能重复配置。");
                if (!(entry.Template.transform is RectTransform))
                    throw new InvalidOperationException($"模板 {entry.Template.name} 的根节点必须为 RectTransform。");
                var root = entry.Template.transform;
                if (transform.IsChildOf(root) || _scrollRect.transform.IsChildOf(root) ||
                    _scrollRect.viewport.IsChildOf(root) || _scrollRect.content.IsChildOf(root))
                    throw new InvalidOperationException("Item 模板不能是组件、ScrollRect、Viewport、Content 或它们的祖先。");
            }
            if (!ids.Contains(_defaultItemType))
                throw new InvalidOperationException($"Default Item Type 没有对应模板：{_defaultItemType}");
        }

        private void RestoreSceneTemplates()
        {
            foreach (var state in _sceneTemplates)
            {
                if (state.Template != null)
                    state.Template.SetActive(state.ActiveSelf);
            }
            _sceneTemplates.Clear();
        }

        private readonly struct SceneTemplateState
        {
            public readonly GameObject Template;
            public readonly bool ActiveSelf;
            public SceneTemplateState(GameObject template, bool activeSelf)
            {
                Template = template;
                ActiveSelf = activeSelf;
            }
        }

        /// <summary>普通 C# 包装器，允许模板不挂任何自定义 Item MonoBehaviour。</summary>
        private sealed class ComponentItem : IUIVirtualListItem
        {
            private readonly UIVirtualListComponent _owner;
            private readonly IUIVirtualListItem _inner;
            private readonly Button _button;
            private readonly bool _isSticky;
            private UnityAction _clickAction;
            private Action _clickHandler;
            private int _index = -1;
            private object _data;

            public GameObject GameObject { get; }
            public RectTransform RectTransform { get; }

            public ComponentItem(UIVirtualListComponent owner, GameObject instance, bool sticky = false)
            {
                _owner = owner;
                _isSticky = sticky;
                GameObject = instance;
                RectTransform = (RectTransform)instance.transform;
                _inner = instance.GetComponent<IUIVirtualListItem>();
                _button = EnsureClickable(instance);
            }

            /// <summary>
            /// 模板根没有可点击区域时自动补一个透明 Graphic + Button，
            /// 保证列表项能收到点击，不依赖模板 Prefab 是否提前配好。
            /// </summary>
            private static Button EnsureClickable(GameObject instance)
            {
                var graphic = instance.GetComponent<Graphic>();
                if (graphic == null)
                {
                    var image = instance.AddComponent<Image>();
                    image.color = new Color(1f, 1f, 1f, 0f);
                    image.raycastTarget = true;
                    graphic = image;
                }
                else if (!graphic.raycastTarget)
                {
                    graphic.raycastTarget = true;
                }

                var button = instance.GetComponent<Button>();
                if (button == null)
                {
                    button = instance.AddComponent<Button>();
                    button.transition = Selectable.Transition.None;
                }

                if (button.targetGraphic == null)
                    button.targetGraphic = graphic;

                return button;
            }

            public void Bind(int index, object data)
            {
                _index = index;
                _data = data;
                _inner?.Bind(index, data);
                if (_isSticky) (_owner.StickyHeaderRenderer ?? _owner.ItemRenderer)?.Invoke(index, data, GameObject);
                else _owner.ItemRenderer?.Invoke(index, data, GameObject);
            }

            public Vector2 Measure()
            {
                if (_inner != null)
                    return _inner.Measure();
                LayoutRebuilder.ForceRebuildLayoutImmediate(RectTransform);
                return RectTransform.rect.size;
            }

            public void OnRecycle()
            {
                if (GameObject != null)
                {
                    if (_isSticky) _owner.StickyHeaderRecycled?.Invoke(_index, _data, GameObject);
                    else _owner.ItemRecycled?.Invoke(_index, _data, GameObject);
                    _inner?.OnRecycle();
                }
                _index = -1;
                _data = null;
            }

            public void SetClickHandler(Action callback)
            {
                if (GameObject == null)
                    return;
                if (_inner != null)
                {
                    _inner.SetClickHandler(callback);
                    return;
                }
                if (_button == null)
                    return;

                // 委托由列表按 item 实例常驻，同一实例复用时不重建 UnityAction、不增删监听。
                if (_clickAction == null)
                {
                    _clickAction = InvokeClick;
                    _clickHandler = callback;
                    _button.onClick.AddListener(_clickAction);
                }
                else if (!ReferenceEquals(_clickHandler, callback))
                {
                    _clickHandler = callback;
                    _button.onClick.RemoveListener(_clickAction);
                    _button.onClick.AddListener(_clickAction);
                }
            }

            private void InvokeClick() => _clickHandler?.Invoke();
        }
    }
}
