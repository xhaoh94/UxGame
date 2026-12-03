using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Ux.UI;
using UnityScene = UnityEngine.SceneManagement.Scene;
using UnityEventSystem = UnityEngine.EventSystems.EventSystem;

namespace Ux.Editor
{
    /// <summary>
    /// 生成嵌套虚拟列表示例：外层竖向列表，Item 内嵌横向、竖向、内容不足三种内层列表。
    /// 只更新当前打开的场景，不覆盖磁盘文件；由用户保存。
    /// </summary>
    public static class UIVirtualNestedListDemoSetup
    {
        private const string OuterScrollName = "Nested Outer Scroll View";
        private const string OuterTemplateHName = "[Template] Nested Outer Horizontal";
        private const string OuterTemplateVName = "[Template] Nested Outer Vertical";
        private const string OuterTemplateSName = "[Template] Nested Outer Short";
        private const string InnerTemplateName = "[Template] Inner Item";
        private const string HintName = "Nested Demo Hint";

        [MenuItem("UxGame/工具/UI/虚拟列表/Create UI Nested VirtualList Demo")]
        public static void CreateInCurrentScene()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogWarning("请退出 Play Mode 后再创建嵌套虚拟列表示例。");
                return;
            }

            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded)
                throw new System.InvalidOperationException("当前场景无效。");

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("创建嵌套虚拟列表示例");

            Canvas canvas = null;
            foreach (var root in scene.GetRootGameObjects())
            {
                canvas = root.GetComponentInChildren<Canvas>(true);
                if (canvas != null)
                    break;
            }
            if (canvas == null)
            {
                var canvasObject = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster));
                SceneManager.MoveGameObjectToScene(canvasObject, scene);
                Undo.RegisterCreatedObjectUndo(canvasObject, "创建 Canvas");
                canvas = canvasObject.GetComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            }

            EnsureEventSystem(scene);

            var outerScroll = EnsureOuterScroll(canvas.transform);
            var outerList = outerScroll.GetComponent<UIVirtualListComponent>();
            if (outerList == null)
                outerList = Undo.AddComponent<UIVirtualListComponent>(outerScroll.gameObject);

            var templateH = EnsureOuterTemplate(outerScroll.content, OuterTemplateHName,
                innerHorizontal: true, innerItemSize: new Vector2(120f, 100f));
            var templateV = EnsureOuterTemplate(outerScroll.content, OuterTemplateVName,
                innerHorizontal: false, innerItemSize: new Vector2(520f, 60f));
            var templateS = EnsureOuterTemplate(outerScroll.content, OuterTemplateSName,
                innerHorizontal: false, innerItemSize: new Vector2(520f, 60f));

            ConfigureOuterList(outerList, outerScroll, templateH, templateV, templateS);
            EnsureHint(canvas.transform);

            var demo = canvas.GetComponent<UGUIVirtualNestedListDemo>();
            if (demo == null)
                demo = Undo.AddComponent<UGUIVirtualNestedListDemo>(canvas.gameObject);
            var demoSettings = new SerializedObject(demo);
            demoSettings.FindProperty("_outerList").objectReferenceValue = outerList;
            demoSettings.FindProperty("_outerCount").intValue = 60;
            demoSettings.ApplyModifiedProperties();

            EditorSceneManager.MarkSceneDirty(scene);
            Undo.CollapseUndoOperations(group);
            Selection.activeGameObject = outerScroll.gameObject;
            Debug.Log("已创建嵌套虚拟列表示例：外层竖向 60 项，Item 内嵌横向/竖向/内容不足三种内层列表。" +
                      "请保存场景后运行；如果场景里已有普通列表 Demo，请先禁用或移开它的 ScrollView。", canvas);
        }

        private static UIVirtualListScrollRect EnsureOuterScroll(Transform parent)
        {
            var existing = parent.Find(OuterScrollName);
            if (existing != null && existing.GetComponent<UIVirtualListScrollRect>() != null)
            {
                var existingScroll = existing.GetComponent<UIVirtualListScrollRect>();
                Undo.RecordObject(existingScroll, "重置嵌套外层滚动");
                ConfigureScroll(existingScroll, false, true);
                return existingScroll;
            }

            if (existing != null)
                Undo.DestroyObjectImmediate(existing.gameObject);
            var scroll = CreateScrollView(parent, OuterScrollName, new Vector2(660f, 600f), false, true);
            ((RectTransform)scroll.transform).anchoredPosition = Vector2.zero;
            return scroll;
        }

        private static GameObject EnsureOuterTemplate(Transform content, string name, bool innerHorizontal, Vector2 innerItemSize)
        {
            var existing = content.Find(name);
            if (existing != null)
                Undo.DestroyObjectImmediate(existing.gameObject);

            var item = new GameObject(name, typeof(RectTransform), typeof(Image));
            item.transform.SetParent(content, false);
            Undo.RegisterCreatedObjectUndo(item, "创建嵌套外层模板");
            var rect = (RectTransform)item.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(620f, 220f);
            var background = item.GetComponent<Image>();
            background.color = new Color(0.12f, 0.16f, 0.23f, 0.96f);

            var title = new GameObject("Title", typeof(RectTransform), typeof(Text));
            title.transform.SetParent(item.transform, false);
            var titleRect = (RectTransform)title.transform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0f, 1f);
            titleRect.anchoredPosition = new Vector2(16f, -10f);
            titleRect.sizeDelta = new Vector2(-32f, 26f);
            var titleText = title.GetComponent<Text>();
            titleText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            titleText.fontSize = 20;
            titleText.color = Color.white;
            titleText.alignment = TextAnchor.MiddleLeft;
            titleText.raycastTarget = false;
            titleText.text = "外层 Item";

            var innerScroll = CreateScrollView(item.transform, "Inner Scroll View",
                new Vector2(596f, 150f), innerHorizontal, !innerHorizontal);
            var innerRect = (RectTransform)innerScroll.transform;
            innerRect.anchorMin = innerRect.anchorMax = new Vector2(0f, 1f);
            innerRect.pivot = new Vector2(0f, 1f);
            innerRect.anchoredPosition = new Vector2(12f, -42f);
            innerRect.sizeDelta = new Vector2(596f, 150f);

            var innerItem = CreateInnerItemTemplate(innerScroll.content, innerItemSize);
            var innerList = innerScroll.gameObject.AddComponent<UIVirtualListComponent>();
            ConfigureInnerList(innerList, innerScroll, innerItem,
                innerHorizontal ? UIVirtualListAxis.Horizontal : UIVirtualListAxis.Vertical, innerItemSize);

            item.SetActive(false);
            return item;
        }

        private static GameObject CreateInnerItemTemplate(Transform content, Vector2 size)
        {
            var item = new GameObject(InnerTemplateName, typeof(RectTransform), typeof(Image));
            item.transform.SetParent(content, false);
            Undo.RegisterCreatedObjectUndo(item, "创建内层 Item 模板");
            var rect = (RectTransform)item.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = size;
            item.GetComponent<Image>().color = new Color(0.2f, 0.3f, 0.48f, 1f);

            var label = new GameObject("Text", typeof(RectTransform), typeof(Text));
            label.transform.SetParent(item.transform, false);
            var labelRect = (RectTransform)label.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(8f, 4f);
            labelRect.offsetMax = new Vector2(-8f, -4f);
            var text = label.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 18;
            text.color = Color.white;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.text = "内层 Item";

            item.SetActive(false);
            return item;
        }

        private static UIVirtualListScrollRect CreateScrollView(Transform parent, string name, Vector2 size,
            bool horizontal, bool vertical)
        {
            var root = new GameObject(name, typeof(RectTransform), typeof(UIVirtualListScrollRect));
            root.transform.SetParent(parent, false);
            Undo.RegisterCreatedObjectUndo(root, "创建嵌套滚动视图");
            var rect = (RectTransform)root.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = size;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            viewport.transform.SetParent(root.transform, false);
            var viewportRect = (RectTransform)viewport.transform;
            viewportRect.anchorMin = Vector2.zero;
            viewportRect.anchorMax = Vector2.one;
            viewportRect.sizeDelta = Vector2.zero;
            var viewportImage = viewport.GetComponent<Image>();
            viewportImage.color = new Color(1f, 1f, 1f, 0f);
            viewportImage.raycastTarget = true;

            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(viewport.transform, false);
            var contentRect = (RectTransform)content.transform;
            contentRect.anchorMin = contentRect.anchorMax = new Vector2(0f, 1f);
            contentRect.pivot = new Vector2(0f, 1f);
            contentRect.anchoredPosition = Vector2.zero;
            contentRect.sizeDelta = Vector2.zero;

            var scroll = root.GetComponent<UIVirtualListScrollRect>();
            scroll.viewport = viewportRect;
            scroll.content = contentRect;
            ConfigureScroll(scroll, horizontal, vertical);
            return scroll;
        }

        private static void ConfigureScroll(ScrollRect scroll, bool horizontal, bool vertical)
        {
            scroll.horizontal = horizontal;
            scroll.vertical = vertical;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 20f;
            scroll.inertia = true;
        }

        private static void ConfigureInnerList(UIVirtualListComponent list, ScrollRect scroll,
            GameObject itemTemplate, UIVirtualListAxis axis, Vector2 itemSize)
        {
            var settings = new SerializedObject(list);
            settings.FindProperty("_scrollRect").objectReferenceValue = scroll;
            settings.FindProperty("_enableNestedScroll").boolValue = true;
            settings.FindProperty("_listType").intValue = (int)UIVirtualListType.Flat;
            settings.FindProperty("_listTypeConfigured").boolValue = true;
            settings.FindProperty("_layoutMode").enumValueIndex = (int)UIVirtualListLayoutMode.FixedLinear;
            settings.FindProperty("_axis").enumValueIndex = (int)axis;
            settings.FindProperty("_itemSizeMode").enumValueIndex = (int)UIVirtualListItemSizeMode.Custom;
            settings.FindProperty("_itemSize").vector2Value = itemSize;
            settings.FindProperty("_spacing").floatValue = 8f;
            settings.FindProperty("_paddingStart").floatValue = 8f;
            settings.FindProperty("_paddingEnd").floatValue = 8f;
            settings.FindProperty("_bufferSize").floatValue = 120f;
            settings.FindProperty("_disableScrollWhenContentFits").boolValue = true;
            // 边界接力由内层虚拟列表自己配置；Demo 默认关闭，便于对比默认行为。
            settings.FindProperty("_allowEdgeHandoff").boolValue = false;
            settings.FindProperty("_incrementalCreate").boolValue = false;
            settings.FindProperty("_defaultItemType").intValue = 0;
            var templates = settings.FindProperty("_itemTemplates");
            templates.arraySize = 1;
            var entry = templates.GetArrayElementAtIndex(0);
            entry.FindPropertyRelative("TypeId").intValue = 0;
            entry.FindPropertyRelative("Template").objectReferenceValue = itemTemplate;
            settings.ApplyModifiedProperties();
        }

        private static void ConfigureOuterList(UIVirtualListComponent list, ScrollRect scroll,
            GameObject templateH, GameObject templateV, GameObject templateS)
        {
            var settings = new SerializedObject(list);
            settings.FindProperty("_scrollRect").objectReferenceValue = scroll;
            settings.FindProperty("_enableNestedScroll").boolValue = true;
            settings.FindProperty("_listType").intValue = (int)UIVirtualListType.Flat;
            settings.FindProperty("_listTypeConfigured").boolValue = true;
            settings.FindProperty("_layoutMode").enumValueIndex = (int)UIVirtualListLayoutMode.FixedLinear;
            settings.FindProperty("_axis").enumValueIndex = (int)UIVirtualListAxis.Vertical;
            settings.FindProperty("_itemSizeMode").enumValueIndex = (int)UIVirtualListItemSizeMode.Custom;
            settings.FindProperty("_itemSize").vector2Value = new Vector2(620f, 220f);
            settings.FindProperty("_spacing").floatValue = 12f;
            settings.FindProperty("_paddingStart").floatValue = 12f;
            settings.FindProperty("_paddingEnd").floatValue = 12f;
            settings.FindProperty("_bufferSize").floatValue = 240f;
            settings.FindProperty("_disableScrollWhenContentFits").boolValue = true;
            settings.FindProperty("_incrementalCreate").boolValue = false;
            settings.FindProperty("_defaultItemType").intValue = 0;

            var templates = settings.FindProperty("_itemTemplates");
            templates.arraySize = 3;
            SetTemplate(templates, 0, 0, templateH);
            SetTemplate(templates, 1, 1, templateV);
            SetTemplate(templates, 2, 2, templateS);
            settings.ApplyModifiedProperties();
        }

        private static void SetTemplate(SerializedProperty templates, int arrayIndex, int typeId, GameObject template)
        {
            var entry = templates.GetArrayElementAtIndex(arrayIndex);
            entry.FindPropertyRelative("TypeId").intValue = typeId;
            entry.FindPropertyRelative("Template").objectReferenceValue = template;
        }

        private static void EnsureHint(Transform canvas)
        {
            var existing = canvas.Find(HintName);
            if (existing != null)
                Undo.DestroyObjectImmediate(existing.gameObject);

            var hint = new GameObject(HintName, typeof(RectTransform), typeof(Image));
            hint.transform.SetParent(canvas, false);
            Undo.RegisterCreatedObjectUndo(hint, "创建嵌套示例说明");
            var rect = (RectTransform)hint.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(16f, -16f);
            rect.sizeDelta = new Vector2(660f, 250f);
            var image = hint.GetComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0.55f);
            image.raycastTarget = false;

            var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textObject.transform.SetParent(hint.transform, false);
            var textRect = (RectTransform)textObject.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(12f, 10f);
            textRect.offsetMax = new Vector2(-12f, -10f);

            var text = textObject.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 17;
            text.color = new Color(1f, 0.92f, 0.65f, 1f);
            text.alignment = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            text.text =
                "嵌套虚拟列表验证\n" +
                "1. 内层横向区域横拖：只滚内层\n" +
                "2. 内层横向区域竖拖：滚外层\n" +
                "3. 内层竖向区域竖拖：只滚内层\n" +
                "4. 内层竖向滚到边界后继续竖拖：两层都不动（本次手势不接力）\n" +
                "5. 内容不足的内层区域竖拖：滚外层\n" +
                "6. 先让外层滚动，再竖拖内层：不会切回内层\n" +
                "7. 想验证边界接力：展开模板 → Inner Scroll View，勾选 UIVirtualListComponent 的「边界接力」后重跑";
        }

        private static void EnsureEventSystem(UnityScene scene)
        {
#if UNITY_6000_4_OR_NEWER
            foreach (var system in Object.FindObjectsByType<UnityEventSystem>(FindObjectsInactive.Exclude))
#else
            foreach (var system in Object.FindObjectsByType<UnityEventSystem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
#endif
                if (system.isActiveAndEnabled) return;

            var root = new GameObject("EventSystem", typeof(UnityEventSystem));
            SceneManager.MoveGameObjectToScene(root, scene);
            Undo.RegisterCreatedObjectUndo(root, "创建 UI EventSystem");
#if ENABLE_INPUT_SYSTEM
            var module = Undo.AddComponent<UnityEngine.InputSystem.UI.InputSystemUIInputModule>(root);
            module.AssignDefaultActions();
#else
            Undo.AddComponent<StandaloneInputModule>(root);
#endif
        }
    }
}