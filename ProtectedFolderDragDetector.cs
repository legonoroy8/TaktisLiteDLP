using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using UIA = System.Windows.Automation;


namespace TaktisLiteDLP
{
    /// <summary>
    /// Detects and blocks drag operations from protected folders using low-level mouse hooks.
    /// Integrates with the main DLP system for authorization and logging.
    /// </summary>
    public class ProtectedFolderDragDetector : IDisposable
    {
        #region Constants
        
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_RBUTTONDOWN = 0x0204;
        private const int WM_RBUTTONUP = 0x0205;
        private const ushort VK_CONTROL = 0x11;
        private const ushort VK_L = 0x4C;
        private const int HoldMillis = 500; // 0.5 second hold threshold
        private const ushort VK_ESCAPE = 0x1B;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        
        #endregion
        
        #region Win32 Interop
        
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        
        [DllImport("user32.dll")]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        
        [DllImport("user32.dll")] 
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMax);
        
        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(POINT pt);
        
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out bool pvAttribute, int cbAttribute);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        
        private const uint GA_ROOT = 2;
        private const int DWMWA_CLOAKED = 14;
        
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
        
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT 
        { 
            public int X; 
            public int Y; 
        }
        
        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData, flags, time;
            public IntPtr dwExtraInfo;
        }
        
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT 
        { 
            public uint type; 
            public INPUTUNION U; 
        }
        
        [StructLayout(LayoutKind.Explicit)]
        private struct INPUTUNION 
        { 
            [FieldOffset(0)] public KEYBDINPUT ki; 
        }
        
        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT 
        { 
            public ushort wVk, wScan; 
            public uint dwFlags; 
            public uint time; 
            public IntPtr dwExtraInfo; 
        }
        
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        
        private static bool PtInRect(RECT r, POINT p)
        {
            return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;
        }
        
        #endregion
        
        #region Private Fields
        
        private readonly MainWindow _mainWindow;
        private readonly Logger _logger;
        private IntPtr _hook = IntPtr.Zero;
        private readonly LowLevelMouseProc _mouseProc;
        private bool _isDisposed = false;
        private DateTime _lastScopeCheck = DateTime.MinValue;
        
        // Drag detection state
        private volatile bool _lButtonDown = false;
        private CancellationTokenSource _holdCancellationTokenSource;
        private volatile bool _blockMovesUntilUp = false;
        
        // Authorization state
        private DateTime _lastAuthorizationTime = DateTime.MinValue;
        private const int AuthorizationValiditySeconds = 20;
        
        // Path resolution cache to limit UIA/COM churn
        private IntPtr _lastHwndCached = IntPtr.Zero;
        private string _lastPathCached = null;
        private DateTime _lastPathWhen = DateTime.MinValue;
        private const int PathCacheMs = 200;
        
        // Drag source decision caching (Fix D: decide once per drag)
        private string _dragSourcePathAtHold = null;
        private volatile bool _dragSourceIsProtected = false;
        
        // Mouse position capture for hit-test anchoring (Fix C)
        private POINT _mouseDownPoint;
        
        // Mouse-down window anchoring (Fix A)
        private IntPtr _mouseDownRootHwnd = IntPtr.Zero;
        
        // Path snapshot caching (Fix C)
        private string _pathSnapshotOnMouseDown = null;
        
        // --- NEW: drag-origin anchoring ---
        private string _pathSnapshotAtMouseDown = null;
        private IntPtr _rootAtMouseDown = IntPtr.Zero;
        
        // --- NEW: anchored child-at-mousedown + snapshot sync ---
        private volatile IntPtr _childAtMouseDown = IntPtr.Zero;
        private readonly object _snapshotLock = new object();
        
        // --- NEW: UI element tracking and suppression ---
        private volatile bool _suppressSnapshotThisDrag = false;
        private CancellationTokenSource _snapshotCts = null;
        private string _uiDownControlType = null;
        private string _uiDownName = null;
        
        #endregion
        
        #region Constructor & Initialization
        
        public ProtectedFolderDragDetector(MainWindow mainWindow, Logger logger)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _mouseProc = MouseHookCallback;
            
            _logger.LogEvent($"ProtectedFolderDragDetector using dedicated log: {_logger.GetLogFilePath()}", "ProtectedFolderDragDetector");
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
                {
                    _logger.LogEvent("Failed to install mouse hook.", "ProtectedFolderDragDetector", LogLevel.Error);
                }
                else
                {
                    _logger.LogEvent("Drag detection hook installed successfully.", "ProtectedFolderDragDetector", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error initializing drag detector: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Run On STA
        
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
        
        #region Hook Callback
        
        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode < 0 || _isDisposed)
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            
            try
            {
                int msg = wParam.ToInt32();
                
                switch (msg)
                {
                    case WM_LBUTTONDOWN:
                    {
                        var hs = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        _mouseDownPoint = hs.pt;

                        // NEW: ignore duplicate downs during the same press
                        if (_lButtonDown)
                        {
                            _logger.LogEvent("Ignoring extra WM_LBUTTONDOWN during same drag.", "ProtectedFolderDragDetector", LogLevel.Info);
                            break;
                        }

                        // Anchor the top-level window and child-at-point at mousedown
                        try
                        {
                            var fgNow = GetForegroundWindow();
                            var rootNow = GetAncestor(fgNow, GA_ROOT);
                            if (rootNow == IntPtr.Zero) rootNow = fgNow;
                            _rootAtMouseDown = rootNow;

                            // lock the child-at-mousedown now (don't re-hit-test later)
                            _childAtMouseDown = WindowFromPoint(_mouseDownPoint);
                            
                            // Identify UI element under cursor for suppression/scoring (STA-safe)
                            try
                            {
                                var info = RunOnSta(() =>
                                {
                                    var el = UIA.AutomationElement.FromPoint(
                                        new System.Windows.Point(_mouseDownPoint.X, _mouseDownPoint.Y));
                                    if (el == null) return ((string)null, (string)null, false);

                                    string ct = el.Current.ControlType != null
                                        ? el.Current.ControlType.ProgrammaticName.Replace("ControlType.", "")
                                        : "Unknown";
                                    string nm = el.Current.Name;

                                    // Run the chrome check on STA too (don't leak the UIA element across threads)
                                    bool suppress = IsTabOrChromeElement(el);
                                    return (ct, nm, suppress);
                                });

                                _uiDownControlType = info.Item1;
                                _uiDownName        = info.Item2;
                                if (_uiDownControlType != null)
                                    _logger.LogEvent($"Element at mouse point: ControlType.{_uiDownControlType} - {_uiDownName}", "ProtectedFolderDragDetector", LogLevel.Info);

                                _suppressSnapshotThisDrag = info.Item3;
                                if (_suppressSnapshotThisDrag)
                                    _logger.LogEvent($"Suppressing snapshot for this drag - UI element is {_uiDownControlType} '{_uiDownName}'",
                                        "ProtectedFolderDragDetector", LogLevel.Info);
                            }
                            catch { /* best effort */ }

                            // Cancel any prior snapshot task
                            try { _snapshotCts?.Cancel(); } catch { }
                            _snapshotCts = null;

                            // Queue a light snapshot after a tiny delay ONLY if not suppressed
                            if (!_suppressSnapshotThisDrag)
                            {
                                _snapshotCts = new CancellationTokenSource();
                                var token = _snapshotCts.Token;
                                Task.Run(async () =>
                                {
                                    try
                                    {
                                        await Task.Delay(100, token).ConfigureAwait(false);
                                        if (token.IsCancellationRequested || !_lButtonDown) return;

                                        var snap = RunOnSta(() => SafeComSnapshot(_rootAtMouseDown, _childAtMouseDown));
                                        if (!string.IsNullOrEmpty(snap))
                                        {
                                            lock (_snapshotLock) { _pathSnapshotAtMouseDown = snap; }
                                            _logger.LogEvent($"Snapshot path at mousedown: '{snap}'", "ProtectedFolderDragDetector", LogLevel.Info);
                                        }
                                    }
                                    catch { /* best effort */ }
                                }, token);
                            }
                        }
                        catch { /* best effort */ }

                        HandleLeftButtonDown();
                        break;
                    }
                        
                   case WM_MOUSEMOVE:
                        // Fix D: Use cached drag decision instead of re-querying
                        if (_lButtonDown && _blockMovesUntilUp)
                        {
                            // Use the cached decision from hold timer fire
                            if (_dragSourceIsProtected)
                            {
                                return (IntPtr)1; // swallow - we already determined this drag is from protected folder
                            }
                            else
                            {
                                _blockMovesUntilUp = false; // cached decision says it's not protected, stop blocking
                            }
                        }
                        break;

                    case WM_LBUTTONUP:
                        HandleLeftButtonUp();
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error in mouse hook callback: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
            
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }
        
        #endregion
        
        #region Event Handlers
        
        private void HandleLeftButtonDown()
        {
            _lButtonDown = true;
            _blockMovesUntilUp = false;
            
            // Fix A: Anchor to the correct Explorer window at mouse-down (not at hold-time)
            var childAtPoint = WindowFromPoint(_mouseDownPoint);
            var rootAtPoint = childAtPoint != IntPtr.Zero ? GetAncestor(childAtPoint, GA_ROOT) : IntPtr.Zero;
            _mouseDownRootHwnd = rootAtPoint;
            
            _logger.LogEvent("Left button down detected - starting drag detection timer", "ProtectedFolderDragDetector", LogLevel.Info);
            
            // Fix C: Capture path snapshot immediately at mouse-down (pre-drag)
            Task.Run(() =>
            {
                try
                {
                    // Use the anchored root to avoid foreground races
                    var prev = _lastHwndCached; 
                    var prevWhen = _lastPathWhen; 
                    var prevPath = _lastPathCached;
                    // temporarily clear cache to force fresh resolution
                    _lastHwndCached = IntPtr.Zero; 
                    _lastPathWhen = DateTime.MinValue; 
                    _lastPathCached = null;

                    var snap = GetCurrentExplorerPath();
                    if (!string.IsNullOrEmpty(snap))
                    {
                        _pathSnapshotOnMouseDown = snap;
                        _logger.LogEvent($"Snapshot path at mousedown: '{snap}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    }

                    // restore cache state
                    _lastHwndCached = prev; 
                    _lastPathWhen = prevWhen; 
                    _lastPathCached = prevPath;
                }
                catch { }
            });
            
            // Cancel any existing hold timer
            try { _holdCancellationTokenSource?.Cancel(); _holdCancellationTokenSource?.Dispose(); } catch { }
            _holdCancellationTokenSource = new CancellationTokenSource();
            var token = _holdCancellationTokenSource.Token;
            
            // Start the hold detection timer
            Task.Run(async () =>
            {
                try
                {
                    _logger.LogEvent($"Starting {HoldMillis}ms hold detection timer", "ProtectedFolderDragDetector", LogLevel.Info);
                    await Task.Delay(HoldMillis, token);
                    
                    if (token.IsCancellationRequested || !_lButtonDown)
                    {
                        _logger.LogEvent("Hold detection cancelled or button released", "ProtectedFolderDragDetector", LogLevel.Info);
                        return;
                    }
                    
                    _logger.LogEvent("Hold detection timer elapsed - checking current path", "ProtectedFolderDragDetector", LogLevel.Info);
                    
                    // Fix D: Cache drag source decision - resolve path once per drag
                    _dragSourcePathAtHold = GetCurrentExplorerPath();
                    if (string.IsNullOrEmpty(_dragSourcePathAtHold) && !_suppressSnapshotThisDrag)
                        _dragSourcePathAtHold = _pathSnapshotOnMouseDown;
_logger.LogEvent($"Hold fired. Current Explorer path detected: '{_dragSourcePathAtHold ?? "<null>"}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    
                    var vaultPath = _mainWindow.GetSelectedVaultPath();
                    _logger.LogEvent($"Configured vault path: '{vaultPath}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    
                    // Cache the protection decision for use in mouse moves
                    _dragSourceIsProtected = IsPathProtected(_dragSourcePathAtHold);
                    
                    if (_dragSourceIsProtected)
                    {
                        _logger.LogEvent($"Drag operation detected from protected path: {_dragSourcePathAtHold}", "ProtectedFolderDragDetector", LogLevel.Warning);
                        
                        // Check if drag is authorized
                        if (!IsDragAuthorized())
                        {
                            _logger.LogEvent("Drag operation not authorized - blocking", "ProtectedFolderDragDetector", LogLevel.Warning);
                            
                            // Block the drag operation
                            SendEscapeKey();
                            _blockMovesUntilUp = true;
                            
                            // Show authorization dialog on UI thread
                            _mainWindow.Dispatcher.BeginInvoke(DispatcherPriority.Normal, 
                                new Action(() => ShowDragAuthorizationDialog(_dragSourcePathAtHold)));
                        }
                        else
                        {
                            _logger.LogEvent("Drag operation is authorized - allowing", "ProtectedFolderDragDetector", LogLevel.Info);
                        }
                    }
                    else
                    {
                        _logger.LogEvent($"Path is not protected - drag operation allowed", "ProtectedFolderDragDetector", LogLevel.Info);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Normal cancellation, do nothing
                }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Error in hold detection timer: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                }
            }, token);
        }
        
        private void HandleLeftButtonUp()
        {
            _rootAtMouseDown = IntPtr.Zero;
            _childAtMouseDown = IntPtr.Zero;
            lock (_snapshotLock) { _pathSnapshotAtMouseDown = null; }
            
            // Cancel snapshot task if running
            try { _snapshotCts?.Cancel(); _snapshotCts?.Dispose(); } catch { }
            _snapshotCts = null;
            
            // Clear UI element tracking fields
            _suppressSnapshotThisDrag = false;
            _uiDownControlType = null;
            _uiDownName = null;

            // NEW: also clear these anchors to avoid stale reuse
            _mouseDownRootHwnd = IntPtr.Zero;              // NEW
            _pathSnapshotOnMouseDown = null;               // NEW

            _lButtonDown = false;
            _blockMovesUntilUp = false;
            
            try { _holdCancellationTokenSource?.Cancel(); _holdCancellationTokenSource?.Dispose(); } catch { }
        }
        
        #endregion
        
        #region Authorization Logic
        
        private bool IsDragAuthorized()
        {
            // Check if we have a recent authorization (within validity period)
            var timeSinceAuth = DateTime.Now - _lastAuthorizationTime;
            return timeSinceAuth.TotalSeconds <= AuthorizationValiditySeconds;
        }
        
        private void ShowDragAuthorizationDialog(string sourcePath)
        {
            try
            {
                var result = DenyDragOperationDialog.ShowDragAuthorizationDialog(sourcePath, _mainWindow);
                
                if (result == DragAuthorizationResult.Authorize)
                {
                    _lastAuthorizationTime = DateTime.Now;
                    _logger.LogEvent($"Drag operation authorized for path: {sourcePath}", "ProtectedFolderDragDetector", LogLevel.Info);
                }
                else
                {
                    _logger.LogEvent($"Drag operation denied for path: {sourcePath}", "ProtectedFolderDragDetector", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error showing drag authorization dialog: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Helper Methods

        // Centralized retry for the 0x8001010D + RCW-separated cases
        private T WithRpcRetries<T>(Func<T> call, int attempts = 4, int delayMs = 80)
        {
            for (int i = 1; i <= attempts; i++)
            {
                try { return call(); }
                catch (COMException ex) when ((uint)ex.ErrorCode == 0x8001010D /* RPC_E_CANTCALLOUT_ININPUTSYNCCALL */)
                {
                    if (i == attempts) throw;
                    Thread.Sleep(delayMs);
                    continue;
                }
                catch (COMException ex) when (ex.Message.IndexOf("separated from its underlying RCW", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (i == attempts) throw;
                    Thread.Sleep(delayMs);
                    continue;
                }
            }
            return default(T);
        }

        // Do a safe snapshot shortly after mousedown (COM first with anchored child, else light UIA)
        private string SafeComSnapshot(IntPtr rootExplorerHwnd, IntPtr childAtMouseDown)
        {
            try
            {
                var p = WithRpcRetries(() => TryGetPathViaShellComFromPoint_Anchored(rootExplorerHwnd, childAtMouseDown, null, null));
                if (!string.IsNullOrEmpty(p)) return p;

                // light fallback (read-only UIA)
                p = TryGetPathViaUIA_Broad(rootExplorerHwnd);
                if (!string.IsNullOrEmpty(p)) return p;
            }
            catch { }
            return null;
        }

        private string TryGetSelectedTabName(IntPtr hwnd)
        {
            try
            {
                var root = UIA.AutomationElement.FromHandle(hwnd);
                if (root == null) return null;

                var tabItems = root.FindAll(UIA.TreeScope.Descendants,
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.TabItem));

                for (int i = 0; i < tabItems.Count; i++)
                {
                    var ti = tabItems[i];
                    try
                    {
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
            return null;
        }

        // Fast, low-friction snapshot when the mouse goes down.
        // Avoids Ctrl+L and heavy UIA during normal clicks.
        private string SnapshotPathFast(IntPtr rootExplorerHwnd)
        {
            try
            {
                // Prefer COM from-point first (cheap, anchored to cursor)
                var p = TryGetPathViaShellComFromPoint_Anchored(rootExplorerHwnd, IntPtr.Zero, null, null);
                if (!string.IsNullOrEmpty(p)) return p;

                // Then a very light UIA pass
                p = TryGetPathViaUIA_Broad(rootExplorerHwnd);
                if (!string.IsNullOrEmpty(p)) return p;
            }
            catch { }
            return null;
        }

        private static string UrlToLocalPath(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;

            try
            {
                if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    var uri = new Uri(url, UriKind.Absolute);
                    return uri.LocalPath;
                }
                if (url.StartsWith(@"\\") || LooksLikeFsPath(url))
                    return Uri.UnescapeDataString(url);
            }
            catch { }
            return null;
        }

        private static string PathLeaf(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            return Path.GetFileName(path.TrimEnd('\\', '/'));
        }

        private static bool PathsEqualNormalized(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                var na = Path.GetFullPath(a).TrimEnd('\\');
                var nb = Path.GetFullPath(b).TrimEnd('\\');
                return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
            }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }
        
        private void SendEscapeKey()
        {
            try
            {
                var down = new INPUT 
                { 
                    type = INPUT_KEYBOARD, 
                    U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE } } 
                };
                var up = new INPUT 
                { 
                    type = INPUT_KEYBOARD, 
                    U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE, dwFlags = KEYEVENTF_KEYUP } } 
                };
                
                SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error sending escape key: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }
        
        private void SendCtrlL()
        {
            try
            {
                var ctrlDown = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_CONTROL } } };
                var lDown    = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_L } } };
                var lUp      = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_L, dwFlags = KEYEVENTF_KEYUP } } };
                var ctrlUp   = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_CONTROL, dwFlags = KEYEVENTF_KEYUP } } };

                SendInput(4, new[] { ctrlDown, lDown, lUp, ctrlUp }, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Error sending Ctrl+L: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
        }
        
        private string GetCurrentExplorerPath()
        {
            try
            {
                // Prefer the hit-tested root from mouse-down; avoid foreground races
                var root = _mouseDownRootHwnd;
                if (root == IntPtr.Zero) {
                    var fg = GetForegroundWindow();
                    if (fg == IntPtr.Zero) return null;
                    root = GetAncestor(fg, GA_ROOT);
                }
                if (root == IntPtr.Zero) return null;

                // Skip taskbar
                var classSb = new System.Text.StringBuilder(128);
                GetClassName(root, classSb, classSb.Capacity);
                var rootClass = classSb.ToString();
                if (string.Equals(rootClass, "Shell_TrayWnd", StringComparison.Ordinal))
                {
                    _logger.LogEvent("Skipping Shell_TrayWnd (taskbar) as drag source.", "ProtectedFolderDragDetector", LogLevel.Info);
                    return _lButtonDown ? _pathSnapshotAtMouseDown : null;
                }

                // During drag, only trust snapshot if we DID NOT suppress it
                if (_lButtonDown && !_suppressSnapshotThisDrag && !string.IsNullOrEmpty(_pathSnapshotAtMouseDown))
                {
                    _logger.LogEvent("Using mousedown snapshot for current drag.", "ProtectedFolderDragDetector", LogLevel.Info);
                    return _pathSnapshotAtMouseDown;
                }

                // Quick process check
                GetWindowThreadProcessId(root, out uint pid);
                using (var p = Process.GetProcessById((int)pid))
                {
                    if (!p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        return null;
                }

                // Light cache
                if (root == _lastHwndCached && (DateTime.UtcNow - _lastPathWhen).TotalMilliseconds < PathCacheMs)
                    return _lastPathCached;

                // 1) Enhanced UIA first
                var path = RunOnSta(() => TryGetPathViaUIA_Enhanced(root));
                if (!string.IsNullOrEmpty(path))
                {
                    _logger.LogEvent($"UIA enhanced path resolved: {path}", "ProtectedFolderDragDetector", LogLevel.Info);
                    _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow;
                    return path;
                }

                // Selected tab name only when not dragging (keeps UIA quieter)
                var selectedTabName = (!_lButtonDown) ? RunOnSta(() => TryGetSelectedTabName(root)) : null;
                if (!string.IsNullOrEmpty(selectedTabName))
                    _logger.LogEvent($"Selected tab name (for scoring): {selectedTabName}", "ProtectedFolderDragDetector", LogLevel.Info);

                // 2) Broad UIA
                path = RunOnSta(() => TryGetPathViaUIA_Broad(root));
                if (!string.IsNullOrEmpty(path))
                { _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow; return path; }

                // For COM scoring we prefer the actual tab name clicked if it was a TabItem
                var uiDownTabName = (_uiDownControlType == "TabItem") ? _uiDownName : null;

                // 3) COM anchored (drag vs. non-drag)
                if (_lButtonDown)
                {
                    // If snapshot was suppressed, don't pass it into COM scorer
                    var snap = _suppressSnapshotThisDrag ? null : _pathSnapshotAtMouseDown;
                    var nameHint = !string.IsNullOrEmpty(uiDownTabName) ? uiDownTabName : selectedTabName;

                    path = RunOnSta(() => WithRpcRetries(() => TryGetPathViaShellComFromPoint_Anchored(root, _childAtMouseDown, snap, nameHint)));
                    if (!string.IsNullOrEmpty(path))
                    { _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow; return path; }
                }
                else
                {
                    var snap = _pathSnapshotAtMouseDown;
                    var nameHint = selectedTabName;

                    path = RunOnSta(() => WithRpcRetries(() => TryGetPathViaShellComFromPoint_Anchored(root, _childAtMouseDown, snap, nameHint)));
                    if (!string.IsNullOrEmpty(path))
                    { _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow; return path; }

                    path = RunOnSta(() => WithRpcRetries(() => TryGetPathViaShellComTabAware(root, snap, nameHint)));
                    if (!string.IsNullOrEmpty(path))
                    { _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow; return path; }
                }

                // 4) Force-edit only when not dragging
                if (!_lButtonDown)
                {
                    path = RunOnSta(() => TryGetPathViaUIA_ForceEditMode(root));
                    if (!string.IsNullOrEmpty(path))
                    { _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow; return path; }
                }

                // Diagnostics
                var sb = new System.Text.StringBuilder(128);
                GetClassName(root, sb, sb.Capacity);
                _logger.LogEvent($"Explorer path not found (class={sb.ToString()})", "ProtectedFolderDragDetector", LogLevel.Warning);

                _lastHwndCached = root; _lastPathCached = null; _lastPathWhen = DateTime.UtcNow;

                // 5) As last resort during drag, fall back to snapshot if we have one and it wasn't suppressed
                if (_lButtonDown && !_suppressSnapshotThisDrag && !string.IsNullOrEmpty(_pathSnapshotAtMouseDown))
                {
                    _logger.LogEvent("Falling back to snapshot path captured at mousedown.", "ProtectedFolderDragDetector", LogLevel.Info);
                    _lastHwndCached = root; _lastPathCached = _pathSnapshotAtMouseDown; _lastPathWhen = DateTime.UtcNow;
                    return _pathSnapshotAtMouseDown;
                }
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"GetCurrentExplorerPath error: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                return null;
            }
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

                // Prefix rule protects vault and all subfolders
                if (normalizedPath.StartsWith(normalizedVault, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }

            return false;
        }
        
        // Broad, language-agnostic UIA search:
        // - Look for ANY Edit/ComboBox descendants that support ValuePattern
        // - Return the first whose value "looks like" a filesystem path
        private string TryGetPathViaUIA_Broad(IntPtr hwnd)
        {
            try
            {
                var root = UIA.AutomationElement.FromHandle(hwnd);
                if (root == null) return null;

                // Search all Edit + ComboBox that have ValuePattern
                var cond = new UIA.OrCondition(
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Edit),
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.ComboBox)
                );

                var candidates = root.FindAll(UIA.TreeScope.Descendants, cond);
                for (int i = 0; i < candidates.Count; i++)
                {
                    var el = candidates[i];
                    try
                    {
                        // Fix 5: Also exclude offscreen elements to avoid hidden address bars in fallback
                        if ((bool)el.GetCurrentPropertyValue(UIA.AutomationElement.IsOffscreenProperty)) continue;
                        
                        if (!el.TryGetCurrentPattern(UIA.ValuePattern.Pattern, out object vpObj)) continue;
                        var vp = (UIA.ValuePattern)vpObj;
                        var val = vp.Current.Value?.Trim();
                        if (!LooksLikeFsPath(val)) continue;

                        // Filter out shell: and friendly surfaces
                        if (val.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) continue;
                        if (val.StartsWith("Home", StringComparison.OrdinalIgnoreCase)) continue;

                        return val;
                    }
                    catch { /* ignore individual element issues */ }
                }

                // Fallback: try the original name-based search (helps on some builds)
                var addr = root.FindFirst(
                    UIA.TreeScope.Descendants,
                    new UIA.AndCondition(
                        new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Edit),
                        new UIA.OrCondition(
                            new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address and search bar"),
                            new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address"),
                            new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Adresse")
                            // Add more localized variants here if needed
                        )
                    )
                );
                if (addr != null && addr.TryGetCurrentPattern(UIA.ValuePattern.Pattern, out object vpObj2))
                {
                    var vp2 = (UIA.ValuePattern)vpObj2;
                    var raw = vp2.Current.Value?.Trim();
                    if (LooksLikeFsPath(raw) && !raw.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("Home", StringComparison.OrdinalIgnoreCase))
                        return raw;
                }
            }
            catch
            {
                // element may go stale; let caller try COM fallback
            }
            return null;
        }

        // Shell COM exact match: match by exact HWND, then read LocationURL (active tab)
        // Late-bound to avoid references; requires x64 + adequate privileges.
        private string TryGetPathViaShellComExact(IntPtr rootExplorerHwnd)
        {
            dynamic shell = null;
            dynamic windows = null;
            
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;

                shell = Activator.CreateInstance(shellType);
                windows = shell.Windows();

                foreach (var w in windows)
                {
                    try
                    {
                        string fullName = (string)w.FullName; // path to explorer.exe / iexplore.exe
                        if (!fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        IntPtr hwnd = new IntPtr((long)w.HWND);
                        if (hwnd != rootExplorerHwnd)
                            continue;

                        string url = (string)w.LocationURL; // e.g., "file:///C:/Folder"
                        if (string.IsNullOrEmpty(url)) return null;

                        if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                        {
                            var uri = new Uri(url, UriKind.Absolute);
                            return uri.LocalPath; // unescaped C:\... or \\server\share...
                        }

                        if (url.StartsWith(@"\\") || LooksLikeFsPath(url))
                            return Uri.UnescapeDataString(url);

                        return null; // shell: or virtual view
                    }
                    catch { /* ignore this window */ }
                    finally
                    {
                        try { if (w != null) Marshal.ReleaseComObject(w); } catch { }
                    }
                }
            }
            catch
            {
                // COM not available / access denied / bitness mismatch
            }
            finally
            {
                try { if (windows != null) Marshal.ReleaseComObject(windows); } catch { }
                try { if (shell != null) Marshal.ReleaseComObject(shell); } catch { }
            }
            return null;
        }

        // Shell COM from-point method with anchoring (uses child HWND captured at mousedown)
        private string TryGetPathViaShellComFromPoint_Anchored(IntPtr rootExplorerHwnd, IntPtr childHint, string snapshotPath, string selectedTabName)
        {
            dynamic shell = null;
            dynamic windows = null;

            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;

                shell = Activator.CreateInstance(shellType);
                windows = shell.Windows();

                // If our child hint belongs to a transient overlay (PopupHost etc.), re-acquire at mousedown point.
                if (childHint != IntPtr.Zero)
                {
                    try
                    {
                        // re-point to the real child under the cursor captured at mouse-down
                        var atDown = WindowFromPoint(_mouseDownPoint);
                        if (atDown != IntPtr.Zero) childHint = atDown;
                    }
                    catch { }
                }

                // Determine anchor child + PID + expected root
                var childHwnd = childHint != IntPtr.Zero ? childHint : WindowFromPoint(_mouseDownPoint);
                IntPtr expectedRoot = rootExplorerHwnd != IntPtr.Zero ? rootExplorerHwnd : GetAncestor(childHwnd, GA_ROOT);

                GetWindowThreadProcessId(childHwnd, out uint childPid);

                // Adopt the child root if there's a mismatch (Win11 XAML PopupHost overlay issues)
                var childRoot = GetAncestor(childHwnd, GA_ROOT);
                if (expectedRoot == IntPtr.Zero || childRoot != expectedRoot) {
                    _logger.LogEvent(
                        $"Child window root mismatch: expected {expectedRoot:X}, got {childRoot:X} — adopting child root",
                        "ProtectedFolderDragDetector", LogLevel.Info);
                    expectedRoot = childRoot; // adopt the real root under the pointer
                }

                var candidates = new System.Collections.Generic.List<(string Path, int Score, string Reasons)>();
                string snapLeaf = PathLeaf(snapshotPath);
                string tabLeaf  = selectedTabName;
                string uiLeaf   = (_uiDownControlType == "TabItem") ? _uiDownName : null;

                foreach (var w in windows)
                {
                    try
                    {
                        string fullName = (string)w.FullName;
                        if (!fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        IntPtr frame = new IntPtr((long)w.HWND);

                        // must share the same top-level root
                        var frameRoot = GetAncestor(frame, GA_ROOT);
                        if (expectedRoot != IntPtr.Zero && frameRoot != expectedRoot)
                            continue;

                        string url = (string)w.LocationURL;
                        var localPath = UrlToLocalPath(url);
                        if (string.IsNullOrEmpty(localPath)) continue;

                        int score = 1000;
                        var rs = new System.Text.StringBuilder();

                        // Prefer the frame under the pointer by geometry
                        if (GetWindowRect(frameRoot != IntPtr.Zero ? frameRoot : frame, out var rc) && PtInRect(rc, _mouseDownPoint))
                        { score -= 220; rs.Append(" ptInWindow"); }

                        // Prefer same PID as the child under cursor
                        GetWindowThreadProcessId(frame, out uint framePid);
                        if (childPid != 0 && framePid == childPid)
                        { score -= 40; rs.Append(" pidMatch"); }

                        // Exact child is a (very) soft hint
                        bool exactChild = (frame == childHwnd);
                        if (exactChild) { score -= 5; rs.Append(" exactChild"); }

                        // Snapshot (only if provided)
                        if (!string.IsNullOrEmpty(snapshotPath))
                        {
                            if (PathsEqualNormalized(localPath, snapshotPath)) { score -= 120; rs.Append(" snapshotExact"); }
                            else
                            {
                                var leaf = PathLeaf(localPath);
                                if (!string.IsNullOrEmpty(leaf) && string.Equals(leaf, snapLeaf, StringComparison.OrdinalIgnoreCase))
                                { score -= 15; rs.Append(" snapshotLeaf"); }
                            }
                        }

                        // Selected tab name hint
                        if (!string.IsNullOrEmpty(tabLeaf))
                        {
                            var leaf = PathLeaf(localPath) ?? "";
                            if (string.Equals(leaf, tabLeaf, StringComparison.OrdinalIgnoreCase)) { score -= 100; rs.Append(" tabNameExact"); }
                            else if (leaf.IndexOf(tabLeaf, StringComparison.OrdinalIgnoreCase) >= 0) { score -= 40; rs.Append(" tabNamePart"); }
                        }

                        // The actual TabItem the user pressed (strongest)
                        if (!string.IsNullOrEmpty(uiLeaf))
                        {
                            var leaf = PathLeaf(localPath) ?? "";
                            if (string.Equals(leaf, uiLeaf, StringComparison.OrdinalIgnoreCase)) { score -= 400; rs.Append(" uiDownTabExact"); }
                            else if (leaf.IndexOf(uiLeaf, StringComparison.OrdinalIgnoreCase) >= 0) { score -= 120; rs.Append(" uiDownTabPart"); }
                        }

                        candidates.Add((localPath, score, rs.ToString()));
                    }
                    catch { /* ignore this window */ }
                    finally
                    {
                        try { if (w != null) Marshal.ReleaseComObject(w); } catch { }
                    }
                }

                if (candidates.Count == 0)
                {
                    _logger.LogEvent($"No matching COM window found for child {childHwnd:X}", "ProtectedFolderDragDetector", LogLevel.Info);
                    return null;
                }

                foreach (var c in candidates)
                    _logger.LogEvent($"COM candidate: '{c.Path}' score={c.Score} reasons={c.Reasons}", "ProtectedFolderDragDetector", LogLevel.Info);

                var best = candidates.OrderBy(c => c.Score).First();
                _logger.LogEvent($"COM selected: '{best.Path}' (score={best.Score})", "ProtectedFolderDragDetector", LogLevel.Info);
                return best.Path;
            }
            catch (COMException ex) when ((uint)ex.ErrorCode == 0x8001010D ||
                                           ex.Message.IndexOf("separated from its underlying RCW", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw; // let WithRpcRetries handle it
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Shell COM from-point failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                return null;
            }
            finally
            {
                try { if (windows != null) Marshal.ReleaseComObject(windows); } catch { }
                try { if (shell != null) Marshal.ReleaseComObject(shell); } catch { }
            }
        }

        // Tab-aware fallback with the same snapshot/tab-name scoring
        private string TryGetPathViaShellComTabAware(IntPtr rootExplorerHwnd, string snapshotPath, string selectedTabName)
        {
            dynamic shell = null;
            dynamic windows = null;

            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;

                shell = Activator.CreateInstance(shellType);
                windows = shell.Windows();

                var candidates = new System.Collections.Generic.List<(string Path, string Url, int Score, string Reason)>();
                string snapLeaf = PathLeaf(snapshotPath);
                string tabLeaf = selectedTabName;

                foreach (var w in windows)
                {
                    try
                    {
                        string fullName = (string)w.FullName;
                        if (!fullName.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase))
                            continue;

                        IntPtr hwnd = new IntPtr((long)w.HWND);

                        if (hwnd != rootExplorerHwnd && !IsChild(rootExplorerHwnd, hwnd))
                            continue;

                        string url = (string)w.LocationURL;
                        var localPath = UrlToLocalPath(url);
                        if (string.IsNullOrEmpty(localPath)) continue;

                        int score = 1000;
                        var reasons = new System.Text.StringBuilder();

                        if (!string.IsNullOrEmpty(snapshotPath))
                        {
                            if (PathsEqualNormalized(localPath, snapshotPath))
                            { score -= 100; reasons.Append(" snapshotExact"); }
                            else
                            {
                                var leaf = PathLeaf(localPath);
                                if (!string.IsNullOrEmpty(leaf) && string.Equals(leaf, snapLeaf, StringComparison.OrdinalIgnoreCase))
                                { score -= 10; reasons.Append(" snapshotLeaf"); }
                            }
                        }

                        if (!string.IsNullOrEmpty(tabLeaf))
                        {
                            var leaf = PathLeaf(localPath) ?? "";
                            if (string.Equals(leaf, tabLeaf, StringComparison.OrdinalIgnoreCase))
                            { score -= 8; reasons.Append(" tabNameExact"); }
                            else if (leaf.IndexOf(tabLeaf, StringComparison.OrdinalIgnoreCase) >= 0)
                            { score -= 5; reasons.Append(" tabNamePart"); }
                        }

                        candidates.Add((localPath, url, score, reasons.ToString()));
                    }
                    catch { /* ignore this window */ }
                    finally
                    {
                        try { if (w != null) Marshal.ReleaseComObject(w); } catch { }
                    }
                }

                if (candidates.Count == 0) return null;

                foreach (var c in candidates)
                {
                    _logger.LogEvent($"COM(tab) candidate: '{c.Path}' score={c.Score} reasons={c.Reason}", "ProtectedFolderDragDetector", LogLevel.Info);
                }

                var best = candidates.OrderBy(c => c.Score).First();
                _logger.LogEvent($"COM(tab) selected: '{best.Path}' (score={best.Score})", "ProtectedFolderDragDetector", LogLevel.Info);
                return best.Path;
            }
            catch
            {
                return null;
            }
            finally
            {
                try { if (windows != null) Marshal.ReleaseComObject(windows); } catch { }
                try { if (shell != null) Marshal.ReleaseComObject(shell); } catch { }
            }
        }

        // Option 4: Force the address bar into edit mode (Ctrl+L), read full path, then restore focus
        private string TryGetPathViaUIA_ForceEditMode(IntPtr hwnd)
        {
            UIA.AutomationElement prevFocus = null; // <-- hoisted so 'finally' can see it
            try
            {
                var root = UIA.AutomationElement.FromHandle(hwnd);
                if (root == null) return null;

                // Save current focus to restore later
                try { prevFocus = UIA.AutomationElement.FocusedElement; } catch { }

                // Put Explorer's address bar into edit mode
                SendCtrlL();
                Thread.Sleep(100); // small settle time

                // Re-find a visible Edit/ComboBox named Address... (now an editable textbox with full path)
                var addressEdits = root.FindAll(
                    UIA.TreeScope.Descendants,
                    new UIA.OrCondition(
                        new UIA.AndCondition(
                            new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Edit),
                            new UIA.OrCondition(
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address bar"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address and search bar"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Adresse")
                            )
                        ),
                        new UIA.AndCondition(
                            new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.ComboBox),
                            new UIA.OrCondition(
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address bar"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address and search bar"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address"),
                                new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Adresse")
                            )
                        )
                    )
                );

                UIA.AutomationElement addr = null;
                double bestTop = double.MaxValue;
                for (int i = 0; i < addressEdits.Count; i++)
                {
                    var el = addressEdits[i];
                    try
                    {
                        if ((bool)el.GetCurrentPropertyValue(UIA.AutomationElement.IsOffscreenProperty)) continue;
                        var rectObj = el.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                        if (rectObj is System.Windows.Rect r && r.Top < bestTop && r.Height > 5 && r.Width > 50)
                        {
                            bestTop = r.Top;
                            addr = el;
                        }
                    }
                    catch { }
                }

                if (addr != null && addr.TryGetCurrentPattern(UIA.ValuePattern.Pattern, out object vpObj))
                {
                    var vp = (UIA.ValuePattern)vpObj;
                    var raw = vp.Current.Value?.Trim();
                    _logger.LogEvent($"Force-edit address value: '{raw}'", "ProtectedFolderDragDetector", LogLevel.Info);

                    if (LooksLikeFsPath(raw) &&
                        !raw.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                        !raw.StartsWith("Home", StringComparison.OrdinalIgnoreCase))
                    {
                        return raw;
                    }
                }

                return null;
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Force-edit UIA failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                return null;
            }
            finally
            {
                // Restore the element that had focus before Ctrl+L, if any
                try { prevFocus?.SetFocus(); } catch { }
            }
        }
        // Enhanced UIA with visibility filtering and tab context
        // Primary Fix: Enhanced tab hierarchy detection
        // Secondary Fix: Improved mouse hit-test validation for tab content area
        private string TryGetPathViaUIA_Enhanced(IntPtr hwnd)
        {
            try
            {
                var root = UIA.AutomationElement.FromHandle(hwnd);
                if (root == null) return null;

                // Primary Fix: Find the selected tab first, then its associated address bar
                UIA.AutomationElement selectedTabItem = null;
                UIA.AutomationElement selectedTabContent = null;
                
                try
                {
                    // Find all tab items and identify the selected one
                    var allTabItems = root.FindAll(UIA.TreeScope.Descendants,
                        new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.TabItem))
                        .Cast<UIA.AutomationElement>()
                        .ToList();
                        
                    foreach (var tabItem in allTabItems)
                    {
                        try
                        {
                            // Check if this tab item is selected using SelectionItemPattern
                            if (tabItem.TryGetCurrentPattern(UIA.SelectionItemPattern.Pattern, out var siObj))
                            {
                                var selectionItem = (UIA.SelectionItemPattern)siObj;
                                if (selectionItem.Current.IsSelected)
                                {
                                    selectedTabItem = tabItem;
                                    _logger.LogEvent($"Found selected tab: {tabItem.Current.Name}", "ProtectedFolderDragDetector", LogLevel.Info);
                                    break;
                                }
                            }
                        }
                        catch { /* Continue checking other tabs */ }
                    }
                    
                    // If we found a selected tab, find its associated tab content pane
                    if (selectedTabItem != null)
                    {
                        // Look for TabItem's associated content - usually a sibling Pane or Group
                        var parent = UIA.TreeWalker.ControlViewWalker.GetParent(selectedTabItem);
                        if (parent != null)
                        {
                            // Find content pane associated with this tab
                            var contentPanes = parent.FindAll(UIA.TreeScope.Children,
                                new UIA.OrCondition(
                                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Pane),
                                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Group)
                                ))
                                .Cast<UIA.AutomationElement>()
                                .ToList();
                                
                            // Try to find content pane that matches the selected tab
                            selectedTabContent = contentPanes.FirstOrDefault();
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Tab selection detection failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Info);
                }

                // Secondary Fix: Enhanced mouse hit-test validation for tab content area
                UIA.AutomationElement mouseContextTab = null;
                try
                {
                    // Get element at mouse position
                    var elemAtPoint = UIA.AutomationElement.FromPoint(
                        new System.Windows.Point(_mouseDownPoint.X, _mouseDownPoint.Y));
                        
                    if (elemAtPoint != null)
                    {
                        _logger.LogEvent($"Element at mouse point: {elemAtPoint.Current.ControlType.ProgrammaticName} - {elemAtPoint.Current.Name}", "ProtectedFolderDragDetector", LogLevel.Info);
                        
                        // Walk up the tree to find which tab content area contains this element
                        var current = elemAtPoint;
                        while (current != null)
                        {
                            // Look for tab content container (Pane, Group, or similar)
                            var controlType = current.Current.ControlType;
                            if (controlType == UIA.ControlType.Pane || controlType == UIA.ControlType.Group)
                            {
                                // Check if this pane is associated with a tab by looking for nearby TabItems
                                var parentContainer = UIA.TreeWalker.ControlViewWalker.GetParent(current);
                                if (parentContainer != null)
                                {
                                    var nearbyTabs = parentContainer.FindAll(UIA.TreeScope.Children,
                                        new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.TabItem))
                                        .Cast<UIA.AutomationElement>()
                                        .ToList();
                                        
                                    // Find the selected tab among nearby tabs
                                    mouseContextTab = nearbyTabs.FirstOrDefault(tab =>
                                    {
                                        try
                                        {
                                            if (tab.TryGetCurrentPattern(UIA.SelectionItemPattern.Pattern, out var siObj))
                                            {
                                                var selItem = (UIA.SelectionItemPattern)siObj;
                                                return selItem.Current.IsSelected;
                                            }
                                        }
                                        catch { }
                                        return false;
                                    });
                                    
                                    if (mouseContextTab != null) break;
                                }
                            }
                            current = UIA.TreeWalker.ControlViewWalker.GetParent(current);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogEvent($"Mouse context detection failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Info);
                }

                // Validate tab context consistency
                if (selectedTabItem != null && mouseContextTab != null)
                {
                    if (!selectedTabItem.Equals(mouseContextTab))
                    {
                        _logger.LogEvent($"Tab mismatch detected - Selected: {selectedTabItem.Current.Name}, Mouse context: {mouseContextTab.Current.Name}", "ProtectedFolderDragDetector", LogLevel.Warning);
                        // Return null to force fallback to Shell COM method
                        return null;
                    }
                    else
                    {
                        _logger.LogEvent($"Tab context validated - both point to: {selectedTabItem.Current.Name}", "ProtectedFolderDragDetector", LogLevel.Info);
                    }
                }

                // ---- Address bar lookup (root-first, then scoped fallback) ----
                var windowRectObj = root.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                var windowRect = (windowRectObj is System.Windows.Rect wr) ? wr : new System.Windows.Rect(double.NegativeInfinity, double.NegativeInfinity, double.PositiveInfinity, double.PositiveInfinity);

                // Helper local predicates
                bool IsProbablyVisible(UIA.AutomationElement e)
                {
                    try
                    {
                        var off = (bool)e.GetCurrentPropertyValue(UIA.AutomationElement.IsOffscreenProperty);
                        var rectObj2 = e.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                        if (!(rectObj2 is System.Windows.Rect r) || r.Width < 5 || r.Height < 5) return false;
                        // treat as visible if it meaningfully intersects the window rect, even if IsOffscreen is flaky
                        bool intersects = !(r.Right < windowRect.Left || r.Left > windowRect.Right || r.Bottom < windowRect.Top || r.Top > windowRect.Bottom);
                        return intersects && !off;
                    }
                    catch { return false; }
                }

                bool LooksLikePathValue(UIA.AutomationElement e, out string val)
                {
                    val = null;
                    try
                    {
                        if (!e.TryGetCurrentPattern(UIA.ValuePattern.Pattern, out object vpObj)) return false;
                        var vp = (UIA.ValuePattern)vpObj;
                        val = vp.Current.Value?.Trim();
                        if (string.IsNullOrEmpty(val)) return false;
                        if (val.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return false;
                        if (val.StartsWith("Home", StringComparison.OrdinalIgnoreCase)) return false;
                        return LooksLikeFsPath(val);
                    }
                    catch { return false; }
                }

                bool IsSearchBox(UIA.AutomationElement e)
                {
                    try
                    {
                        var name = e.Current.Name ?? string.Empty;
                        if (name.IndexOf("search", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                        var autoId = e.GetCurrentPropertyValue(UIA.AutomationElement.AutomationIdProperty) as string;
                        if (!string.IsNullOrEmpty(autoId) && autoId.IndexOf("search", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                    catch { }
                    return false;
                }

                // 1) PASS A: Name-based match across the whole window (root)
                var nameCond = new UIA.OrCondition(
                    new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address bar"),
                    new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address and search bar"),
                    new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address"),
                    new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Adresse") // example localization
                );

                var typeCond = new UIA.OrCondition(
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Edit),
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.ComboBox)
                );

                var passA = root.FindAll(UIA.TreeScope.Descendants, new UIA.AndCondition(nameCond, typeCond));

                UIA.AutomationElement addr = null;
                string addrValue = null;
                double bestScore = double.MaxValue;

                for (int i = 0; i < passA.Count; i++)
                {
                    var el = passA[i];
                    if (!IsProbablyVisible(el)) continue;
                    if (IsSearchBox(el)) continue;
                    if (!LooksLikePathValue(el, out var v)) continue;

                    // Prefer nearer to the top edge (address bar lives near top chrome)
                    var rectObj2 = el.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                    var r = (System.Windows.Rect)rectObj2;
                    var score = r.Top; // smaller is better
                    if (score < bestScore) { bestScore = score; addr = el; addrValue = v; }
                }

                // 2) PASS B: If none found by name, do a heuristic pass on visible ValuePattern edits/combos near the top (exclude Search box)
                if (addr == null)
                {
                    var allEdits = root.FindAll(UIA.TreeScope.Descendants, typeCond);
                    for (int i = 0; i < allEdits.Count; i++)
                    {
                        var el = allEdits[i];
                        if (!IsProbablyVisible(el)) continue;
                        if (IsSearchBox(el)) continue;
                        if (!LooksLikePathValue(el, out var v)) continue;

                        var rectObj2 = el.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                        var r = (System.Windows.Rect)rectObj2;
                        // Heuristic: top third of the window and wide enough
                        bool nearTop = r.Top <= windowRect.Top + (windowRect.Height / 3.0);
                        bool wide = r.Width >= Math.Max(200, windowRect.Width * 0.25);
                        if (!(nearTop && wide)) continue;

                        var score = r.Top;
                        if (score < bestScore) { bestScore = score; addr = el; addrValue = v; }
                    }
                }

                // 3) Optional PASS C: If we still really want to scope to the selected tab content, try there too (fallback)
                if (addr == null && selectedTabContent != null)
                {
                    var scoped = selectedTabContent.FindAll(UIA.TreeScope.Descendants, new UIA.AndCondition(nameCond, typeCond));
                    for (int i = 0; i < scoped.Count; i++)
                    {
                        var el = scoped[i];
                        if (!IsProbablyVisible(el)) continue;
                        if (IsSearchBox(el)) continue;
                        if (!LooksLikePathValue(el, out var v)) continue;

                        var rectObj2 = el.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                        var r = (System.Windows.Rect)rectObj2;
                        var score = r.Top;
                        if (score < bestScore) { bestScore = score; addr = el; addrValue = v; }
                    }
                }

                if (addr != null && !string.IsNullOrEmpty(addrValue))
                {
                    _logger.LogEvent($"Address bar found (score={bestScore:0.0}): '{addr.Current.Name}' -> '{addrValue}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    return addrValue;
                }
                
                // Fix B: Try breadcrumb toolbar fallback before logging final warning
                var viaCrumbs = TryGetPathViaUIA_Breadcrumbs(root);
                if (!string.IsNullOrEmpty(viaCrumbs))
                {
                    _logger.LogEvent($"Address via breadcrumb toolbar: '{viaCrumbs}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    return viaCrumbs;
                }
                
                _logger.LogEvent("No address bar found in window (root/heuristic/scoped/breadcrumb all failed)", "ProtectedFolderDragDetector", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                _logger.LogEvent($"Enhanced UIA detection failed: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
            }
            return null;
        }

        // Helper method to find ancestor element of specified control type
        private UIA.AutomationElement FindAncestorOfType(UIA.AutomationElement element, UIA.ControlType controlType)
        {
            try
            {
                var walker = UIA.TreeWalker.ControlViewWalker;
                var current = element;
                
                while (current != null)
                {
                    var currentControlType = current.GetCurrentPropertyValue(UIA.AutomationElement.ControlTypeProperty) as UIA.ControlType;
                    if (currentControlType != null && currentControlType.Equals(controlType))
                        return current;
                    
                    current = walker.GetParent(current);
                }
            }
            catch { /* Tree walking can fail if elements go stale */ }
            
            return null;
        }

        // Fix B: Read path from breadcrumb toolbar when ValuePattern is unavailable
        private string TryGetPathViaUIA_Breadcrumbs(UIA.AutomationElement root)
        {
            try
            {
                // Find a toolbar that looks like the breadcrumb ("Address bar"/"Breadcrumb")
                var tbCond = new UIA.AndCondition(
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.ToolBar),
                    new UIA.OrCondition(
                        new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address bar"),
                        new UIA.PropertyCondition(UIA.AutomationElement.NameProperty, "Address and search bar"),
                        new UIA.PropertyCondition(UIA.AutomationElement.AutomationIdProperty, "Breadcrumb Parent"),
                        new UIA.PropertyCondition(UIA.AutomationElement.AutomationIdProperty, "AddressBandRoot")
                    )
                );

                var toolbars = root.FindAll(UIA.TreeScope.Descendants, tbCond);
                if (toolbars == null || toolbars.Count == 0) return null;

                // Pick the top-most visible toolbar
                UIA.AutomationElement tb = null;
                double bestTop = double.MaxValue;
                for (int i = 0; i < toolbars.Count; i++)
                {
                    var el = toolbars[i];
                    try
                    {
                        if ((bool)el.GetCurrentPropertyValue(UIA.AutomationElement.IsOffscreenProperty)) continue;
                        var rectObj = el.GetCurrentPropertyValue(UIA.AutomationElement.BoundingRectangleProperty);
                        if (rectObj is System.Windows.Rect r && r.Top < bestTop && r.Height > 5 && r.Width > 50)
                        {
                            bestTop = r.Top; tb = el;
                        }
                    } catch {}
                }
                if (tb == null) return null;

                // Crumbs are buttons inside the toolbar, left-to-right
                var buttons = tb.FindAll(
                    UIA.TreeScope.Descendants,
                    new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Button)
                );

                var names = Enumerable.Range(0, buttons.Count)
                    .Select(i => { try { return buttons[i].Current.Name; } catch { return null; } })
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToList();

                if (names.Count == 0) return null;

                // Map breadcrumb names to a filesystem path (best-effort)
                // Examples we handle: "This PC", "Local Disk (C:)", "Windows", "Temp"
                string MapFirstSegment(string s)
                {
                    // Drive like "Local Disk (C:)" or "Windows (C:)" -> "C:\"
                    var idx = s.IndexOf('(');
                    var idx2 = s.IndexOf(')');
                    if (idx >= 0 && idx2 > idx && idx2 - idx <= 5)
                    {
                        var inside = s.Substring(idx + 1, idx2 - idx - 1).Trim(); // e.g. C:
                        if (inside.Length == 2 && inside[1] == ':') return inside + @"\";
                    }
                    // UNC root might appear as "\\server" or "Network" segments — hard to resolve generically.
                    if (s.StartsWith(@"\\") && s.Length > 2) return s; // already UNC root
                    if (string.Equals(s, "This PC", StringComparison.OrdinalIgnoreCase)) return null; // skip hub node
                    if (string.Equals(s, "Home", StringComparison.OrdinalIgnoreCase)) return null;    // virtual
                    return s;
                }

                // Build a path; drop virtual hubs like "This PC"
                var first = MapFirstSegment(names.First()) ?? "";
                var rest  = names.Skip(1).Where(n =>
                    !string.Equals(n, "This PC", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(n, "Home", StringComparison.OrdinalIgnoreCase)
                );

                string path;
                if (first.EndsWith(@":\", StringComparison.Ordinal))
                    path = first + string.Join("\\", rest);
                else if (first.StartsWith(@"\\"))
                    path = first + (rest.Any() ? ("\\" + string.Join("\\", rest)) : "");
                else
                    return null; // likely a virtual location

                return LooksLikeFsPath(path) ? path : null;
            }
            catch { return null; }
        }
        
        // Simple path heuristics
        private static bool LooksLikeFsPath(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith(@"\\")) return true;      // UNC
            if (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')) return true; // C:\...
            return false;
        }
        
        // Helper method to determine if an element is part of the tab bar or chrome UI
        private bool IsTabOrChromeElement(UIA.AutomationElement element)
        {
            if (element == null) return false;
            
            try
            {
                var ct = element.Current.ControlType;
                var name = element.Current.Name ?? string.Empty;
                var autoId = element.GetCurrentPropertyValue(UIA.AutomationElement.AutomationIdProperty) as string ?? "";

                // Tabs / tab bar
                if (ct == UIA.ControlType.TabItem || ct == UIA.ControlType.Tab || autoId.IndexOf("Tab", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                // Titlebar / top chrome
                if (ct == UIA.ControlType.TitleBar || autoId.IndexOf("TitleBar", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                // XAML overlay/chrome frequently seen in Win11 Explorer
                if (string.Equals(name, "PopupHost", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Toolbar / menu chrome
                if (ct == UIA.ControlType.ToolBar || ct == UIA.ControlType.MenuBar)
                    return true;

                // Parent is tab/chrome?
                var parent = UIA.TreeWalker.ControlViewWalker.GetParent(element);
                if (parent != null)
                {
                    var pct = parent.Current.ControlType;
                    if (pct == UIA.ControlType.Tab || pct == UIA.ControlType.ToolBar || pct == UIA.ControlType.TitleBar)
                        return true;
                }
            }
            catch { /* best effort */ }
            
            return false;
        }
        
        // Helper to get control type name
        private string ControlTypeName(UIA.ControlType controlType)
        {
            if (controlType == null) return "Unknown";
            
            try {
                return controlType.ProgrammaticName.Replace("ControlType.", "");
            }
            catch {
                return controlType.ToString();
            }
        }
        
        
        #endregion
        
        #region IDisposable Implementation
        
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        
        protected virtual void Dispose(bool disposing)
        {
            if (!_isDisposed)
            {
                if (disposing)
                {
                    try
                    {
                        _holdCancellationTokenSource?.Cancel();
                        _holdCancellationTokenSource?.Dispose();
                    }
                    catch { }
                }
                
                if (_hook != IntPtr.Zero)
                {
                    try
                    {
                        UnhookWindowsHookEx(_hook);
                        _hook = IntPtr.Zero;
                        _logger.LogEvent("Drag detection hook removed.", "ProtectedFolderDragDetector", LogLevel.Info);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogEvent($"Error removing drag detection hook: {ex.Message}", "ProtectedFolderDragDetector", LogLevel.Error);
                    }
                }
                
                _isDisposed = true;
            }
        }
        
        ~ProtectedFolderDragDetector()
        {
            Dispose(false);
        }
        
        #endregion
    }
}
