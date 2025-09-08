using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UIA = System.Windows.Automation;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Intercepts Explorer drags that originate from the active tab whose label matches a protected folder.
    /// Implements the "new Phase 1-4" approach only:
    ///   1) Drag intent = LBUTTON down + move beyond system drag slop (no timers)
    ///   2) Foreground must be Explorer (CabinetWClass + explorer.exe)
    ///   3) Mouse-down must be on an item (UIA ListItem/DataItem) → real file drag; else lasso/empty
    ///   4) Active tab label (from window title) must match protected folder leaf (string contains/word-ish)
    /// If 2+3+4 are true → send ESC, optionally swallow further moves till button up, and raise Alert.
    /// </summary>
    public sealed class ProtectedFolderDragDetector : IDisposable
    {
        #region Win32

        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP   = 0x0202;
        private const int WM_MOUSEMOVE   = 0x0200;

        private const int SM_CXDRAG = 68;
        private const int SM_CYDRAG = 69;

        private const ushort VK_ESCAPE = 0x1B;
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        [DllImport("user32.dll")] private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT pt);
        
        // MSAA: AccessibleObjectFromPoint
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromPoint(POINT pt,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible ppacc,
            [MarshalAs(UnmanagedType.Struct)] out object pvarChild);

        // Minimal IAccessible (we only need a few members)
        [ComImport, Guid("618736E0-3C3D-11CF-810C-00AA00389B71"),
         InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IAccessible
        {
            [DispId(-5000)] string get_accName([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5002)] object get_accRole([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5018)] string get_accDefaultAction([In, MarshalAs(UnmanagedType.Struct)] object varChild);
        }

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
            public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo;
        }

        #endregion

        #region Fields

        private readonly MainWindow _mainWindow;    // For compatibility with existing integration
        private readonly Logger _logger;
        private readonly string _vaultRoot;         // e.g., "C:\\Vault\\Team"
        private readonly string _vaultLeaf;         // e.g., "Team" (legacy single folder)
        
        // Enhanced multi-folder support
        private readonly GitLikeBackupManager? _backupManager;          // Reference to backup manager
        private readonly HashSet<string> _protectedLeafNames;           // Multiple leaf folder names
        private readonly HashSet<string> _protectedRelativeDirectories; // Relative directory paths
        private readonly object _protectedFoldersLock = new object();   // Thread safety for folder updates

        // FIX #1: Enhanced delegate reference management to prevent GC issues
        private readonly LowLevelMouseProc _mouseProc;
        private IntPtr _hook = IntPtr.Zero;
        private GCHandle _mouseProcHandle;  // Keep delegate alive explicitly

        private volatile bool _lButtonDown;
        private volatile bool _blockMovesUntilUp;
        private POINT _downPt;
        private volatile bool _clickedOnItem;   // set at mouse-down by UIA hit-test
        private int _decisionOnce;              // 0 → not decided this press; 1 → decided

        private readonly int _dragDx;
        private readonly int _dragDy;

        private bool _isDisposed = false;

        #endregion

        #region Public API (Maintaining Original Constructor Signature)

        /// <summary>
        /// Constructor maintaining compatibility with existing MainWindow integration.
        /// Gets vault path from MainWindow's selected vault path.
        /// Uses legacy single-folder detection mode.
        /// </summary>
        /// <param name="mainWindow">Main window instance for vault path and UI coordination</param>
        /// <param name="logger">Logger instance for event logging</param>
        public ProtectedFolderDragDetector(MainWindow mainWindow, Logger logger)
            : this(mainWindow, logger, null)
        {
        }

        /// <summary>
        /// Enhanced constructor with GitLikeBackupManager support for multi-folder detection.
        /// Enables detection of drags from vault root and all protected subfolders.
        /// </summary>
        /// <param name="mainWindow">Main window instance for vault path and UI coordination</param>
        /// <param name="logger">Logger instance for event logging</param>
        /// <param name="backupManager">Backup manager for multi-folder detection (null for legacy mode)</param>
        public ProtectedFolderDragDetector(MainWindow mainWindow, Logger logger, GitLikeBackupManager? backupManager)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _backupManager = backupManager;

            // Initialize collections for multi-folder support
            _protectedLeafNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _protectedRelativeDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Get vault path from MainWindow's selected vault (using proper method)
            var vaultPath = _mainWindow.GetSelectedVaultPath();
            
            if (string.IsNullOrWhiteSpace(vaultPath))
            {
                // Default fallback - log warning but continue
                _logger?.LogEvent("No vault path found in MainWindow - using default protection", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Warning);
                _vaultRoot = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                _vaultLeaf = "Documents";
            }
            else
            {
                _vaultRoot = System.IO.Path.GetFullPath(vaultPath).TrimEnd('\\');
                _vaultLeaf = System.IO.Path.GetFileName(_vaultRoot);
            }

            // FIX #1: Create delegate and pin it in memory to prevent GC collection
            _mouseProc = MouseHookCallback;
            _mouseProcHandle = GCHandle.Alloc(_mouseProc, GCHandleType.Normal);
            _logger?.LogEvent($"Mouse proc delegate created and pinned: {_mouseProc.Method.Name}", nameof(ProtectedFolderDragDetector));

            _dragDx = Math.Max(10, GetSystemMetrics(SM_CXDRAG));
            _dragDy = Math.Max(10, GetSystemMetrics(SM_CYDRAG));

            // Setup multi-folder detection if backup manager is available
            if (_backupManager != null)
            {
                SetupBackupManagerIntegration();
                RefreshProtectedLeafNames();
                _logger?.LogEvent($"ProtectedFolderDragDetector initialized with multi-folder support for vault: {_vaultRoot}", 
                    nameof(ProtectedFolderDragDetector));
            }
            else
            {
                // Legacy mode: add single vault leaf to collections for consistency
                lock (_protectedFoldersLock)
                {
                    _protectedLeafNames.Add(_vaultLeaf);
                }
                _logger?.LogEvent($"ProtectedFolderDragDetector initialized in legacy mode for vault: {_vaultRoot} (leaf: {_vaultLeaf})", 
                    nameof(ProtectedFolderDragDetector));
            }

            // FIX #2 & #3: Install hook on UI thread as the very last operation after all initialization
            // This ensures proper thread context for message routing and all fields are ready
            InstallHookOnUIThread();
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            
            try { 
                // Unsubscribe from backup manager events
                if (_backupManager != null)
                {
                    _backupManager.FileProtectionChanged -= OnFileProtectionChanged;
                    _logger?.LogEvent("Backup manager event unsubscribed", nameof(ProtectedFolderDragDetector));
                }
                
                if (_hook != IntPtr.Zero) 
                {
                    UnhookWindowsHookEx(_hook);
                    _logger?.LogEvent("Drag detection hook uninstalled", nameof(ProtectedFolderDragDetector));
                }
                
                // FIX #1: Free the pinned delegate handle
                if (_mouseProcHandle.IsAllocated)
                {
                    _mouseProcHandle.Free();
                    _logger?.LogEvent("Mouse proc delegate handle freed", nameof(ProtectedFolderDragDetector));
                }
            }
            catch (Exception ex) 
            {
                _logger?.LogEvent($"Error during disposal: {ex.Message}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
            
            _hook = IntPtr.Zero;
            _isDisposed = true;
        }

        #endregion

        #region Multi-Folder Detection Support

        /// <summary>
        /// Setup integration with GitLikeBackupManager for real-time folder updates
        /// </summary>
        private void SetupBackupManagerIntegration()
        {
            if (_backupManager == null) return;

            try
            {
                // Subscribe to file protection changes to update folder lists dynamically
                _backupManager.FileProtectionChanged += OnFileProtectionChanged;
                _logger?.LogEvent("Backup manager integration setup completed", nameof(ProtectedFolderDragDetector));
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to setup backup manager integration: {ex.Message}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        /// <summary>
        /// Handle file protection changes from backup manager
        /// </summary>
        private void OnFileProtectionChanged(object sender, FileProtectionEventArgs e)
        {
            try
            {
                _logger?.LogEvent($"File protection changed - refreshing protected folder lists", 
                    nameof(ProtectedFolderDragDetector));
                RefreshProtectedLeafNames();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling file protection change: {ex.Message}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        /// <summary>
        /// Refresh the protected leaf names and relative directories from backup manager
        /// </summary>
        private void RefreshProtectedLeafNames()
        {
            if (_backupManager == null)
            {
                _logger?.LogEvent("Cannot refresh protected folders - no backup manager available", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Warning);
                return;
            }

            try
            {
                lock (_protectedFoldersLock)
                {
                    // Clear existing data
                    _protectedLeafNames.Clear();
                    _protectedRelativeDirectories.Clear();

                    // Get updated data from backup manager
                    var leafNames = _backupManager.GetProtectedFolderLeafNames();
                    var relativeDirs = _backupManager.GetProtectedRelativeDirectories();

                    // Update collections
                    foreach (var leafName in leafNames)
                    {
                        _protectedLeafNames.Add(leafName);
                    }

                    foreach (var relativeDir in relativeDirs)
                    {
                        _protectedRelativeDirectories.Add(relativeDir);
                    }

                    _logger?.LogEvent($"Protected folders refreshed - {_protectedLeafNames.Count} leaf names, {_protectedRelativeDirectories.Count} directories", 
                        nameof(ProtectedFolderDragDetector));
                    
                    if (_logger != null && _protectedLeafNames.Count > 0)
                    {
                        var leafList = string.Join(", ", _protectedLeafNames);
                        _logger.LogEvent($"Protected leaf names: [{leafList}]", nameof(ProtectedFolderDragDetector));
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to refresh protected folder names: {ex.Message}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        #endregion

        #region Hook

        /// <summary>
        /// FIX #2: Ensures hook installation happens on UI thread for proper message routing
        /// Low-level hooks need to be installed on a thread with a message pump (UI thread)
        /// </summary>
        private void InstallHookOnUIThread()
        {
            try
            {
                _logger?.LogEvent($"InstallHookOnUIThread: Current thread - UI: {_mainWindow.Dispatcher.CheckAccess()}, ApartmentState: {Thread.CurrentThread.GetApartmentState()}, ID: {Thread.CurrentThread.ManagedThreadId}", 
                    nameof(ProtectedFolderDragDetector));

                if (_mainWindow.Dispatcher.CheckAccess())
                {
                    // Already on UI thread, install directly
                    _logger?.LogEvent("Already on UI thread - installing hook directly", nameof(ProtectedFolderDragDetector));
                    InstallHook();
                }
                else
                {
                    // Switch to UI thread for hook installation
                    _logger?.LogEvent("Not on UI thread - dispatching hook installation to UI thread", nameof(ProtectedFolderDragDetector));
                    _mainWindow.Dispatcher.Invoke(() =>
                    {
                        _logger?.LogEvent($"On UI thread after dispatch - Thread ID: {Thread.CurrentThread.ManagedThreadId}, ApartmentState: {Thread.CurrentThread.GetApartmentState()}", 
                            nameof(ProtectedFolderDragDetector));
                        InstallHook();
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"InstallHookOnUIThread error: {ex.Message} | StackTrace: {ex.StackTrace}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        private void InstallHook()
        {
            try
            {
                _logger?.LogEvent($"Starting hook installation - Thread context: UI={_mainWindow.Dispatcher.CheckAccess()}, ApartmentState={Thread.CurrentThread.GetApartmentState()}, ID={Thread.CurrentThread.ManagedThreadId}", 
                    nameof(ProtectedFolderDragDetector));
                
                using var cur = Process.GetCurrentProcess();
                using var mod = cur.MainModule;
                var hMod = GetModuleHandle(mod?.ModuleName);
                
                _logger?.LogEvent($"Module handle obtained: {hMod} (module: {mod?.ModuleName})", 
                    nameof(ProtectedFolderDragDetector));
                
                _hook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, hMod, 0);

                if (_hook == IntPtr.Zero)
                {
                    var errorCode = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"Failed to install mouse hook for drag detection. Error code: {errorCode}", 
                        nameof(ProtectedFolderDragDetector), LogLevel.Error);
                }
                else
                {
                    _logger?.LogEvent($"Drag detection hook installed successfully. Hook handle: {_hook}", 
                        nameof(ProtectedFolderDragDetector));
                    _logger?.LogEvent($"Hook installation state - _isDisposed: {_isDisposed}, _mouseProc != null: {_mouseProc != null}, Thread UI: {_mainWindow.Dispatcher.CheckAccess()}", 
                        nameof(ProtectedFolderDragDetector));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"InstallHook error: {ex.Message} | StackTrace: {ex.StackTrace}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            // FIX #1: Add debug logging to verify callback is being invoked
            if (nCode < 0 || _isDisposed) 
            {
                if (nCode < 0) _logger?.LogEvent($"MouseHookCallback: nCode < 0 ({nCode}), passing through", nameof(ProtectedFolderDragDetector));
                if (_isDisposed) _logger?.LogEvent("MouseHookCallback: Instance disposed, passing through", nameof(ProtectedFolderDragDetector));
                return CallNextHookEx(_hook, nCode, wParam, lParam);
            }

            try
            {
                int msg = wParam.ToInt32();
                _logger?.LogEvent($"MouseHookCallback: Received message {msg} (nCode={nCode})", nameof(ProtectedFolderDragDetector));

                if (msg == WM_LBUTTONDOWN)
                {
                    var hs = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    _lButtonDown = true;
                    _blockMovesUntilUp = false;
                    _downPt = hs.pt;
                    Interlocked.Exchange(ref _decisionOnce, 0);

                    // Phase 3: classify at mouse-down (cheap single UIA hit-test)
                    _clickedOnItem = HitIsListItemAtPoint(_downPt);
                    
                    // Optional: Debug log UIA chain for first few drags to troubleshoot
                    // Uncomment this line temporarily if you need to see what's under the cursor:
                    // DebugLogUiaChain(_downPt);
                }
                else if (msg == WM_MOUSEMOVE)
                {
                    if (_lButtonDown && _blockMovesUntilUp) return (IntPtr)1; // swallow while blocked

                    if (_lButtonDown && _decisionOnce == 0)
                    {
                        var hs = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        int dx = Math.Abs(hs.pt.X - _downPt.X);
                        int dy = Math.Abs(hs.pt.Y - _downPt.Y);

                        // Phase 1: drag intent (movement-only trigger)
                        if (dx >= _dragDx || dy >= _dragDy)
                        {
                            if (Interlocked.Exchange(ref _decisionOnce, 1) == 0)
                            {
                                // Debug alert: Phase 1 drag intent detected
                                // COMMENTED OUT during testing to avoid foreground flips that invalidate UIA checks
                                 _mainWindow.Dispatcher.BeginInvoke(new Action(() =>
                                 {
                                     try
                                     {
                                         MessageBox.Show($"🎯 DRAG INTENT DETECTED\n" +
                                             $"━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                                             $"📍 Start Position: ({_downPt.X}, {_downPt.Y})\n" +
                                             $"📐 Movement Delta: dx={dx}, dy={dy}\n" +
                                             $"🎚️ Drag Threshold: {_dragDx}x{_dragDy}\n" +
                                             $"\n🔍 PRELIMINARY UIA CHECK:\n" +
                                             $"   • Mouse-down hit test: {(_clickedOnItem ? "✅ On item (file drag likely)" : "❓ Not on item (will re-check)")}\n" +
                                             $"\n⚡ NEXT STEP: Starting decision process...\n" +
                                             $"   Will anchor UIA detection to Explorer window and\n" +
                                             $"   perform comprehensive item detection.", 
                                             "🎯 Phase 1: Drag Intent Detected", MessageBoxButton.OK, MessageBoxImage.Information);
                                     }
                                     catch { /* ignore alert errors */ }
                                 }));
                                
                                StartDecision();
                            }
                        }
                    }
                }
                else if (msg == WM_LBUTTONUP)
                {
                    _lButtonDown = false;
                    _blockMovesUntilUp = false;
                    _clickedOnItem = false;
                    Interlocked.Exchange(ref _decisionOnce, 0);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Hook error: {ex.Message}", nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }

            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        #endregion

        #region Phases

        /// <summary>Phase 2+4 decision with robust anchored UIA detection</summary>
        private void StartDecision()
        {
            try
            {
                // Phase 2 first (we need hwnd to anchor UIA anyway)
                if (!ForegroundIsExplorer(out var hwnd, out var title))
                {
                    _logger?.LogEvent("Foreground window is not Explorer - ignoring drag", nameof(ProtectedFolderDragDetector));
                    return;
                }

                // Phase 3: if our optimistic mouse-down test said "not on item",
                // do a robust re-check anchored to the Explorer hwnd.
                if (!_clickedOnItem)
                {
                    if (!IsFileItemUnderPoint(hwnd, _downPt))
                    {
                        // still not on an item → treat as lasso/empty
                        _logger?.LogEvent("Mouse down not on item - ignoring drag", nameof(ProtectedFolderDragDetector));
                        
                        // Debug alert: Lasso/empty drag detected
                        _mainWindow.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try
                            {
                                var dpi = GetDpiForWindow(hwnd);
                                var logicalPt = ToLogicalForUia(hwnd, _downPt);
                                MessageBox.Show($"🚫 LASSO/EMPTY DRAG DETECTED\n" +
                                    $"━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                                    $"📍 Physical coords: ({_downPt.X}, {_downPt.Y})\n" +
                                    $"📍 Logical coords: ({logicalPt.X:F1}, {logicalPt.Y:F1})\n" +
                                    $"🖥️ Explorer HWND: 0x{hwnd.ToInt64():X}\n" +
                                    $"📊 Window DPI: {dpi}\n" +
                                    $"\n🔍 UIA DETECTION RESULTS:\n" +
                                    $"   • Initial mouse-down test: {(_clickedOnItem ? "✅ On item" : "❌ Not on item")}\n" +
                                    $"   • Anchored re-check (both coords): ❌ Not on item\n" +
                                    $"   • Final result: LASSO/EMPTY DRAG\n" +
                                    $"\n⚡ OPERATION: ✅ ALLOW (not blocking)\n" +
                                    $"   This appears to be a lasso selection or empty area drag.\n" +
                                    $"   No files are being dragged, so operation is permitted.", 
                                    "🔍 UIA Detection: Lasso/Empty Drag", MessageBoxButton.OK, MessageBoxImage.Information);
                            }
                            catch { /* ignore alert errors */ }
                        }));
                        
                        return;
                    }
                    _clickedOnItem = true; // upgrade: it IS a file drag
                }

                // Phase 4: title indicates protected tab?
                bool isVaultTab = LooksLikeActiveTabIsVault(title);
                if (!isVaultTab) 
                {
                    _logger?.LogEvent($"Active tab '{title}' does not match vault leaf '{_vaultLeaf}' - allowing drag", 
                        nameof(ProtectedFolderDragDetector));
                    
                    // Debug alert: Valid drag (not from protected folder)
                    _mainWindow.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            var dpi = GetDpiForWindow(hwnd);
                            var logicalPt = ToLogicalForUia(hwnd, _downPt);
                            MessageBox.Show($"✅ VALID FILE DRAG DETECTED\n" +
                                $"━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                                $"📍 Physical coords: ({_downPt.X}, {_downPt.Y})\n" +
                                $"📍 Logical coords: ({logicalPt.X:F1}, {logicalPt.Y:F1})\n" +
                                $"🖥️ Explorer Window: '{title}'\n" +
                                $"🗂️ Protected Vault: '{_vaultLeaf}'\n" +
                                $"📊 Window DPI: {dpi}\n" +
                                $"\n🔍 UIA DETECTION RESULTS:\n" +
                                $"   • Initial test: {(_clickedOnItem ? "✅ On item" : "❌ Not on item → ✅ Upgraded on re-check")}\n" +
                                $"   • Multi-coord detection: ✅ FILE ITEM DETECTED\n" +
                                $"\n🛡️ PROTECTION CHECK:\n" +
                                $"   • Is protected tab: {(isVaultTab ? "🔒 YES" : "🔓 NO")}\n" +
                                $"   • Tab matches vault: {(isVaultTab ? "⚠️ MATCH" : "✅ NO MATCH")}\n" +
                                $"\n⚡ OPERATION: ✅ ALLOW (not from protected folder)\n" +
                                $"   File drag detected but source is not protected.", 
                                "🔍 UIA Detection: Valid File Drag", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        catch { /* ignore alert errors */ }
                    }));
                    
                    return;
                }
                
                // Protected: cancel & block moves until up
                SendEscapeKey();
                _blockMovesUntilUp = true;
                _logger?.LogEvent($"Blocked drag from protected tab (title='{title}', vault='{_vaultLeaf}')", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Warning);
                
                // Debug alert: Protected drag detected - will be blocked
                _mainWindow.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var dpi = GetDpiForWindow(hwnd);
                        var logicalPt = ToLogicalForUia(hwnd, _downPt);
                        MessageBox.Show($"🚨 PROTECTED FILE DRAG BLOCKED\n" +
                            $"━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                            $"📍 Physical coords: ({_downPt.X}, {_downPt.Y})\n" +
                            $"📍 Logical coords: ({logicalPt.X:F1}, {logicalPt.Y:F1})\n" +
                            $"🖥️ Explorer Window: '{title}'\n" +
                            $"🗂️ Protected Vault: '{_vaultLeaf}'\n" +
                            $"📊 Window DPI: {dpi}\n" +
                            $"\n🔍 UIA DETECTION RESULTS:\n" +
                            $"   • Initial test: {(_clickedOnItem ? "✅ On item" : "❌ Not on item → ✅ Upgraded on re-check")}\n" +
                            $"   • Multi-coord detection: ✅ FILE ITEM DETECTED\n" +
                            $"\n🛡️ PROTECTION CHECK:\n" +
                            $"   • Is protected tab: 🔒 YES\n" +
                            $"   • Tab matches vault: ⚠️ MATCH CONFIRMED\n" +
                            $"   • Security policy: 🚫 BLOCK DRAG\n" +
                            $"\n⚡ OPERATION: 🛑 BLOCKED (from protected folder)\n" +
                            $"   File drag from protected folder has been cancelled.\n" +
                            $"   ESC key sent to interrupt the drag operation.", 
                            "🛡️ Security: Protected Drag Blocked", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    catch { /* ignore alert errors */ }
                }));
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Decision error: {ex.Message}", nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        /// <summary>Phase 2: must be Explorer (class + exe name) - now returns HWND for anchored UIA</summary>
        private bool ForegroundIsExplorer(out IntPtr hwnd, out string title)
        {
            title = string.Empty;
            hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;

            var cls = new StringBuilder(128);
            GetClassName(hwnd, cls, cls.Capacity);
            var className = cls.ToString();

            var sbTitle = new StringBuilder(1024);
            GetWindowText(hwnd, sbTitle, sbTitle.Capacity);
            title = sbTitle.ToString();

            GetWindowThreadProcessId(hwnd, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                return className == "CabinetWClass" &&
                       p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Phase 3: single UIA hit-test at mouse-down to decide "on item" vs "background".</summary>
        private static bool HitIsListItemAtPoint(POINT pt)
        {
            return RunOnSta(() =>
            {
                try
                {
                    var el = UIA.AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y));
                    if (el == null) return false;

                    // First try Control view
                    var walker = UIA.TreeWalker.ControlViewWalker;
                    if (IsInsideItemByWalking(el, walker)) return true;

                    // Fallback: Raw view can see through some virtualization/xaml islands
                    var rawWalker = UIA.TreeWalker.RawViewWalker;
                    return IsInsideItemByWalking(el, rawWalker);
                }
                catch (Exception ex)
                {
                    // Log UIA errors for debugging but don't fail the detection
                    System.Diagnostics.Debug.WriteLine($"UIA hit test error: {ex.Message}");
                    return false;
                }
            });
        }

        /// <summary>
        /// Robust file item detection at point:
        /// 1) UIA FromPoint (physical + 96-DPI)
        /// 2) UIA anchored at child HWND under the cursor (WindowFromPoint)
        /// 3) Enumerate likely item types (incl. Custom+SelectionItem) under anchored subtree
        /// 4) MSAA AccessibleObjectFromPoint fallback (role/default action)
        /// </summary>
        private static bool IsFileItemUnderPoint(IntPtr explorerHwnd, POINT pt)
        {
            return RunOnSta(() =>
            {
                // --- 1) UIA FromPoint (both coord spaces) ---
                try
                {
                    var pRaw = new System.Windows.Point(pt.X, pt.Y);
                    var pDpi = ToLogicalForUia(explorerHwnd, pt);

                    var hitRaw = UIA.AutomationElement.FromPoint(pRaw);
                    if (AscendIsItem(hitRaw)) return true;

                    var hitDpi = UIA.AutomationElement.FromPoint(pDpi);
                    if (AscendIsItem(hitDpi)) return true;
                }
                catch { /* ignore and keep going */ }

                // --- 2) Anchor at child HWND under the cursor ---
                UIA.AutomationElement anchor = null;
                try
                {
                    var child = WindowFromPoint(pt);
                    if (child != IntPtr.Zero)
                    {
                        anchor = UIA.AutomationElement.FromHandle(child);
                        if (AscendIsItem(anchor)) return true; // sometimes child is already the item or inside it
                    }
                }
                catch { /* continue */ }

                // If child anchor is null, fall back to explorer root; else use the anchor subtree
                UIA.AutomationElement root = null;
                try
                {
                    root = (anchor != null) ? anchor : UIA.AutomationElement.FromHandle(explorerHwnd);
                }
                catch { }

                // --- 3) Enumerate likely item types under anchored subtree ---
                try
                {
                    if (root != null)
                    {
                        var cond = new UIA.OrCondition(
                            new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.ListItem),
                            new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.DataItem),
                            new UIA.AndCondition(
                                new UIA.PropertyCondition(UIA.AutomationElement.ControlTypeProperty, UIA.ControlType.Custom),
                                new UIA.PropertyCondition(UIA.AutomationElement.IsSelectionItemPatternAvailableProperty, true)
                            )
                        );

                        var pRaw = new System.Windows.Point(pt.X, pt.Y);
                        var pDpi = ToLogicalForUia(explorerHwnd, pt);
                        const double tol = 6.0;

                        var items = root.FindAll(UIA.TreeScope.Subtree, cond);
                        for (int i = 0; i < items.Count; i++)
                        {
                            try
                            {
                                var r = items[i].Current.BoundingRectangle;
                                if (r.IsEmpty) continue;

                                bool containsRaw = pRaw.X >= r.Left - tol && pRaw.X <= r.Right + tol &&
                                                   pRaw.Y >= r.Top  - tol && pRaw.Y <= r.Bottom + tol;

                                bool containsDpi = pDpi.X >= r.Left - tol && pDpi.X <= r.Right + tol &&
                                                   pDpi.Y >= r.Top  - tol && pDpi.Y <= r.Bottom + tol;

                                if (containsRaw || containsDpi)
                                    return true;
                            }
                            catch { /* continue */ }
                        }
                    }
                }
                catch { /* continue */ }

                // --- 4) MSAA fallback: AccessibleObjectFromPoint ---
                try
                {
                    if (LooksLikeMsaaListItem(pt)) return true;
                }
                catch { /* ignore */ }

                return false;
            });
        }

        /// <summary>
        /// MSAA hit-test: treat as a file item if role looks like a list/tree item
        /// or default action looks like "Open".
        /// This works even when UIA cannot see through the XAML island.
        /// </summary>
        private static bool LooksLikeMsaaListItem(POINT pt)
        {
            IAccessible acc = null;
            IAccessible childAcc = null;
            try
            {
                object childVar;
                if (AccessibleObjectFromPoint(pt, out acc, out childVar) < 0 || acc == null)
                    return false;

                // If we got a child IAccessible, drill into it
                object target = 0; // CHILDID_SELF
                if (childVar is int ci && ci != 0)
                {
                    target = ci;
                }
                else if (childVar is IAccessible cacc)
                {
                    childAcc = cacc;
                    acc = childAcc;
                    target = 0; // self of the child acc
                }

                // Role
                int role = 0;
                try
                {
                    var r = acc.get_accRole(target);
                    if (r is int ri) role = ri;
                    else if (r is uint ru) role = unchecked((int)ru);
                }
                catch { /* ignore */ }

                // Default action
                string defAct = "";
                try { defAct = acc.get_accDefaultAction(target) ?? ""; } catch { }

                // Heuristics:
                // ROLE_SYSTEM_LISTITEM is 0x22 (34). Tree/outline items vary; don't hardcode all.
                // Also accept anything whose default action says "Open" (localized UIs often keep "Open").
                if (role == 0x22 /* listitem */)
                    return true;

                if (!string.IsNullOrEmpty(defAct) &&
                    defAct.IndexOf("open", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;

                // If neither matched, not confident it's a file row
                return false;
            }
            finally
            {
                try { if (childAcc != null) Marshal.FinalReleaseComObject(childAcc); } catch { }
                try { if (acc != null) Marshal.FinalReleaseComObject(acc); } catch { }
            }
        }

        private static bool AscendIsItem(UIA.AutomationElement el)
        {
            if (el == null) return false;
            return Ascend(el, UIA.TreeWalker.ControlViewWalker) ||
                   Ascend(el, UIA.TreeWalker.RawViewWalker);

            static bool Ascend(UIA.AutomationElement start, UIA.TreeWalker walker)
            {
                int depth = 0;
                for (var cur = start; cur != null && depth < 64; cur = SafeGetParent(cur, walker), depth++)
                {
                    try
                    {
                        var ct = cur.Current.ControlType;
                        if (ct == UIA.ControlType.ListItem ||
                            ct == UIA.ControlType.DataItem ||
                            ct == UIA.ControlType.TreeItem)
                            return true;

                        // Win11 Explorer sometimes surfaces items as Custom but selectable
                        if (ct == UIA.ControlType.Custom &&
                            cur.TryGetCurrentPattern(UIA.SelectionItemPattern.Pattern, out _))
                            return true;
                    }
                    catch { /* keep walking */ }
                }
                return false;
            }
        }
        
        /// <summary>
        /// Helper: run a function on a temporary STA thread and return its result
        /// UIA calls are more reliable when run on STA threads
        /// </summary>
        private static T RunOnSta<T>(Func<T> func)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return func();

            T result = default!;
            Exception ex = null!;
            var t = new Thread(() =>
            {
                try { result = func(); } catch (Exception e) { ex = e; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (ex != null) throw ex;
            return result;
        }
        
        /// <summary>
        /// Walks up the UIA tree looking for ListItem/DataItem/TreeItem ancestors
        /// Doesn't break on Pane/List to handle Win11 Explorer's nested structure
        /// </summary>
        private static bool IsInsideItemByWalking(UIA.AutomationElement start, UIA.TreeWalker walker)
        {
            int depth = 0;
            for (var cur = start; cur != null && depth < 64; cur = SafeGetParent(cur, walker), depth++)
            {
                try
                {
                    // Primary heuristic: ControlType is an item type
                    var ct = cur.Current.ControlType;
                    if (ct == UIA.ControlType.ListItem ||
                        ct == UIA.ControlType.DataItem ||
                        ct == UIA.ControlType.TreeItem)
                        return true;

                    // Secondary heuristic: supports selection or invoke patterns (common for items)
                    if (HasAnyPattern(cur, UIA.SelectionItemPatternIdentifiers.Pattern, UIA.InvokePatternIdentifiers.Pattern))
                        return true;

                    // Tertiary heuristic: bounding rect looks like an item container and contains the point of the starting element
                    // Note: we don't have the original point here; skip to avoid false positives.
                }
                catch
                {
                    // Ignore per-node exceptions and keep walking
                }
            }
            return false;
        }

        private static UIA.AutomationElement SafeGetParent(UIA.AutomationElement el, UIA.TreeWalker walker)
        {
            try { return walker.GetParent(el); } catch { return null; }
        }

        /// <summary>
        /// Convert physical pixel coordinates to logical (96-DPI) coordinates for UIA
        /// Handles DPI scaling mismatches between low-level hook and UIA providers
        /// </summary>
        private static System.Windows.Point ToLogicalForUia(IntPtr hwnd, POINT pt)
        {
            try
            {
                // If app is Per-Monitor-V2 aware, many providers already use physical px;
                // trying both raw and logical covers both worlds.
                int dpi = GetDpiForWindow(hwnd);
                if (dpi <= 0) dpi = 96;
                double scale = 96.0 / dpi;                 // physical -> logical(96)
                return new System.Windows.Point(pt.X * scale, pt.Y * scale);
            }
            catch
            {
                return new System.Windows.Point(pt.X, pt.Y);
            }
        }

        private static bool HasAnyPattern(UIA.AutomationElement el, params UIA.AutomationPattern[] patterns)
        {
            foreach (var p in patterns)
            {
                try
                {
                    if (el.TryGetCurrentPattern(p, out _)) return true;
                }
                catch { /* ignore */ }
            }
            return false;
        }
        
        /// <summary>
        /// Debug helper: logs the UIA element chain at a point for troubleshooting
        /// Call this temporarily during testing to see what's under the cursor
        /// </summary>
        private void DebugLogUiaChain(POINT pt)
        {
            RunOnSta<object?>(() =>
            {
                try
                {
                    var el = UIA.AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y));
                    var walker = UIA.TreeWalker.RawViewWalker;
                    int depth = 0;
                    var sb = new StringBuilder();
                    for (var cur = el; cur != null && depth < 20; cur = walker.GetParent(cur), depth++)
                        sb.Append($" -> {cur.Current.ControlType?.ProgrammaticName}/{cur.Current.ClassName}");
                    _logger?.LogEvent($"UIA chain at point ({pt.X},{pt.Y}): {sb}", "UIA");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error logging UIA chain: {ex.Message}", "UIA", LogLevel.Error);
                }
                return null; // RunOnSta needs a return value
            });
        }

        /// <summary>
        /// Phase 4: Enhanced multi-folder title check.
        /// We treat the active tab as "vault" when the Explorer window title contains any protected folder leaf name.
        /// Supports both legacy single-folder mode and enhanced multi-folder detection.
        /// </summary>
        private bool LooksLikeActiveTabIsVault(string windowTitle)
        {
            if (string.IsNullOrEmpty(windowTitle)) return false;

            // Fallback to legacy single folder check if no backup manager
            if (_backupManager == null)
            {
                return LegacyVaultTabCheck(windowTitle);
            }

            // Enhanced multi-folder check
            lock (_protectedFoldersLock)
            {
                if (_protectedLeafNames.Count == 0)
                {
                    _logger?.LogEvent("No protected leaf names available for title check", nameof(ProtectedFolderDragDetector), LogLevel.Warning);
                    return LegacyVaultTabCheck(windowTitle); // Fallback to legacy
                }

                // Check against all protected leaf names
                foreach (string leafName in _protectedLeafNames)
                {
                    if (TitleContainsLeafName(windowTitle, leafName))
                    {
                        _logger?.LogEvent($"Window title '{windowTitle}' matches protected leaf '{leafName}'", nameof(ProtectedFolderDragDetector));
                        return true;
                    }
                }
            }

            _logger?.LogEvent($"Window title '{windowTitle}' does not match any protected folders", nameof(ProtectedFolderDragDetector));
            return false;
        }

        /// <summary>
        /// Legacy single-folder vault tab check for backward compatibility
        /// </summary>
        private bool LegacyVaultTabCheck(string windowTitle)
        {
            if (string.IsNullOrEmpty(_vaultLeaf)) return false;
            if (string.IsNullOrEmpty(windowTitle)) return false;

            return TitleContainsLeafName(windowTitle, _vaultLeaf);
        }

        /// <summary>
        /// Enhanced word boundary check for leaf name in window title
        /// Handles various Explorer title formats and reduces false positives
        /// </summary>
        private bool TitleContainsLeafName(string windowTitle, string leafName)
        {
            if (string.IsNullOrEmpty(windowTitle) || string.IsNullOrEmpty(leafName)) return false;

            // Basic case-insensitive contains check
            int idx = windowTitle.IndexOf(leafName, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;

            // Enhanced word boundary refinement to avoid matching substrings
            // (e.g., avoid matching "Team" in "Teamwork" or "MyTeam")
            bool leftOk = (idx == 0) || !char.IsLetterOrDigit(windowTitle[idx - 1]);
            int end = idx + leafName.Length;
            bool rightOk = (end >= windowTitle.Length) || !char.IsLetterOrDigit(windowTitle[end]);

            return leftOk && rightOk;
        }

        #endregion

        #region Helpers

        private static void SendEscapeKey()
        {
            try
            {
                var down = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE } } };
                var up   = new INPUT { type = INPUT_KEYBOARD, U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_ESCAPE, dwFlags = KEYEVENTF_KEYUP } } };
                SendInput(2, new[] { down, up }, Marshal.SizeOf<INPUT>());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SendEscapeKey error: {ex.Message}");
            }
        }

        /// <summary>
        /// Shows a drag prevention alert using standard MessageBox.
        /// Maintains compatibility with existing UI patterns in the application.
        /// </summary>
        /// <param name="message">Alert message to display</param>
        private void ShowDragAlert(string message)
        {
            try
            {
                MessageBox.Show(
                    message,
                    "Drag Operation Blocked",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing drag alert message: {ex.Message}", 
                    nameof(ProtectedFolderDragDetector), LogLevel.Error);
            }
        }

        #endregion
    }
}