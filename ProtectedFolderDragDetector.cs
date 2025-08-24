using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Linq;
using UIA = System.Windows.Automation; // UIA used to capture item name at mousedown & selected tab label

namespace TaktisLiteDLP
{
    /// <summary>
    /// Drag prevention using selection-based source path:
    /// - Reads Explorer selection/dragged item to determine source folder
    /// - If folder is protected, cancels in-flight drag and blocks moves until mouse up
    /// </summary>
    public class ProtectedFolderDragDetector : IDisposable
    {
        #region Win32 & constants (minimal)

        private const int WH_MOUSE_LL    = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP   = 0x0202;
        private const int WM_MOUSEMOVE   = 0x0200;

        private const ushort VK_ESCAPE   = 0x1B;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        // Lower hold; we’ll also fast-trigger as soon as pointer moves beyond drag threshold
        private const int HoldMillis = 220;

        private const uint GA_ROOT = 2;

        // System drag slop metrics
        private const int SM_CXDRAG = 68;
        private const int SM_CYDRAG = 69;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMax);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData, flags, time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT { public uint type; public INPUTUNION U; }

        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION { [FieldOffset(0)] public KEYBDINPUT ki; }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk, wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        private static bool PtInRect(RECT rect, POINT pt)
            => pt.X >= rect.Left && pt.X < rect.Right && pt.Y >= rect.Top && pt.Y < rect.Bottom;

        #endregion

        #region Fields (minimal)

        private readonly MainWindow _mainWindow;
        private readonly Logger _logger;

        private readonly LowLevelMouseProc _mouseProc;
        private IntPtr _hook = IntPtr.Zero;
        private bool _isDisposed;

        // Drag gesture state
        private volatile bool _lButtonDown = false;
        private volatile bool _blockMovesUntilUp = false;
        private CancellationTokenSource _holdCts;

        // Evaluate-once flag per press (0 = not started, 1 = started)
        private int _decisionFlag = 0;

        // Cached foreground/root + mouse point
        private POINT _mouseDownPoint;
        private IntPtr _mouseDownRootHwnd = IntPtr.Zero;
        private IntPtr _childAtMouseDown  = IntPtr.Zero;   // control we pressed on
        private string _uiItemNameAtDown  = null;          // file/folder label under cursor at mousedown

        // Decision cache during this press
        private string _dragSourcePathAtHold = null;
        private volatile bool _dragSourceIsProtected = false;

        // Auth grace window
        private DateTime _lastAuthorizationTime = DateTime.MinValue;
        private const int AuthorizationValiditySeconds = 20;

        // Lightweight path cache to avoid COM churn
        private IntPtr _lastHwndCached = IntPtr.Zero;
        private string _lastPathCached = null;
        private DateTime _lastPathWhen = DateTime.MinValue;
        private const int PathCacheMs = 200;

        // Cached system drag thresholds
        private int _dragDx, _dragDy;

        #endregion

        #region Ctor / Hook

        public ProtectedFolderDragDetector(MainWindow mainWindow, Logger logger)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _mouseProc = MouseHookCallback;

            // Cache system drag thresholds once
            _dragDx = Math.Max(4, GetSystemMetrics(SM_CXDRAG));
            _dragDy = Math.Max(4, GetSystemMetrics(SM_CYDRAG));

            InitializeHook();
        }

        private void InitializeHook()
        {
            try
            {
                using (var curProcess = Process.GetCurrentProcess())
                using (var curModule = curProcess.MainModule)
                {
                    var hMod = GetModuleHandle(curModule.ModuleName);
                    _hook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);
                }

                if (_hook == IntPtr.Zero)
                    _logger.LogEvent("Failed to install mouse hook.", "ProtectedFolderDragDetector", LogLevel.Error);
                else
                    _logger.LogEvent("Drag detection hook installed.", "ProtectedFolderDragDetector", LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error installing mouse hook: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }

        #endregion

        #region Hook callback

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || _isDisposed)
                return CallNextHookEx(_hook, nCode, wParam, lParam);

            try
            {
                int msg = wParam.ToInt32();

                if (msg == WM_LBUTTONDOWN)
                {
                    var hs = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    _mouseDownPoint = hs.pt;

                    if (_lButtonDown)
                        return CallNextHookEx(_hook, nCode, wParam, lParam);

                    var child = WindowFromPoint(_mouseDownPoint);
                    _childAtMouseDown = child;
                    _mouseDownRootHwnd = child != IntPtr.Zero ? GetAncestor(child, GA_ROOT) : IntPtr.Zero;

                    // Evaluate-once guard reset for this press
                    Interlocked.Exchange(ref _decisionFlag, 0);

                    // Capture item label under cursor: ListItem/DataItem ancestor best-effort
                    try
                    {
                        _uiItemNameAtDown = GetItemNameAtPoint(_mouseDownPoint);
                    }
                    catch { _uiItemNameAtDown = null; }

                    HandleLeftButtonDown();
                }
                else if (msg == WM_MOUSEMOVE)
                {
                    if (_lButtonDown && _blockMovesUntilUp && _dragSourceIsProtected)
                        return (IntPtr)1; // swallow move while blocking

                    // EARLY TRIGGER: if pointer moved beyond system drag threshold, evaluate now
                    if (_lButtonDown && _decisionFlag == 0)
                    {
                        var hs = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        int dx = Math.Abs(hs.pt.X - _mouseDownPoint.X);
                        int dy = Math.Abs(hs.pt.Y - _mouseDownPoint.Y);
                        if (dx >= _dragDx || dy >= _dragDy)
                        {
                            if (Interlocked.Exchange(ref _decisionFlag, 1) == 0)
                                StartDecisionAsync(); // fire immediately, don’t wait for HoldMillis
                        }
                    }
                }
                else if (msg == WM_LBUTTONUP)
                {
                    HandleLeftButtonUp();
                }
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Hook error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        #endregion

        #region Event handlers

        private void HandleLeftButtonDown()
        {
            _lButtonDown = true;
            _blockMovesUntilUp = false;

            // Cancel any prior hold
            try { _holdCts?.Cancel(); _holdCts?.Dispose(); } catch { }
            _holdCts = new CancellationTokenSource();
            var token = _holdCts.Token;

            // Timed fallback in case the user “press-holds” without moving
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(HoldMillis, token);
                    if (token.IsCancellationRequested || !_lButtonDown) return;

                    // Has the early decision started already?
                    if (Interlocked.Exchange(ref _decisionFlag, 1) != 0) return;

                    StartDecisionAsync();
                }
                catch (OperationCanceledException) { /* normal */ }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Hold timer error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                }
            }, token);
        }

        private void StartDecisionAsync()
        {
            // Fire-and-forget; all COM/UIA is read-only
            Task.Run(() =>
            {
                try
                {
                    // Get the exact dragged item's path (single file/folder path)
                    var draggedPath = GetDraggedItemPath();
                    _logger.LogEvent($"Hold: dragged item path = '{draggedPath ?? "<null>"}'", "ProtectedFolderDragDetector", LogLevel.Info);

                    // Keep folder-based policy by deriving the parent folder from the dragged item
                    _dragSourcePathAtHold = string.IsNullOrEmpty(draggedPath) ? null
                        : (Directory.Exists(draggedPath) ? draggedPath : Path.GetDirectoryName(draggedPath));

                    _logger.LogEvent($"Hold: selection-based source = '{_dragSourcePathAtHold ?? "<null>"}'",
                        "ProtectedFolderDragDetector", LogLevel.Info);

                    // Fail-closed if unknown
                    if (string.IsNullOrEmpty(_dragSourcePathAtHold))
                    {
                        _logger.LogEvent("No path resolved → deny by policy (blocking drag).", "ProtectedFolderDragDetector", LogLevel.Warning);
                        _dragSourceIsProtected = true;
                        SendEscapeKey();                      // cancel the in-flight drag
                        _blockMovesUntilUp = true;            // swallow further moves
                        _mainWindow.Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                            new Action(() => ShowDragAuthorizationDialog("<unknown source>")));
                        return;
                    }

                    _dragSourceIsProtected = IsPathProtected(_dragSourcePathAtHold);

                    if (_dragSourceIsProtected)
                    {
                        if (!IsDragAuthorized())
                        {
                            _logger.LogEvent("Protected path and not authorized → blocking drag.", "ProtectedFolderDragDetector", LogLevel.Warning);
                            SendEscapeKey();           // cancel any in-flight drag
                            _blockMovesUntilUp = true; // swallow further moves

                            // Ask user (async on UI thread)
                            _mainWindow.Dispatcher.BeginInvoke(DispatcherPriority.Normal,
                                new Action(() => ShowDragAuthorizationDialog(_dragSourcePathAtHold)));
                        }
                        else
                        {
                            _logger.LogEvent("Protected path but recently authorized → allow.", "ProtectedFolderDragDetector", LogLevel.Info);
                        }
                    }
                    else
                    {
                        _logger.LogEvent("Unprotected path → allow drag.", "ProtectedFolderDragDetector", LogLevel.Info);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Decision error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                }
            });
        }

        private void HandleLeftButtonUp()
        {
            _lButtonDown = false;
            _blockMovesUntilUp = false;
            _mouseDownRootHwnd = IntPtr.Zero;
            _childAtMouseDown  = IntPtr.Zero;
            _uiItemNameAtDown  = null;

            // Reset decision guard
            Interlocked.Exchange(ref _decisionFlag, 0);

            try { _holdCts?.Cancel(); _holdCts?.Dispose(); } catch { }
            _holdCts = null;
        }

        #endregion

        #region Core: selection-based source path + dragged item

        // Return ONE path – the item actually being dragged, when possible.
        private string GetDraggedItemPath()
        {
            try
            {
                var root = _mouseDownRootHwnd;
                if (root == IntPtr.Zero)
                {
                    var fg = GetForegroundWindow();
                    if (fg == IntPtr.Zero) return null;
                    root = GetAncestor(fg, GA_ROOT);
                }
                if (root == IntPtr.Zero) return null;

                // Choose the correct tab in this Explorer window
                if (!PickBestExplorerTab(root, out dynamic wBest)) return null;

                try
                {
                    // 1) Prefer the selected item whose Name matches the UI item we clicked
                    var doc = wBest.Document;
                    var selected = doc?.SelectedItems();
                    if (selected != null)
                    {
                        int count = SafeGet(() => (int)selected.Count);
                        if (count > 0)
                        {
                            if (!string.IsNullOrEmpty(_uiItemNameAtDown))
                            {
                                for (int i = 0; i < count; i++)
                                {
                                    var it = selected.Item(i);
                                    try
                                    {
                                        string nm = SafeGet(() => (string)it.Name);
                                        string p  = SafeGet(() => (string)it.Path);
                                        if (!string.IsNullOrEmpty(p) && NamesMatch(nm, _uiItemNameAtDown))
                                            return p;
                                    }
                                    finally { SafeRelease(it); }
                                }
                            }
                            // 2) Else use the tab's FocusedItem (often the one you clicked)
                            try
                            {
                                var focused = doc?.FocusedItem;
                                string p = SafeGet(() => (string)focused?.Path);
                                if (!string.IsNullOrEmpty(p)) return p;
                            } catch { /* ignore */ }

                            // 3) Else: first selected item
                            try
                            {
                                var first = selected.Item(0);
                                string p = SafeGet(() => (string)first.Path);
                                if (!string.IsNullOrEmpty(p)) return p;
                            } catch { /* ignore */ }
                        }
                    }
                }
                finally { SafeRelease(wBest); }
            }
            catch { }
            return null;
        }

        private static bool NamesMatch(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            // tolerate hidden extensions setting: compare without extensions too
            try
            {
                var na = Path.GetFileNameWithoutExtension(a);
                var nb = Path.GetFileNameWithoutExtension(b);
                return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
            } catch { return false; }
        }

        private static T SafeGet<T>(Func<T> f) { try { return f(); } catch { return default; } }
        private static void SafeRelease(object o) { try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { } }

        static T TryGet<T>(Func<T> f)
        {
            for (int i = 0; i < 2; i++)
            {
                try { return f(); } catch { Thread.Sleep(40); }
            }
            return default;
        }

        // Pick the Explorer tab that actually owns the control we clicked, using strong signals.
        // Includes: child HWND ownership, geometry, selection/focused match to UI item, and tab label hinting.
        private bool PickBestExplorerTab(IntPtr rootExplorerHwnd, out dynamic bestWindow)
        {
            bestWindow = null;
            dynamic shell = null;
            dynamic windows = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return false;
                shell = Activator.CreateInstance(shellType);
                windows = shell.Windows();

                string selectedTabLabel = null;
                try { selectedTabLabel = GetSelectedTabName(rootExplorerHwnd); } catch { }

                (dynamic win, int score)? best = null;

                foreach (var w in windows)
                {
                    try
                    {
                        string fullName = SafeGet(() => (string)w.FullName);
                        if (string.IsNullOrEmpty(fullName) || !fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        IntPtr hwnd = new IntPtr((long)w.HWND);
                        var root = GetAncestor(hwnd, GA_ROOT);
                        if (root != rootExplorerHwnd && !IsChild(rootExplorerHwnd, hwnd))
                            continue;

                        int score = 1000;

                        // (A) Strong: this tab owns the exact child we pressed on
                        if (_childAtMouseDown != IntPtr.Zero && (IsChild(hwnd, _childAtMouseDown) || hwnd == _childAtMouseDown))
                            score -= 700;

                        // (B) Geometry: mouse point inside this tab's rect
                        if (GetWindowRect(hwnd, out var rc) && PtInRect(rc, _mouseDownPoint))
                            score -= 200;

                        // (C) Strongest: selection/focused item name matches the UI item we clicked
                        try
                        {
                            var doc = SafeGet(() => w.Document);
                            var sel = SafeGet(() => doc?.SelectedItems());
                            int cnt = SafeGet(() => sel != null ? (int)sel.Count : 0);
                            if (cnt > 0) score -= 50; // small bias toward tabs that actually have selection

                            if (!string.IsNullOrEmpty(_uiItemNameAtDown))
                            {
                                bool matched = false;
                                for (int i = 0; i < cnt; i++)
                                {
                                    var it = SafeGet(() => sel.Item(i));
                                    try
                                    {
                                        string nm = SafeGet(() => (string)it?.Name);
                                        if (NamesMatch(nm, _uiItemNameAtDown)) { score -= 800; matched = true; break; }
                                    }
                                    finally { SafeRelease(it); }
                                }

                                if (!matched)
                                {
                                    string fn = SafeGet(() => (string)doc?.FocusedItem?.Name);
                                    if (NamesMatch(fn, _uiItemNameAtDown)) score -= 500;
                                }
                            }

                            SafeRelease(sel);
                            SafeRelease(doc);
                        }
                        catch { /* best-effort */ }

                        // (D) Title/label hints
                        try
                        {
                            string locName = SafeGet(() => (string)w.LocationName);
                            string url     = SafeGet(() => (string)w.LocationURL);
                            string urlLeaf = null;
                            if (!string.IsNullOrEmpty(url))
                            {
                                var un = Uri.UnescapeDataString(url);
                                urlLeaf = Path.GetFileName(un.TrimEnd('/', '\\'));
                            }
                            if (!string.IsNullOrEmpty(selectedTabLabel))
                            {
                                if (!string.IsNullOrEmpty(locName) &&
                                    string.Equals(locName, selectedTabLabel, StringComparison.OrdinalIgnoreCase)) score -= 180;
                                else if (!string.IsNullOrEmpty(urlLeaf) &&
                                         string.Equals(urlLeaf, selectedTabLabel, StringComparison.OrdinalIgnoreCase)) score -= 120;
                            }
                        } catch { }

                        if (best == null || score < best.Value.score) best = (w, score);
                    }
                    catch { /* ignore this candidate */ }
                }

                if (best == null) return false;
                bestWindow = best.Value.win; // caller will release
                return true;
            }
            catch { return false; }
            finally
            {
                SafeRelease(windows);
                SafeRelease(shell);
            }
        }

        // Best-effort: read the currently selected tab label, with retries to survive Win11 tab animations/overlays.
        private string GetSelectedTabName(IntPtr hwnd)
        {
            const int tries = 3;
            for (int t = 0; t < tries; t++)
            {
                try
                {
                    var root = UIA.AutomationElement.FromHandle(hwnd);
                    if (root == null) return null;

                    // Prefer SelectionPattern on the Tab container (parent of TabItems)
                    var tab = root.FindFirst(UIA.TreeScope.Descendants,
                        new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Tab));
                    if (tab != null && tab.TryGetCurrentPattern(UIA.SelectionPattern.Pattern, out var spObj))
                    {
                        var sp = (UIA.SelectionPattern)spObj;
                        var sel = sp.Current.GetSelection();
                        if (sel != null && sel.Length > 0) return sel[0].Current.Name;
                    }

                    // Use ControlView first
                    var tabItems = root.FindAll(
                        UIA.TreeScope.Descendants,
                        new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.TabItem));

                    for (int i = 0; i < tabItems.Count; i++)
                    {
                        var ti = tabItems[i];
                        try
                        {
                            if (IsOverlayElement(ti)) continue;

                            if (ti.TryGetCurrentPattern(UIA.SelectionItemPattern.Pattern, out var siObj))
                            {
                                var sel = (UIA.SelectionItemPattern)siObj;
                                if (sel.Current.IsSelected)
                                    return ti.Current.Name;
                            }
                        }
                        catch { }
                    }

                    // RawView fallback
                    try
                    {
                        var rawWalker = UIA.TreeWalker.RawViewWalker;
                        var rawTabItems = new List<UIA.AutomationElement>();
                        CollectTabItemsFromRawView(root, rawWalker, rawTabItems);

                        foreach (var ti in rawTabItems)
                        {
                            try
                            {
                                if (IsOverlayElement(ti)) continue;

                                if (ti.TryGetCurrentPattern(UIA.SelectionItemPattern.Pattern, out var siObj))
                                {
                                    var sel = (UIA.SelectionItemPattern)siObj;
                                    if (sel.Current.IsSelected)
                                        return ti.Current.Name;
                                }
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
                catch { }

                Thread.Sleep(50); // ~150 ms total over 3 tries
            }
            return null;
        }

        // Helper to ignore overlays: check if element or its parent chain includes "PopupHost" or is IsOffscreen
        private bool IsOverlayElement(UIA.AutomationElement element)
        {
            try
            {
                var current = element;
                var walker = UIA.TreeWalker.RawViewWalker;

                while (current != null)
                {
                    try
                    {
                        if (current.Current.IsOffscreen) return true;

                        string className = current.Current.ClassName;
                        if (!string.IsNullOrEmpty(className) && className.Contains("PopupHost")) return true;
                    }
                    catch { }

                    current = walker.GetParent(current);
                }
            }
            catch { }
            return false;
        }

        // Recursively collect TabItems from RawView
        private void CollectTabItemsFromRawView(UIA.AutomationElement element, UIA.TreeWalker walker, List<UIA.AutomationElement> tabItems)
        {
            if (element == null) return;

            try
            {
                if (element.Current.ControlType == UIA.ControlType.TabItem)
                {
                    tabItems.Add(element);
                }

                var child = walker.GetFirstChild(element);
                while (child != null)
                {
                    CollectTabItemsFromRawView(child, walker, tabItems);
                    child = walker.GetNextSibling(child);
                }
            }
            catch { }
        }

        // Try to find the item name (ListItem/DataItem) at the given screen point by walking up the UIA tree.
        private string GetItemNameAtPoint(POINT pt)
        {
            try
            {
                var el = UIA.AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y));
                if (el == null) return null;

                UIA.AutomationElement cur = el;
                var walker = UIA.TreeWalker.ControlViewWalker;

                while (cur != null)
                {
                    var ct = cur.Current.ControlType;
                    if (ct == UIA.ControlType.ListItem || ct == UIA.ControlType.DataItem)
                        return cur.Current.Name;

                    cur = walker.GetParent(cur);
                }

                return el.Current.ControlType == UIA.ControlType.ListItem || el.Current.ControlType == UIA.ControlType.DataItem
                    ? el.Current.Name
                    : null;
            }
            catch { return null; }
        }

        /// <summary> Returns the folder considered the "drag source" from selection. </summary>
        private string GetCurrentExplorerPath()
        {
            try
            {
                // Resolve a top-level Explorer window
                var root = _mouseDownRootHwnd;
                if (root == IntPtr.Zero)
                {
                    var fg = GetForegroundWindow();
                    if (fg == IntPtr.Zero) return null;
                    root = GetAncestor(fg, GA_ROOT);
                }
                if (root == IntPtr.Zero) return null;

                // Skip taskbar
                var sbClass = new System.Text.StringBuilder(128);
                GetClassName(root, sbClass, sbClass.Capacity);
                if (string.Equals(sbClass.ToString(), "Shell_TrayWnd", StringComparison.Ordinal))
                    return null;

                // Ensure it's Explorer
                GetWindowThreadProcessId(root, out uint pid);
                using (var p = Process.GetProcessById((int)pid))
                {
                    if (!p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        return null;
                }

                // Light cache per window
                if (root == _lastHwndCached && (DateTime.UtcNow - _lastPathWhen).TotalMilliseconds < PathCacheMs)
                    return _lastPathCached;

                var paths = RunOnSta(() => GetCurrentSelectionPaths(root)) ?? new List<string>();
                if (paths.Count == 0)
                {
                    _lastHwndCached = root; _lastPathCached = null; _lastPathWhen = DateTime.UtcNow;
                    return null;
                }

                var folder = GetSelectionFolderFromPaths(paths);
                _lastHwndCached = root; _lastPathCached = folder; _lastPathWhen = DateTime.UtcNow;
                return folder;
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"GetCurrentExplorerPath error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                return null;
            }
        }

        /// <summary>
        /// Read file/folder paths of current selection from the given Explorer window.
        /// Always return the full, correct set of tabs that belong to this one Explorer window.
        /// </summary>
        private List<string> GetCurrentSelectionPaths(IntPtr rootExplorerHwnd)
        {
            var result = new List<string>();
            var seenHwnds = new HashSet<IntPtr>();
            dynamic shell = null;
            dynamic windows = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return result;

                shell = Activator.CreateInstance(shellType);
                windows = shell.Windows();

                foreach (var w in windows)
                {
                    try
                    {
                        string fullName = TryGet(() => (string)w.FullName);
                        if (string.IsNullOrEmpty(fullName) || !fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        IntPtr hwnd = new IntPtr(TryGet(() => (long)w.HWND));
                        if (hwnd == IntPtr.Zero) continue;

                        // Filter by frame robustly
                        var root = GetAncestor(hwnd, GA_ROOT);
                        if (root != rootExplorerHwnd && !IsChild(rootExplorerHwnd, hwnd))
                            continue;

                        // De-dup by HWND
                        if (!seenHwnds.Add(hwnd)) continue;

                        // SelectedItems() returns FolderItems
                        var doc = TryGet(() => w.Document);
                        var selected = TryGet(() => doc?.SelectedItems());
                        if (selected == null) continue;

                        int count = TryGet(() => (int)selected.Count);
                        for (int i = 0; i < count; i++)
                        {
                            var item = TryGet(() => selected.Item(i));
                            if (item == null) continue;

                            string path = null;
                            try
                            {
                                path = TryGet(() => (string)item.Path);

                                if (string.IsNullOrEmpty(path))
                                {
                                    string locationUrl = TryGet(() => (string)w.LocationURL);
                                    if (!string.IsNullOrEmpty(locationUrl) && locationUrl.StartsWith("file:///", StringComparison.OrdinalIgnoreCase))
                                    {
                                        try
                                        {
                                            path = Uri.UnescapeDataString(locationUrl.Substring(8));
                                            path = path.Replace('/', '\\');
                                        }
                                        catch { }
                                    }
                                }
                            }
                            catch { }

                            if (!string.IsNullOrEmpty(path))
                            {
                                if (LooksLikeFsPath(path))
                                    result.Add(path);
                            }

                            try { if (item != null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); } catch { }
                        }

                        try { if (selected != null && Marshal.IsComObject(selected)) Marshal.ReleaseComObject(selected); } catch { }
                        try { if (doc != null && Marshal.IsComObject(doc)) Marshal.ReleaseComObject(doc); } catch { }
                    }
                    catch { /* ignore this window */ }
                    finally
                    {
                        try { if (w != null && Marshal.IsComObject(w)) Marshal.ReleaseComObject(w); } catch { }
                    }
                }
            }
            catch { /* COM not available / denied */ }
            finally
            {
                try { if (windows != null && Marshal.IsComObject(windows)) Marshal.ReleaseComObject(windows); } catch { }
                try { if (shell != null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell); } catch { }
            }
            return result;
        }

        /// <summary>
        /// Compute a reasonable "drag source folder" from selected item paths.
        /// </summary>
        private string GetSelectionFolderFromPaths(List<string> paths)
        {
            try
            {
                var parents = new List<string>();
                foreach (var p in paths)
                {
                    try
                    {
                        if (Directory.Exists(p)) parents.Add(Path.GetFullPath(p).TrimEnd('\\'));
                        else if (File.Exists(p)) parents.Add(Path.GetDirectoryName(Path.GetFullPath(p)).TrimEnd('\\'));
                        else parents.Add(Path.GetDirectoryName(p)?.TrimEnd('\\'));
                    }
                    catch { }
                }

                parents.RemoveAll(string.IsNullOrEmpty);
                parents = new List<string>(new HashSet<string>(parents, StringComparer.OrdinalIgnoreCase));

                if (parents.Count == 0) return null;
                if (parents.Count == 1) return parents[0];

                // Compute longest common directory prefix
                var split = new List<string[]>();
                foreach (var pr in parents) split.Add(pr.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries));
                int minLen = int.MaxValue; foreach (var s in split) if (s.Length < minLen) minLen = s.Length;

                int idx = 0;
                for (; idx < minLen; idx++)
                {
                    var seg = split[0][idx];
                    for (int k = 1; k < split.Count; k++)
                        if (!string.Equals(split[k][idx], seg, StringComparison.OrdinalIgnoreCase))
                            goto done;
                }
            done:
                if (idx == 0) return null;
                var common = string.Join("\\", split[0], 0, idx);
                if (common.Length == 2 && common[1] == ':') common += "\\";
                return common;
            }
            catch { return null; }
        }

        private static bool LooksLikeFsPath(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith(@"\\", StringComparison.Ordinal)) return true; // UNC
            return s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/');
        }

        #endregion

        #region Auth / Policy / Helpers

        private bool IsDragAuthorized()
        {
            var elapsed = DateTime.Now - _lastAuthorizationTime;
            return elapsed.TotalSeconds <= AuthorizationValiditySeconds;
        }

        private bool IsPathProtected(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            try
            {
                var vaultPath = _mainWindow.GetSelectedVaultPath();
                if (string.IsNullOrEmpty(vaultPath)) return false;

                var normalizedPath  = Path.GetFullPath(path).TrimEnd('\\');
                var normalizedVault = Path.GetFullPath(vaultPath).TrimEnd('\\');
                return normalizedPath.StartsWith(normalizedVault, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private void ShowDragAuthorizationDialog(string sourcePath)
        {
            try
            {
                var result = DenyDragOperationDialog.ShowDragAuthorizationDialog(sourcePath, _mainWindow);
                if (result == DragAuthorizationResult.Authorize)
                    _lastAuthorizationTime = DateTime.Now;
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Auth dialog error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }

        private void SendEscapeKey()
        {
            try
            {
                var down = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE } } };
                var up   = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE, dwFlags = KEYEVENTF_KEYUP } } };
                SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Send ESC failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }

        // Minimal STA runner for COM (Shell.Application) calls
        private static T RunOnSta<T>(Func<T> func)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return func();

            var tcs = new TaskCompletionSource<T>();
            var th = new Thread(() =>
            {
                try { tcs.SetResult(func()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            th.SetApartmentState(ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
            return tcs.Task.GetAwaiter().GetResult();
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_isDisposed) return;

            if (disposing)
            {
                try { _holdCts?.Cancel(); _holdCts?.Dispose(); } catch { }
            }

            if (_hook != IntPtr.Zero)
            {
                try
                {
                    UnhookWindowsHookEx(_hook);
                    _hook = IntPtr.Zero;
                }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Unhook error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                }
            }

            _isDisposed = true;
        }

        ~ProtectedFolderDragDetector() => Dispose(false);

        #endregion
    }
}
