using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace Ux.Editor
{
    [UnityEditor.CustomEditor(typeof(Ux.UIVirtualListComponent))]
    [UnityEditor.CanEditMultipleObjects]
    public sealed class UIVirtualListComponentEditor : UnityEditor.Editor
    {
        private static readonly string[] SizeModes = { "固定", "变化" };
        private static readonly string[] ListTypes = { "普通列表", "树形列表", "分页列表", "分组列表" };
        // Popup 选项串里的 '/' 会被 GenericMenu 当子菜单分隔符，这里只能用顿号。
        private static readonly string[] RenderOrders = { "自然", "正序", "倒序" };
        private static readonly string[] RenderOrdersWithCenter =
        {
            "自然", "正序", "倒序", "扩散", "收拢"
        };
        private static readonly string[] CarouselSnapModes = { "关闭", "就近", "起始", "末尾", "惯性" };

        private void OnEnable()
        {
            foreach (var item in targets)
            {
                if (!(item is UIVirtualListComponent component) || component == null) continue;
                var settings = new SerializedObject(item);
                bool changed = false;
                var configured = settings.FindProperty("_listTypeConfigured");
                if (!configured.boolValue && (!Application.isPlaying || !component.IsInitialized))
                {
                    var listType = settings.FindProperty("_listType");
                    if (listType.intValue == (int)UIVirtualListType.Flat && HasLegacyTreeDemo(component))
                        listType.intValue = (int)UIVirtualListType.Tree;
                    configured.boolValue = true;
                    changed = true;
                }
                if (changed) settings.ApplyModifiedProperties();
            }
        }

        private static bool HasLegacyTreeDemo(UIVirtualListComponent component)
        {
            foreach (var demo in component.GetComponentsInParent<Ux.UI.UGUIVirtualTreeDemo>(true))
                if (IsDemoFor(demo, component)) return true;
#if UNITY_6000_4_OR_NEWER
            foreach (var demo in Object.FindObjectsByType<Ux.UI.UGUIVirtualTreeDemo>(FindObjectsInactive.Include))
#else
            foreach (var demo in Object.FindObjectsByType<Ux.UI.UGUIVirtualTreeDemo>(FindObjectsInactive.Include, FindObjectsSortMode.None))
#endif
                if (IsDemoFor(demo, component)) return true;
            return false;
        }

        private static bool IsDemoFor(Ux.UI.UGUIVirtualTreeDemo demo, UIVirtualListComponent component)
        {
            if (!demo.enabled) return false;
            var reference = new SerializedObject(demo).FindProperty("_list").objectReferenceValue;
            return reference == component || (reference == null && demo.gameObject == component.gameObject);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("脚本", MonoScript.FromMonoBehaviour((MonoBehaviour)target), typeof(MonoScript), false);

            using (new EditorGUI.DisabledScope(Application.isPlaying))
            {
                DrawConfigurationFields();
            }
            serializedObject.ApplyModifiedProperties();
            DrawUpgradeHint();

            if (Application.isPlaying)
            {
                EditorGUILayout.HelpBox("运行中配置只读。请退出运行后修改；视口大小变化会自动重新计算容量。", MessageType.Info);
                var component = (UIVirtualListComponent)target;
                if (component.ListType == UIVirtualListType.Tree && component.TryGetTreeAdapter(out var adapter))
                {
                    EditorGUILayout.LabelField("树节点总数", adapter.TotalNodeCount.ToString());
                    EditorGUILayout.LabelField("展开后的行数", adapter.VisibleCount.ToString());
                    if (!adapter.OwnsCurrentData)
                        EditorGUILayout.HelpBox("树投影已被底层直接数据调用替换，请重新 SetTreeRoots。", MessageType.Warning);
                }
                else if (component.ListType == UIVirtualListType.Grouped && component.TryGetGroupAdapter(out var groups))
                {
                    EditorGUILayout.LabelField("分组数", groups.GroupCount.ToString());
                    EditorGUILayout.LabelField("业务条数", groups.DataCount.ToString());
                    EditorGUILayout.LabelField("当前吸顶分组", component.CurrentStickyGroupId ?? "无");
                    if (!groups.OwnsCurrentData) EditorGUILayout.HelpBox("分组投影被底层直接修改，请重新 SetGroups。", MessageType.Warning);
                }
                else if (component.ListType == UIVirtualListType.Paged)
                {
                    if (component.TryGetPagedAdapter(out var pager))
                    {
                        EditorGUILayout.LabelField("已加载业务条数", pager.LoadedCount.ToString());
                        EditorGUILayout.LabelField("下一页（从0开始）", pager.NextPageIndex.ToString());
                        EditorGUILayout.LabelField("分页状态", pager.State.ToString());
                        if (!pager.OwnsCurrentData) EditorGUILayout.HelpBox("分页投影被底层修改，请 RefreshPagesAsync 重新接管。", MessageType.Warning);
                    }
                    else EditorGUILayout.HelpBox("尚未绑定分页函数，请调用 SetPageLoader，或使用 Create UI Paging Demo 菜单。", MessageType.Info);
                }
                else EditorGUILayout.LabelField("数据条数", component.Count.ToString());
                if (component.IsInitialized)
                {
                    EditorGUILayout.LabelField("实际初始尺寸", component.ResolvedItemSize.ToString("F1"));
                    if (component.AllowMultiple)
                        EditorGUILayout.LabelField("实际每行/列数量", component.ActualCountPerLine.ToString());
                    if (component.IncrementalCreate)
                        EditorGUILayout.LabelField("待生成 Item", component.IsFilling ? component.PendingCreateCount.ToString() : "0（已完成）");
                }
            }
            else
            {
                DrawPreview();
            }
        }

private sealed class InspectorState
        {
            public bool MixedTypes;
            public bool Tree;
            public bool Paged;
            public bool Grouped;
            public bool Flat;
            public bool SingleVertical;
            public bool Vertical;
            public bool Multiple;
            public bool LoopOn;
            public bool CarouselOn;
            public bool Variable;
        }

        private InspectorState ReadState()
        {
            var listType = serializedObject.FindProperty("_listType");
            bool mixed = listType.hasMultipleDifferentValues;
            int type = listType.intValue;
            bool tree = !mixed && type == (int)UIVirtualListType.Tree;
            bool grouped = !mixed && type == (int)UIVirtualListType.Grouped;
            bool paged = !mixed && type == (int)UIVirtualListType.Paged;
            bool flat = !mixed && type == (int)UIVirtualListType.Flat;
            bool singleVertical = tree || grouped;
            var axis = serializedObject.FindProperty("_axis");
            var multiple = serializedObject.FindProperty("_allowMultiple");
            var loop = serializedObject.FindProperty("_loopEnabled");
            var snap = serializedObject.FindProperty("_carouselSnapMode");
            var mode = serializedObject.FindProperty("_layoutMode");
            bool isMultiple = multiple.boolValue;
            return new InspectorState
            {
                MixedTypes = mixed,
                Tree = tree,
                Paged = paged,
                Grouped = grouped,
                Flat = flat,
                SingleVertical = singleVertical,
                Vertical = singleVertical || axis.intValue == (int)UIVirtualListAxis.Vertical,
                Multiple = isMultiple,
                LoopOn = !singleVertical && !paged && !isMultiple &&
                    !loop.hasMultipleDifferentValues && loop.boolValue,
                CarouselOn = !singleVertical && !isMultiple &&
                    !snap.hasMultipleDifferentValues &&
                    snap.intValue != (int)UIVirtualCarouselSnapMode.None,
                Variable = mode.intValue == (int)UIVirtualListLayoutMode.VariableLinear,
            };
        }

        private string UnitLabel(InspectorState state)
        {
            var axis = serializedObject.FindProperty("_axis");
            return axis.hasMultipleDifferentValues ? "行/列" : state.Vertical ? "列" : "行";
        }

        private void DrawConfigurationFields()
        {
            Field("_scrollRect", "Scroll Rect", "拖入拥有 Viewport / Content 的 ScrollRect。");
            DrawListTypeBlock();
            DrawListTypeSpecificBlock();
            DrawLayoutBlock();            
            DrawScrollBehaviorBlock();            
            DrawBatchBlock();
            DrawTemplateBlock();
        }

        private void DrawListTypeBlock()
        {
            var listType = serializedObject.FindProperty("_listType");
            bool oldMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = listType.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int type = EditorGUILayout.Popup("列表类型",
                Mathf.Clamp(listType.intValue, 0, ListTypes.Length - 1), ListTypes);
            EditorGUI.showMixedValue = oldMixed;
            if (EditorGUI.EndChangeCheck())
            {
                listType.intValue = type;
                serializedObject.FindProperty("_listTypeConfigured").boolValue = true;
            }
        }

        private void DrawListTypeSpecificBlock()
        {
            var state = ReadState();
            if (state.Tree || state.MixedTypes)
            {
                Field("_treeToggleOnClick", "点击节点展开/折叠", "自动切换后再触发 ItemClicked；业务回调不要再 Toggle 一次。");                
            }
            if (state.Paged || state.MixedTypes)
            {
                Field("_pageSize", "每页数量", "请求页号从 0 开始，业务加载器通过 SetPageLoader 提供。");
                Field("_autoLoadPages", "接近末尾自动加载", "只根据实际视口判断，不使用 Buffer 范围；失败后不会无限自动重试。");
                var auto = serializedObject.FindProperty("_autoLoadPages");
                if (auto.boolValue || auto.hasMultipleDifferentValues)
                    Field("_pagePreloadItems", "预加载项数", "距离当前已加载内容末尾还剩多少条业务数据时请求下一页，不是 UI 像素。");
                Field("_pageStatusClick", "点击状态项加载/重试", "状态项自动处理时不触发业务 ItemClicked，避免同步返回后旧索引指向另一条数据。");                
            }
            if (state.Grouped || state.MixedTypes)
            {
                Field("_showEmptyGroups", "显示空分组组头", "关闭时空分组不产生可见行，分组 Id 仍可查询。");
                Field("_stickyGroupHeaders", "组头吸顶", "创建独立显示副本，下一组到来时顶出旧组头；不移动真实组头，不拦截滚动输入。");                
            }
        }

        private void DrawLayoutBlock()
        {
            var state = ReadState();
            var axis = serializedObject.FindProperty("_axis");
            if (!state.SingleVertical)
                Field("_axis", "滚动方向", "Vertical：竖向滚动；Horizontal：横向滚动。");
            else
                EditorGUILayout.LabelField("滚动方向", state.Grouped ? "竖向（分组单列）" : "竖向（树形单列）");

            var mode = serializedObject.FindProperty("_layoutMode");
            bool oldMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mode.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int selected = EditorGUILayout.Popup("子项尺寸", mode.intValue == 1 ? 1 : 0, SizeModes);
            EditorGUI.showMixedValue = oldMixed;
            if (EditorGUI.EndChangeCheck())
                mode.intValue = selected;
            bool variable = mode.intValue == (int)UIVirtualListLayoutMode.VariableLinear;

            if (!variable)
            {
                Field("_itemSizeMode", "尺寸来源", "Custom 自定义；FromTemplate 读取默认模板根节点尺寸。");
                var sizeMode = serializedObject.FindProperty("_itemSizeMode");
                if (sizeMode.hasMultipleDifferentValues || sizeMode.intValue == (int)UIVirtualListItemSizeMode.Custom)
                    Field("_itemSize", "子项尺寸", "固定尺寸下作为精确宽高。");
            }
            DrawMeasureBlock();
            var multiple = serializedObject.FindProperty("_allowMultiple");
            string unit = UnitLabel(state);
            if (!state.SingleVertical)
                Field("_allowMultiple", "启用多" + unit, "关闭就是单行/单列；开启后根据视口可用空间自动换行。");

            if (!state.SingleVertical && (multiple.boolValue || multiple.hasMultipleDifferentValues))
            {
                Field("_gridSpacing", "间距（X 水平 / Y 垂直）", "相邻 Item 的水平间距和相邻行的垂直间距。");
                Field("_gridCount", "最多" + unit + "数", "0 表示不限制，只按视口可用空间计算；大于 0 时按上限并在空间不足时自动减少。");
            }
            if (state.SingleVertical || !multiple.boolValue || multiple.hasMultipleDifferentValues)
                Field("_spacing", axis.hasMultipleDifferentValues ? "主轴间距" : state.Vertical ? "垂直间距" : "水平间距", "仅在单行/单列模式下使用。");
            Field("_bufferSize", "视口外缓冲", "视口前后各预留的 UI 布局距离，不是 Item 数量。");
            DrawRenderOrder(multiple.boolValue, state.SingleVertical);
            Field("_selectionMode", "选择模式", "选择按数据索引保存，滚动复用不会丢失。OnlyView 渲染时用 IsSelected 画选中态。");
        }

        private void DrawScrollBehaviorBlock()
        {
            var state = ReadState();
            var snap = serializedObject.FindProperty("_carouselSnapMode");
            if (!state.SingleVertical && !state.Multiple)
            {
                bool mixedSnap = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = snap.hasMultipleDifferentValues;
                EditorGUI.BeginChangeCheck();
                int snapSelected = EditorGUILayout.Popup("吸附效果",
                    Mathf.Clamp(snap.intValue, 0, CarouselSnapModes.Length - 1), CarouselSnapModes);
                EditorGUI.showMixedValue = mixedSnap;
                if (EditorGUI.EndChangeCheck())
                    snap.intValue = snapSelected;
                if (snapSelected != (int)UIVirtualCarouselSnapMode.None)
                    Field("_carouselSnapDuration", "吸附时长(秒)", "0 表示立即对齐；默认 0.2。");
            }

            var loop = serializedObject.FindProperty("_loopEnabled");
            bool loopOn = false;
            if ((state.Flat || state.MixedTypes) && !state.Multiple)
            {
                Field("_loopEnabled", "循环模式", "单列/单行内容按周期循环；内容长度必须大于视口。");
                loopOn = !loop.hasMultipleDifferentValues && loop.boolValue;              
            }

            if (!loopOn)
                Field("_disableScrollWhenContentFits", "小于视口时禁止拖动",
                    "内容长度小于视口时关闭 ScrollRect 的拖动与惯性（含弹性回弹）；超出后自动恢复。默认开启。");

            bool carouselOn = !state.SingleVertical && !state.Multiple &&
                !snap.hasMultipleDifferentValues &&
                snap.intValue != (int)UIVirtualCarouselSnapMode.None;
            if ((state.Flat || state.MixedTypes) && !loopOn && !carouselOn)
                Field("_centerWhenContentFits", "小于视口时整体居中",
                    "内容长度小于视口时，整块内容在主轴和交叉轴上居中；超出后恢复普通布局。可变尺寸在测量收敛后一次性应用。");
            DrawPaddingBlock();           
            DrawNestedScrollSettings();
            
        }

        private void DrawPaddingBlock()
        {
            var state = ReadState();
            var loop = serializedObject.FindProperty("_loopEnabled");
            bool loopOn = (state.Flat || state.MixedTypes) && !state.Multiple &&
                !loop.hasMultipleDifferentValues && loop.boolValue;
            if (loopOn) return;
            Field("_paddingStart", "起点留白", "滚动主轴起点的留白。");
            Field("_paddingEnd", "终点留白", "滚动主轴终点的留白。");
        }

        private void DrawBatchBlock()
        {
            Field("_incrementalCreate", "分批生成", "首次填充时按批次逐帧创建 Item，避免一屏十几项同帧实例化造成峰值。池热（分页/刷新）时自动走同步。");
            var incremental = serializedObject.FindProperty("_incrementalCreate");
            if (incremental.boolValue || incremental.hasMultipleDifferentValues)
            {
                Field("_batchIntervalMs", "批次间隔(毫秒)", "两批之间的最小间隔；0 表示每帧都可以补一批。");
                Field("_batchSize", "每批数量", "一批最多创建几项。");
                Field("_initialCount", "首帧创建数量", ">0：先同步建这么多再分批；0：首帧不建，等一个批次间隔后开始；-1：跟随每批数量，第一批立即执行。");
                Field("_frameBudgetMs", "单批耗时上限(毫秒)", "0 表示不限制；防止个别重 Item 把整批拖到掉帧。超预算时仍会建完当前项。");
            }
            Field("_keepEndOnChange", "在末尾时保持贴底", "数据增删或 Item 变高/视口变化前已在末尾才跟随；浏览历史时不强制跳底。");
        }

        private void DrawMeasureBlock()
        {          
            var state = ReadState();
            var mode = serializedObject.FindProperty("_layoutMode");
            if (!state.Variable && !mode.hasMultipleDifferentValues) return;
            var loop = serializedObject.FindProperty("_loopEnabled");
            bool loopOn = (state.Flat || state.MixedTypes) && !state.Multiple &&
                !loop.hasMultipleDifferentValues && loop.boolValue;
            if (!loopOn)
                Field("_preserveScrollAnchor", "尺寸变化时重定位", "重排后仍守住首个可见 Item 的视口偏移；关闭则恢复绝对滚动位置。");
                 if (!state.SingleVertical && !state.Paged)            
            Field("_applyRelationsOnMeasure", "启用关联系统",
                "测量前同步应用 Item 子树内的 UIRelation，用于高度/宽度由关联推导的模板。模板没有关联时关闭。");
        }

        private void DrawTemplateBlock()
        {
            var state = ReadState();
            var multiple = serializedObject.FindProperty("_allowMultiple");
            Field("_itemTemplates", "Item模板", "可混合配置场景对象和 Project Prefab。");
            Field("_defaultItemType", "默认模板", "未设置回调时使用的模板，也是自动尺寸的来源。");
            DrawEmptyTemplateCleanup();
            if (!serializedObject.isEditingMultipleObjects)
                DrawSizeHints(!state.SingleVertical && multiple.boolValue, state.Vertical, state.Variable);
        }

        private int _previewCount = 12;

        private void DrawPreview()
        {
            if (serializedObject.isEditingMultipleObjects) return;
            EditorGUILayout.Space();
            var component = (UIVirtualListComponent)target;
            var listType = (UIVirtualListType)serializedObject.FindProperty("_listType").intValue;
            if (listType != UIVirtualListType.Flat)
                EditorGUILayout.HelpBox("树形/分组/分页按普通列表的摆放方式预览，不包含状态项与缩进。", MessageType.None);
            _previewCount = EditorGUILayout.IntSlider("预览项数", _previewCount, 1, 50);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("生成 / 刷新预览"))
                {
                    int built = UIVirtualListEditorPreview.Build(component, _previewCount);
                    if (built == 0)
                        Debug.LogWarning("预览需要 ScrollRect 的 Content 以及至少一个 RectTransform 模板。", component);
                }
                using (new EditorGUI.DisabledScope(!UIVirtualListEditorPreview.HasPreview(component)))
                {
                    if (GUILayout.Button("清除预览"))
                        UIVirtualListEditorPreview.Clear(component);
                }
            }
            EditorGUILayout.HelpBox("预览对象带 DontSave 标记，不会写入 Prefab 或场景，进入 Play 前自动清除。预览不改 Content 尺寸，滚动范围仍是原配置。", MessageType.None);
        }

        private void DrawNestedScrollSettings()
        {
            var enabled = serializedObject.FindProperty("_enableNestedScroll");
            bool mixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = enabled.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            bool value = EditorGUILayout.Toggle("滚动穿透", enabled.boolValue);
            EditorGUI.showMixedValue = mixed;
            if (EditorGUI.EndChangeCheck())
                enabled.boolValue = value;

            if (enabled.hasMultipleDifferentValues || !enabled.boolValue)
                return;

            Field("_allowEdgeHandoff", "穿透接力",
                "开启后本列表滚到边界时，把剩余手势交给父链上最近的可拖同方向列表。通常开在会先滚到边界的内层；默认关闭。");

            if (serializedObject.isEditingMultipleObjects)
                return;

            var scroll = serializedObject.FindProperty("_scrollRect").objectReferenceValue as ScrollRect;
            if (scroll == null || !serializedObject.FindProperty("_allowEdgeHandoff").boolValue)
                return;

            if (!(scroll is UIVirtualListScrollRect))
            {
                EditorGUILayout.HelpBox(
                    "边界接力需要 UIVirtualListScrollRect，当前是普通 ScrollRect，接力不会生效。请先升级滚动组件，或关闭边界接力。",
                    MessageType.Error);
                return;
            }

            if (scroll.movementType != ScrollRect.MovementType.Clamped)
            {
                EditorGUILayout.HelpBox(
                    $"边界接力只在 Movement Type = Clamped 时生效；当前为 {scroll.movementType}。" +
                    "Elastic 会继续回弹位移，Unrestricted 没有滚动边界。请改为 Clamped，或关闭边界接力。",
                    MessageType.Error);
            }
        }

        private void DrawUpgradeHint()
        {
            var current = (UIVirtualListComponent)target;
            if (serializedObject.isEditingMultipleObjects ||
                current.ScrollRect == null || current.ScrollRect is UIVirtualListScrollRect)
                return;
            EditorGUILayout.HelpBox("若拖拽期间会增删数据、改变 Item 尺寸或视口容量，建议升级滚动组件，避免拖拽起点回跳和伪速度。", MessageType.Warning);
            using (new EditorGUI.DisabledScope(Application.isPlaying || current.ScrollRect.GetType() != typeof(ScrollRect)))
            {
                if (GUILayout.Button("升级 ScrollRect（保留配置和场景引用）"))
                {
                    UIVirtualListScrollRectUpgrade.Upgrade(current.ScrollRect);
                    serializedObject.Update();
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawSizeHints(bool multiple, bool vertical, bool variable)
        {
            Vector2 size = serializedObject.FindProperty("_itemSize").vector2Value;
            if (serializedObject.FindProperty("_itemSizeMode").intValue == (int)UIVirtualListItemSizeMode.FromTemplate)
            {
                var entries = serializedObject.FindProperty("_itemTemplates");
                int id = serializedObject.FindProperty("_defaultItemType").intValue;
                GameObject template = null;
                for (int i = 0; i < entries.arraySize; i++)
                {
                    var entry = entries.GetArrayElementAtIndex(i);
                    if (entry.FindPropertyRelative("TypeId").intValue == id)
                    {
                        template = entry.FindPropertyRelative("Template").objectReferenceValue as GameObject;
                        break;
                    }
                }
                if (template == null || !(template.transform is RectTransform rect))
                {
                    EditorGUILayout.HelpBox("请为默认类型指定一个 RectTransform 模板，以便读取尺寸。", MessageType.Warning);
                    return;
                }
                size = rect.rect.size;
            }
            if (size.x <= 0f || size.y <= 0f || float.IsNaN(size.x) || float.IsNaN(size.y) ||
                float.IsInfinity(size.x) || float.IsInfinity(size.y))
            {
                EditorGUILayout.HelpBox("Item 宽高必须为有限正数。零尺寸模板请设置根尺寸，或改用 Custom。", MessageType.Error);
                return;
            }
            if (!multiple)
                return;
            var spacing = serializedObject.FindProperty("_gridSpacing").vector2Value;
            int cap = serializedObject.FindProperty("_gridCount").intValue;
            if (spacing.x < 0 || spacing.y < 0 || float.IsNaN(spacing.x) ||
                float.IsNaN(spacing.y) || float.IsInfinity(spacing.x) || float.IsInfinity(spacing.y))
            {
                EditorGUILayout.HelpBox("间距必须为有限非负数。", MessageType.Error);
                return;
            }
            var scroll = serializedObject.FindProperty("_scrollRect").objectReferenceValue as ScrollRect;
            if (scroll == null || scroll.viewport == null)
                return;
            float available = vertical ? scroll.viewport.rect.width : scroll.viewport.rect.height;
            float cross = vertical ? size.x : size.y;
            int count = UIFlowLayout.CalculateCountPerLine(available, cross, vertical ? spacing.x : spacing.y, true, cap);
            EditorGUILayout.LabelField(vertical ? "当前视口可排列数" : "当前视口可排行数", count.ToString());
            if (available > 0f && cross > available)
                EditorGUILayout.HelpBox("单个 Item 已超过视口空间，将保留一行/列且可能被裁剪；布局不会自动缩小 Item。", MessageType.Warning);
        }

        private void DrawEmptyTemplateCleanup()
        {
            var entries = serializedObject.FindProperty("_itemTemplates");
            int empty = 0;
            for (int i = 0; i < entries.arraySize; i++)
                if (entries.GetArrayElementAtIndex(i)
                        .FindPropertyRelative("Template").objectReferenceValue == null)
                    empty++;
            if (empty == 0) return;
            EditorGUILayout.HelpBox($"有 {empty} 个模板槽位没有指定对象，它们不会参与预览或运行。", MessageType.Warning);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("清理空模板", EditorStyles.miniButton, GUILayout.Width(96f)))
                {
                    for (int i = entries.arraySize - 1; i >= 0; i--)
                        if (entries.GetArrayElementAtIndex(i)
                                .FindPropertyRelative("Template").objectReferenceValue == null)
                            entries.DeleteArrayElementAtIndex(i);
                    serializedObject.ApplyModifiedProperties();
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void Field(string name, string label, string tooltip)
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty(name), new GUIContent(label, tooltip), true);
        }

        private void DrawRenderOrder(bool multiple, bool singleVertical)
        {
            // 等距网格相邻项不重叠，中心排序看不出任何差异，多列时不提供这两项。
            bool centerAvailable = singleVertical || !multiple;
            var property = serializedObject.FindProperty("_renderOrder");
            int value = property.intValue;
            if (!centerAvailable && value > (int)Ux.UIVirtualListRenderOrder.Reverse)
            {
                EditorGUILayout.HelpBox("多列网格下相邻项不重叠，「从中心向两侧」没有可见差异，请改选正序或倒序。", MessageType.Warning);
                return;
            }

            string[] labels = centerAvailable ? RenderOrdersWithCenter : RenderOrders;
            bool mixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int selected = EditorGUILayout.Popup("渲染顺序", Mathf.Clamp(value, 0, labels.Length - 1), labels);
            EditorGUI.showMixedValue = mixed;
            if (EditorGUI.EndChangeCheck())
                property.intValue = selected;
        }
    }
}
