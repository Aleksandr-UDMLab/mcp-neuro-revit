// [ai-assisted]
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;
using Neuro.RevitMcp.Wire;
using Drawing = System.Drawing;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Универсальные команды UI Automation для окон текущего процесса Revit.
    /// </summary>
    internal static class UiAutomationTools
    {
        private static readonly ConcurrentDictionary<string, AutomationElement> Elements = new ConcurrentDictionary<string, AutomationElement>();

        public static JsonValue ListWindows()
        {
            var windows = JsonValue.Array();
            foreach (var window in TopWindows())
            {
                windows.Add(Describe(window, includeChildren: false, depth: 0, maxDepth: 0, budget: new Budget(1000)));
            }

            var body = JsonValue.Object();
            body.Set("windows", windows);
            return body;
        }

        public static JsonValue GetTree(JsonValue arguments)
        {
            var window = ResolveWindow(arguments);
            var maxDepth = Math.Max(1, arguments.GetInt32("maxDepth") ?? 5);
            var maxNodes = Math.Max(1, Math.Min(arguments.GetInt32("maxNodes") ?? 500, 3000));
            var budget = new Budget(maxNodes);
            var tree = Describe(window, includeChildren: true, depth: 0, maxDepth: maxDepth, budget: budget);
            var body = JsonValue.Object();
            body.Set("tree", tree);
            body.Set("truncated", JsonValue.FromBoolean(budget.Exhausted));
            return body;
        }

        public static JsonValue GetState(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            var body = JsonValue.Object();
            body.Set("element", Describe(element, includeChildren: false, depth: 0, maxDepth: 0, budget: new Budget(100)));
            return body;
        }

        public static JsonValue Find(JsonValue arguments)
        {
            var element = FindBySelector(arguments);
            var body = JsonValue.Object();
            body.Set("found", JsonValue.FromBoolean(element is not null));
            if (element is not null)
            {
                body.Set("element", Describe(element, includeChildren: false, depth: 0, maxDepth: 0, budget: new Budget(100)));
            }

            return body;
        }

        public static JsonValue Click(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            object pattern;
            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern))
            {
                ((InvokePattern)pattern).Invoke();
                return ActionResult(element, "invoke");
            }

            ClickMouse(element);
            return ActionResult(element, "mouse");
        }

        public static JsonValue Toggle(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            object pattern;
            if (!element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
            {
                throw new InvalidOperationException("Элемент не поддерживает TogglePattern.");
            }

            ((TogglePattern)pattern).Toggle();
            return ActionResult(element, "toggle");
        }

        public static JsonValue Select(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            var itemName = arguments.GetString("itemName") ?? arguments.GetString("value");
            if (string.IsNullOrWhiteSpace(itemName))
            {
                var directAction = SelectElement(element);
                return ActionResult(element, directAction);
            }

            var expanded = false;
            object expandPatternObject;
            ExpandCollapsePattern expandPattern = null;
            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out expandPatternObject))
            {
                expandPattern = (ExpandCollapsePattern)expandPatternObject;
                if (expandPattern.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                {
                    expandPattern.Expand();
                    expanded = true;
                }
            }

            var item = FindSelectableNamedItem(element, itemName);
            if (item is null)
            {
                throw new InvalidOperationException("Элемент списка '" + itemName + "' не найден.");
            }

            var action = SelectElement(item);
            if (action == "select" && RequiresMouseActivation(element, item))
            {
                if (TryActivateWin32ListBoxSelection(element))
                {
                    action = "select-activate-message";
                }
                else
                {
                    ClickMouse(item);
                    action = "select-activate";
                }
            }

            if (expanded && expandPattern is not null && arguments.GetBoolean("collapseAfterSelect") != false)
            {
                try
                {
                    expandPattern.Collapse();
                }
                catch (InvalidOperationException)
                {
                    // Некоторые выпадающие списки закрываются сразу после выбора.
                }
            }

            var body = ActionResult(item, action == "select" ? "select-item" : action + "-item");
            body.Set("selectedName", JsonValue.String(SafeString(() => item.Current.Name)));
            return body;
        }

        public static JsonValue SetValue(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            var value = arguments.GetString("value");
            if (value is null)
            {
                throw new InvalidOperationException("Нужно поле value.");
            }

            object pattern;
            if (!element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
            {
                throw new InvalidOperationException("Элемент не поддерживает ValuePattern. Для ComboBox используйте ui_select.");
            }

            ((ValuePattern)pattern).SetValue(value);
            return ActionResult(element, "set-value");
        }

        public static JsonValue Scroll(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            var direction = (arguments.GetString("direction") ?? "down").Trim().ToLowerInvariant();
            var large = string.Equals(arguments.GetString("amount"), "large", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(arguments.GetString("amount"), "page", StringComparison.OrdinalIgnoreCase);
            object pattern;
            if (!element.TryGetCurrentPattern(ScrollPattern.Pattern, out pattern))
            {
                object scrollItem;
                if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out scrollItem))
                {
                    ((ScrollItemPattern)scrollItem).ScrollIntoView();
                    return ActionResult(element, "scroll-into-view");
                }

                throw new InvalidOperationException("Элемент не поддерживает ScrollPattern.");
            }

            var horizontal = ScrollAmount.NoAmount;
            var vertical = ScrollAmount.NoAmount;
            switch (direction)
            {
                case "up":
                    vertical = large ? ScrollAmount.LargeDecrement : ScrollAmount.SmallDecrement;
                    break;
                case "down":
                    vertical = large ? ScrollAmount.LargeIncrement : ScrollAmount.SmallIncrement;
                    break;
                case "left":
                    horizontal = large ? ScrollAmount.LargeDecrement : ScrollAmount.SmallDecrement;
                    break;
                case "right":
                    horizontal = large ? ScrollAmount.LargeIncrement : ScrollAmount.SmallIncrement;
                    break;
                default:
                    throw new InvalidOperationException("direction должен быть up, down, left или right.");
            }

            ((ScrollPattern)pattern).Scroll(horizontal, vertical);
            return ActionResult(element, "scroll");
        }

        public static JsonValue BringIntoView(JsonValue arguments)
        {
            var element = ResolveElement(arguments);
            object pattern;
            if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out pattern))
            {
                ((ScrollItemPattern)pattern).ScrollIntoView();
                return ActionResult(element, "bring-into-view");
            }

            element.SetFocus();
            return ActionResult(element, "focus");
        }

        public static JsonValue Screenshot(JsonValue arguments)
        {
            AutomationElement targetElement;
            var rectangle = ResolveScreenshotRectangle(arguments, out targetElement);
            if (rectangle.IsEmpty || rectangle.Width < 1 || rectangle.Height < 1)
            {
                throw new InvalidOperationException("У цели нет видимой области для снимка.");
            }

            var filePath = ScreenshotFiles.NormalizePngPath(arguments.GetString("filePath"), "revit-ui");
            var x = (int)Math.Round(rectangle.X);
            var y = (int)Math.Round(rectangle.Y);
            var width = Math.Max(1, (int)Math.Round(rectangle.Width));
            var height = Math.Max(1, (int)Math.Round(rectangle.Height));
            if (targetElement is not null)
            {
                BringElementWindowToFront(targetElement);
                EnsurePointInCurrentProcess(x + width / 2, y + height / 2, "целевая область перекрыта окном другого процесса");
            }

            using (var bitmap = new Drawing.Bitmap(width, height))
            using (var graphics = Drawing.Graphics.FromImage(bitmap))
            {
                graphics.CopyFromScreen(x, y, 0, 0, new Drawing.Size(width, height), Drawing.CopyPixelOperation.SourceCopy);
                bitmap.Save(filePath, Drawing.Imaging.ImageFormat.Png);
            }

            var body = JsonValue.Object();
            body.Set("action", JsonValue.String("screenshot"));
            body.Set("filePath", JsonValue.String(filePath));
            body.Set("x", JsonValue.FromNumber(x));
            body.Set("y", JsonValue.FromNumber(y));
            body.Set("width", JsonValue.FromNumber(width));
            body.Set("height", JsonValue.FromNumber(height));
            return body;
        }

        private static System.Windows.Rect ResolveScreenshotRectangle(JsonValue arguments, out AutomationElement targetElement)
        {
            targetElement = null;
            var x = arguments.GetDouble("x");
            var y = arguments.GetDouble("y");
            var width = arguments.GetDouble("width");
            var height = arguments.GetDouble("height");
            if (x is not null || y is not null || width is not null || height is not null)
            {
                if (x is null || y is null || width is null || height is null)
                {
                    throw new InvalidOperationException("Область задаётся вместе: x, y, width, height.");
                }

                return new System.Windows.Rect(x.Value, y.Value, width.Value, height.Value);
            }

            var target = (arguments.GetString("target") ?? string.Empty).Trim().ToLowerInvariant();
            if (target.Length == 0 &&
                string.IsNullOrWhiteSpace(arguments.GetString("handle")) &&
                string.IsNullOrWhiteSpace(arguments.GetString("windowHandle")) &&
                string.IsNullOrWhiteSpace(arguments.GetString("windowTitle")) &&
                string.IsNullOrWhiteSpace(arguments.GetString("automationId")) &&
                string.IsNullOrWhiteSpace(arguments.GetString("name")))
            {
                target = "revit";
            }

            if (target is "screen" or "desktop" or "monitor")
            {
                return new System.Windows.Rect(
                    System.Windows.SystemParameters.VirtualScreenLeft,
                    System.Windows.SystemParameters.VirtualScreenTop,
                    System.Windows.SystemParameters.VirtualScreenWidth,
                    System.Windows.SystemParameters.VirtualScreenHeight);
            }

            if (target == "revit")
            {
                targetElement = TopWindows()
                    .OrderByDescending(window =>
                    {
                        var rectangle = window.Current.BoundingRectangle;
                        return rectangle.Width * rectangle.Height;
                    })
                    .FirstOrDefault();
                if (targetElement is null)
                {
                    throw new InvalidOperationException("Окно Revit не найдено.");
                }

                return targetElement.Current.BoundingRectangle;
            }

            if (!string.IsNullOrWhiteSpace(arguments.GetString("handle")) || target is "element" or "control")
            {
                targetElement = ResolveElement(arguments);
                return targetElement.Current.BoundingRectangle;
            }

            targetElement = ResolveWindow(arguments);
            return targetElement.Current.BoundingRectangle;
        }

        private static AutomationElement ResolveElement(JsonValue arguments)
        {
            var handle = arguments.GetString("handle") ?? arguments.GetString("elementHandle");
            if (!string.IsNullOrWhiteSpace(handle))
            {
                if (!Elements.TryGetValue(handle, out var cached))
                {
                    throw new InvalidOperationException("Элемент с handle '" + handle + "' не найден. Обновите дерево через ui_get_tree.");
                }

                return cached;
            }

            var found = FindBySelector(arguments);
            if (found is null)
            {
                throw new InvalidOperationException("Элемент не найден. Передайте handle из ui_get_tree или селектор automationId/name.");
            }

            return found;
        }

        private static AutomationElement ResolveWindow(JsonValue arguments)
        {
            var handle = arguments.GetString("windowHandle") ?? arguments.GetString("handle");
            if (!string.IsNullOrWhiteSpace(handle) && Elements.TryGetValue(handle, out var cached))
            {
                return cached;
            }

            var title = arguments.GetString("windowTitle") ?? arguments.GetString("title");
            var windows = TopWindows().ToList();
            if (!string.IsNullOrWhiteSpace(title))
            {
                var exact = windows.FirstOrDefault(window =>
                    string.Equals(SafeString(() => window.Current.Name), title, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    return exact;
                }

                var partial = windows.FirstOrDefault(window =>
                    SafeString(() => window.Current.Name).IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0);
                if (partial is not null)
                {
                    return partial;
                }

                throw new InvalidOperationException("Окно '" + title + "' не найдено.");
            }

            var foreground = GetForegroundWindow();
            if (foreground != IntPtr.Zero)
            {
                var current = windows.FirstOrDefault(window => new IntPtr(window.Current.NativeWindowHandle) == foreground);
                if (current is not null)
                {
                    return current;
                }
            }

            if (windows.Count == 1)
            {
                return windows[0];
            }

            throw new InvalidOperationException("Нужны windowTitle или windowHandle из ui_list_windows.");
        }

        private static AutomationElement FindBySelector(JsonValue arguments)
        {
            var windowTitle = arguments.GetString("windowTitle");
            var roots = new List<AutomationElement>();
            if (!string.IsNullOrWhiteSpace(windowTitle) || !string.IsNullOrWhiteSpace(arguments.GetString("windowHandle")))
            {
                roots.Add(ResolveWindow(arguments));
            }
            else
            {
                roots.AddRange(TopWindows());
            }

            foreach (var root in roots)
            {
                if (Matches(root, arguments))
                {
                    return root;
                }

                var found = FindDescendant(root, arguments, new Budget(3000));
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static AutomationElement FindDescendant(AutomationElement root, JsonValue selector, Budget budget)
        {
            var walker = TreeWalker.ControlViewWalker;
            var child = walker.GetFirstChild(root);
            while (child is not null && budget.Take())
            {
                if (Matches(child, selector))
                {
                    return child;
                }

                var found = FindDescendant(child, selector, budget);
                if (found is not null)
                {
                    return found;
                }

                child = walker.GetNextSibling(child);
            }

            return null;
        }

        private static bool Matches(AutomationElement element, JsonValue selector)
        {
            var automationId = selector.GetString("automationId");
            if (!string.IsNullOrWhiteSpace(automationId) &&
                !string.Equals(SafeString(() => element.Current.AutomationId), automationId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var name = selector.GetString("name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                var currentName = SafeString(() => element.Current.Name);
                var exact = selector.GetBoolean("exact") == true;
                var matches = exact
                    ? string.Equals(currentName, name, StringComparison.OrdinalIgnoreCase)
                    : currentName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!matches)
                {
                    return false;
                }
            }

            var controlType = selector.GetString("controlType");
            if (!string.IsNullOrWhiteSpace(controlType))
            {
                var currentType = SafeString(() => element.Current.ControlType.ProgrammaticName);
                var normalized = controlType.StartsWith("ControlType.", StringComparison.OrdinalIgnoreCase)
                    ? controlType
                    : "ControlType." + controlType;
                if (!string.Equals(currentType, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (selector.GetBoolean("requiresSelectionItem") == true)
            {
                object selectionPattern;
                if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out selectionPattern))
                {
                    return false;
                }
            }

            return !string.IsNullOrWhiteSpace(automationId) || !string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(controlType);
        }

        private static string SelectElement(AutomationElement element)
        {
            object pattern;
            if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
            {
                throw new InvalidOperationException("Элемент не поддерживает SelectionItemPattern.");
            }

            object scrollItemPattern;
            if (element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out scrollItemPattern))
            {
                try
                {
                    ((ScrollItemPattern)scrollItemPattern).ScrollIntoView();
                }
                catch (InvalidOperationException)
                {
                    // Для закрытого выпадающего списка прокрутка недоступна; ниже будет обычный Select.
                }
            }

            try
            {
                ((SelectionItemPattern)pattern).Select();
                return "select";
            }
            catch (InvalidOperationException)
            {
                ClickMouse(element);
                return "select-mouse";
            }
        }

        private static AutomationElement FindSelectableNamedItem(AutomationElement owner, string name)
        {
            var selector = JsonValue.Object();
            selector.Set("name", JsonValue.String(name));
            selector.Set("requiresSelectionItem", JsonValue.FromBoolean(true));
            var candidates = new List<AutomationElement>();
            foreach (var window in TopWindows())
            {
                if (Matches(window, selector))
                {
                    candidates.Add(window);
                }

                CollectDescendants(window, selector, new Budget(1500), candidates, 80);
            }

            CollectDescendants(owner, selector, new Budget(2000), candidates, 80);
            return candidates
                .OrderByDescending(candidate => SelectionCandidateScore(candidate, name))
                .FirstOrDefault();
        }

        private static int SelectionCandidateScore(AutomationElement element, string itemName)
        {
            var score = 0;
            var currentName = SafeString(() => element.Current.Name);
            if (string.Equals(currentName, itemName, StringComparison.OrdinalIgnoreCase))
            {
                score += 60;
            }
            else if (currentName.IndexOf(itemName, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                score += 25;
            }

            if (string.Equals(SafeString(() => element.Current.ControlType.ProgrammaticName), "ControlType.ListItem", StringComparison.OrdinalIgnoreCase))
            {
                score += 100;
            }

            if (!SafeBoolean(() => element.Current.IsOffscreen))
            {
                score += 40;
            }

            if (SafeBoolean(() => element.Current.IsEnabled))
            {
                score += 10;
            }

            if (!string.IsNullOrWhiteSpace(SafeString(() => element.Current.ClassName)))
            {
                score += 5;
            }

            return score;
        }

        private static void CollectDescendants(
            AutomationElement root,
            JsonValue selector,
            Budget budget,
            List<AutomationElement> results,
            int maxResults)
        {
            if (results.Count >= maxResults)
            {
                return;
            }

            var walker = TreeWalker.ControlViewWalker;
            var child = walker.GetFirstChild(root);
            while (child is not null && budget.Take() && results.Count < maxResults)
            {
                if (Matches(child, selector))
                {
                    results.Add(child);
                }

                CollectDescendants(child, selector, budget, results, maxResults);
                child = walker.GetNextSibling(child);
            }
        }

        private static IEnumerable<AutomationElement> TopWindows()
        {
            var processId = Process.GetCurrentProcess().Id;
            var handles = new List<IntPtr>();
            EnumWindows((handle, _) =>
            {
                int windowProcessId;
                GetWindowThreadProcessId(handle, out windowProcessId);
                if (windowProcessId == processId && IsWindowVisible(handle))
                {
                    handles.Add(handle);
                }

                return true;
            }, IntPtr.Zero);

            var seen = new HashSet<long>();
            foreach (var handle in handles)
            {
                AutomationElement element;
                try
                {
                    element = AutomationElement.FromHandle(handle);
                }
                catch
                {
                    continue;
                }

                if (element is null)
                {
                    continue;
                }

                long nativeHandle;
                try
                {
                    nativeHandle = element.Current.NativeWindowHandle;
                }
                catch
                {
                    continue;
                }

                if (seen.Add(nativeHandle))
                {
                    yield return element;
                }
            }
        }

        private static JsonValue Describe(
            AutomationElement element,
            bool includeChildren,
            int depth,
            int maxDepth,
            Budget budget)
        {
            if (!budget.Take())
            {
                budget.Exhausted = true;
                var truncated = JsonValue.Object();
                truncated.Set("truncated", JsonValue.FromBoolean(true));
                return truncated;
            }

            var body = JsonValue.Object();
            var handle = Store(element);
            body.Set("handle", JsonValue.String(handle));
            body.Set("name", JsonValue.String(SafeString(() => element.Current.Name)));
            body.Set("automationId", JsonValue.String(SafeString(() => element.Current.AutomationId)));
            body.Set("controlType", JsonValue.String(SafeString(() => element.Current.ControlType.ProgrammaticName)));
            body.Set("className", JsonValue.String(SafeString(() => element.Current.ClassName)));
            body.Set("isEnabled", JsonValue.FromBoolean(SafeBoolean(() => element.Current.IsEnabled)));
            body.Set("isOffscreen", JsonValue.FromBoolean(SafeBoolean(() => element.Current.IsOffscreen)));
            var rectangle = element.Current.BoundingRectangle;
            var bounds = JsonValue.Object();
            bounds.Set("x", JsonValue.FromNumber(rectangle.X));
            bounds.Set("y", JsonValue.FromNumber(rectangle.Y));
            bounds.Set("width", JsonValue.FromNumber(rectangle.Width));
            bounds.Set("height", JsonValue.FromNumber(rectangle.Height));
            body.Set("bounds", bounds);

            var patterns = JsonValue.Array();
            foreach (var pattern in element.GetSupportedPatterns())
            {
                patterns.Add(JsonValue.String(pattern.ProgrammaticName));
            }

            body.Set("patterns", patterns);
            AddPatternState(body, element);

            if (includeChildren && depth < maxDepth)
            {
                var children = JsonValue.Array();
                var walker = TreeWalker.ControlViewWalker;
                var child = walker.GetFirstChild(element);
                while (child is not null && !budget.Exhausted)
                {
                    children.Add(Describe(child, includeChildren: true, depth: depth + 1, maxDepth: maxDepth, budget: budget));
                    child = walker.GetNextSibling(child);
                }

                body.Set("children", children);
            }

            return body;
        }

        private static void AddPatternState(JsonValue body, AutomationElement element)
        {
            object pattern;
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
            {
                body.Set("value", JsonValue.String(SafeString(() => ((ValuePattern)pattern).Current.Value)));
            }

            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
            {
                body.Set("toggleState", JsonValue.String(SafeString(() => ((TogglePattern)pattern).Current.ToggleState.ToString())));
            }

            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out pattern))
            {
                body.Set("isSelected", JsonValue.FromBoolean(SafeBoolean(() => ((SelectionItemPattern)pattern).Current.IsSelected)));
            }

            if (element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out pattern))
            {
                body.Set("expandCollapseState", JsonValue.String(SafeString(() => ((ExpandCollapsePattern)pattern).Current.ExpandCollapseState.ToString())));
            }

            if (element.TryGetCurrentPattern(ScrollPattern.Pattern, out pattern))
            {
                var scroll = JsonValue.Object();
                scroll.Set("horizontalScrollPercent", JsonValue.FromNumber(SafeDouble(() => ((ScrollPattern)pattern).Current.HorizontalScrollPercent)));
                scroll.Set("verticalScrollPercent", JsonValue.FromNumber(SafeDouble(() => ((ScrollPattern)pattern).Current.VerticalScrollPercent)));
                scroll.Set("horizontallyScrollable", JsonValue.FromBoolean(SafeBoolean(() => ((ScrollPattern)pattern).Current.HorizontallyScrollable)));
                scroll.Set("verticallyScrollable", JsonValue.FromBoolean(SafeBoolean(() => ((ScrollPattern)pattern).Current.VerticallyScrollable)));
                body.Set("scroll", scroll);
            }
        }

        private static JsonValue ActionResult(AutomationElement element, string action)
        {
            var body = JsonValue.Object();
            body.Set("action", JsonValue.String(action));
            try
            {
                body.Set("element", Describe(element, includeChildren: false, depth: 0, maxDepth: 0, budget: new Budget(100)));
            }
            catch
            {
                body.Set("elementUnavailableAfterAction", JsonValue.FromBoolean(true));
            }

            return body;
        }

        private static string Store(AutomationElement element)
        {
            var handle = "e" + Guid.NewGuid().ToString("N");
            Elements[handle] = element;
            if (Elements.Count > 2000)
            {
                foreach (var key in Elements.Keys.Take(500).ToList())
                {
                    AutomationElement removed;
                    Elements.TryRemove(key, out removed);
                }
            }

            return handle;
        }

        private static string SafeString(Func<string> read)
        {
            try
            {
                return read() ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static bool SafeBoolean(Func<bool> read)
        {
            try
            {
                return read();
            }
            catch
            {
                return false;
            }
        }

        private static double SafeDouble(Func<double> read)
        {
            try
            {
                return read();
            }
            catch
            {
                return 0;
            }
        }

        private static bool TryActivateWin32ListBoxSelection(AutomationElement owner)
        {
            try
            {
                var handle = new IntPtr(owner.Current.NativeWindowHandle);
                if (handle == IntPtr.Zero)
                {
                    return false;
                }

                var parent = GetParent(handle);
                var controlId = GetDlgCtrlID(handle);
                if (parent == IntPtr.Zero || controlId == 0)
                {
                    return false;
                }

                var wParam = unchecked((int)(((uint)controlId & 0xffffU) | ((uint)LbnSelChange << 16)));
                SendMessage(parent, WmCommand, new IntPtr(wParam), handle);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool RequiresMouseActivation(AutomationElement owner, AutomationElement item)
        {
            return string.Equals(SafeString(() => owner.Current.ControlType.ProgrammaticName), "ControlType.List", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(SafeString(() => owner.Current.ClassName), "ListBox", StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(SafeString(() => item.Current.ControlType.ProgrammaticName), "ControlType.ListItem", StringComparison.OrdinalIgnoreCase) &&
                   !SafeBoolean(() => item.Current.IsOffscreen);
        }

        private static void ClickMouse(AutomationElement element)
        {
            double x;
            double y;
            try
            {
                var point = element.GetClickablePoint();
                x = point.X;
                y = point.Y;
            }
            catch (NoClickablePointException)
            {
                var rectangle = element.Current.BoundingRectangle;
                if (rectangle.IsEmpty)
                {
                    throw;
                }

                x = rectangle.X + rectangle.Width / 2;
                y = rectangle.Y + rectangle.Height / 2;
            }

            BringElementWindowToFront(element);
            var clickX = (int)Math.Round(x);
            var clickY = (int)Math.Round(y);
            EnsurePointInCurrentProcess(clickX, clickY, "точка клика перекрыта окном другого процесса");
            SetCursorPos(clickX, clickY);
            mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        }

        private static void BringElementWindowToFront(AutomationElement element)
        {
            var handle = ElementWindowHandle(element);
            if (handle == IntPtr.Zero)
            {
                return;
            }

            ShowWindow(handle, 9);
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            BringWindowToTop(handle);
            SetForegroundWindow(handle);
            Thread.Sleep(120);
        }

        private static IntPtr ElementWindowHandle(AutomationElement element)
        {
            var walker = TreeWalker.ControlViewWalker;
            var current = element;
            while (current is not null)
            {
                try
                {
                    var handle = new IntPtr(current.Current.NativeWindowHandle);
                    if (handle != IntPtr.Zero)
                    {
                        var root = GetAncestor(handle, 2);
                        return root == IntPtr.Zero ? handle : root;
                    }
                }
                catch
                {
                    return IntPtr.Zero;
                }

                current = walker.GetParent(current);
            }

            return IntPtr.Zero;
        }

        private static void EnsurePointInCurrentProcess(int x, int y, string error)
        {
            var handle = WindowFromPoint(new Drawing.Point(x, y));
            if (handle == IntPtr.Zero)
            {
                throw new InvalidOperationException("Невозможно выполнить mouse-действие: " + error + ".");
            }

            int processId;
            GetWindowThreadProcessId(handle, out processId);
            if (processId != Process.GetCurrentProcess().Id)
            {
                throw new InvalidOperationException("Mouse-действие отменено: " + error + ". Поднимите нужное окно Revit на передний план или уберите перекрытие.");
            }
        }

        private const uint MouseEventLeftDown = 0x0002;
        private const uint MouseEventLeftUp = 0x0004;
        private const int WmCommand = 0x0111;
        private const int LbnSelChange = 1;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;

        private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern int GetDlgCtrlID(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr handle, int message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extraInfo);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr handle, int command);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr handle, int flags);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Drawing.Point point);

        [DllImport("user32.dll")]
        private static extern int GetWindowThreadProcessId(IntPtr handle, out int processId);

        private sealed class Budget
        {
            private int _remaining;

            public Budget(int count)
            {
                _remaining = count;
            }

            public bool Exhausted { get; set; }

            public bool Take()
            {
                if (_remaining <= 0)
                {
                    Exhausted = true;
                    return false;
                }

                _remaining--;
                return true;
            }
        }
    }
}
