using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Forms;
using System.Windows.Interop;
using TaktisLiteDLP;
using TaktisLiteDLP.ComAdapters;
using TaktisLiteDLP.Uia;

namespace Taktis_Lite_DLP
{
    /// <summary>
    /// Monitors clipboard operations to prevent unauthorized copying of data from the secure vault.
    /// Uses Windows API hooks to intercept clipboard changes and validate context.
    /// </summary>
    public class ClipboardWatcher : IDisposable
    {
        #region Windows API Declarations
        // Constants for clipboard monitoring
        private const int WM_CLIPBOARDUPDATE = 0x031D;
        
        // Constants for keyboard hook - Print Screen prevention and paste detection
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int WM_SYSKEYDOWN = 0x0104;
        private const int WM_KEYUP = 0x0101;
        private const int WM_SYSKEYUP = 0x0105;
        private const int VK_SNAPSHOT = 0x2C; // Print Screen key
        private const int VK_MENU = 0x12; // Alt key
        private const int VK_SHIFT = 0x10; // Shift key
        
        // Additional constants for paste detection (Phase 1-A)
        private const int VK_CONTROL = 0x11;
        private const int VK_LCONTROL = 0xA2;
        private const int VK_RCONTROL = 0xA3;
        private const int VK_LSHIFT = 0xA0;
        private const int VK_RSHIFT = 0xA1;
        private const int VK_LMENU = 0xA4; // Left Alt
        private const int VK_RMENU = 0xA5; // Right Alt
        private const int VK_V = 0x56;
        private const int VK_INSERT = 0x2D;
        private const int VK_RETURN = 0x0D;
        
        // MSAA/WinEvent constants for paste detection fallback
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, 
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
            
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        
        // MSAA/oleacc.dll P/Invoke for accessibility fallback
        // P/Invoke: use 'out object' for VARIANT child
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromEvent(
            IntPtr hwnd, int idObject, int idChild,
            [MarshalAs(UnmanagedType.Interface)] out IAccessible ppacc,
            [MarshalAs(UnmanagedType.Struct)] out object pvarChild);
        
        private const uint EVENT_OBJECT_INVOKED = 0x8013;
        private const uint EVENT_OBJECT_SELECTION = 0x8006;
        private const uint EVENT_OBJECT_FOCUS = 0x8005;
        private const uint EVENT_OBJECT_SELECTIONADD = 0x8007;
        private const uint EVENT_OBJECT_CREATE = 0x8000;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
        private const uint EVENT_SYSTEM_MENUPOPUPEND = 0x0007;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint WINEVENT_SKIPOWNTHREAD = 0x0001;
        
        // MSAA role constants
        private const int ROLE_SYSTEM_MENUITEM = 0x0C; // 12
        private const int ROLE_SYSTEM_MENUPOPUP = 0x0B; // 11 - Popup menus
        private const int ROLE_SYSTEM_SEPARATOR = 0x15; // 21
        private const int ROLE_SYSTEM_PUSHBUTTON = 0x2B; // 43 - Standard buttons
        private const int ROLE_SYSTEM_SPLITBUTTON = 0x3E; // 62 - Split/dropdown buttons
        private const int CHILDID_SELF = 0; // self object
        
        // Combined hook flags for better filtering
        private const uint HOOK_FLAGS = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNTHREAD | WINEVENT_SKIPOWNPROCESS;
        
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
        
        // --- Mouse hook (Method 1) ---
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP   = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }
        
        // Mouse hook P/Invoke (overload for LowLevelMouseProc)
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        
        // Add DefaultAction (optional but useful)
        [ComImport]
        [Guid("618736e0-3c3d-11cf-810c-00aa00389b71")]
        [InterfaceType(ComInterfaceType.InterfaceIsDual)]
        private interface IAccessible
        {
            [DispId(-5000)] string get_accName([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5003)] string get_accValue([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5006)] string get_accKeyboardShortcut([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5002)] object get_accRole([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5001)] object get_accState([In, MarshalAs(UnmanagedType.Struct)] object varChild);
            [DispId(-5018)] string get_accDefaultAction([In, MarshalAs(UnmanagedType.Struct)] object varChild);
        }
        
        // Windows API functions for clipboard monitoring
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        
        // P/Invokes for mouse hook message pump
        [DllImport("user32.dll")] static extern sbyte GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint idThread, uint Msg, UIntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
        private const uint WM_QUIT = 0x0012;

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardOwner();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("psapi.dll")]
        private static extern uint GetModuleFileNameEx(IntPtr hProcess, IntPtr hModule, 
            [Out] StringBuilder lpBaseName, [In] [MarshalAs(UnmanagedType.U4)] int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);
        
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        // Windows API functions for keyboard hook
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        
        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        // Foreground window + metadata
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        
        // DPI-related APIs for HiDPI hit-test conversion
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);
        
        // MSAA API declarations for LibreOffice fallback
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint dwObjectID, 
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppvObject);
            
        [DllImport("oleacc.dll")]
        private static extern int AccessibleObjectFromPoint(POINT pt, out IntPtr ppacc, out object pvarChild);
        
        private static readonly Guid IID_IAccessible = new Guid("{618736e0-3c3d-11cf-810c-00aa00389b71}");
        private const uint OBJID_CLIENT = 0xFFFFFFFC;

        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;
        
        // Delegate for keyboard hook procedure
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);
        
        // Structure for keyboard input
        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }
        #endregion

        #region Private Fields
        private IntPtr _windowHandle;
        private HwndSource _hwndSource = null!;
        private string _vaultPath;
        private bool _isMonitoring;
        private HashSet<string> _authorizedProcesses;
        private Logger _logger;
        private SettingsManager _settingsManager;
        private bool _disposed = false;
        
        // F/G fields: backup manager ref and protected filename index
        private TaktisLiteDLP.GitLikeBackupManager? _backupManager;
        // Cached, case-insensitive, filename-only index (e.g., "Report.docx")
        private HashSet<string>? _protectedFilenameIndex;
        private readonly object _protectedIndexLock = new();
        // Debug storage for troubleshooting F/G operations
        private List<string> _lastRawProtectedFiles = new();
        private List<string> _lastProcessedFilenames = new();
        
        // Keyboard hook fields for Print Screen prevention
        private IntPtr _keyboardHook = IntPtr.Zero;
        private LowLevelKeyboardProc _keyboardProc;
        private bool _keyboardHookInstalled = false;

        // UI Automation fields for paste button detection (Phase 1-B) - Enhanced
        private AutomationEventHandler _pasteInvokeHandler;
        private AutomationEventHandler _pasteSelectionHandler;
        private AutomationEventHandler _menuOpenHandler;
        private AutomationEventHandler _menuCloseHandler;
        private AutomationFocusChangedEventHandler _focusChangeHandler;
        // Per-event-type debouncing to avoid suppressing legitimate back-to-back events
        // Increased for Chrome selection spam - arm-then-invoke strategy also helps
        private DateTime _lastUiaInvokeTs = DateTime.MinValue;
        private DateTime _lastUiaSelectionTs = DateTime.MinValue;
        private static readonly TimeSpan _uiaDebounce = TimeSpan.FromMilliseconds(500);
        
        // Improvement 3: Temporary menu subscriptions for targeted paste detection
        private readonly List<(AutomationElement el, AutomationEventHandler h1, AutomationEventHandler h2)> _tempMenuSubs = new();
        
        // Improvement 2: Structure change handler and deferred menu scanning
        private StructureChangedEventHandler _structureChangedHandler;
        private System.Windows.Threading.DispatcherTimer? _menuScanTimer;
        
        // MSAA/WinEvent fields for fallback paste detection
        private IntPtr _winEventHookInvoked = IntPtr.Zero;
        private IntPtr _winEventHookSelection = IntPtr.Zero;
        private IntPtr _winEventHookMenuStart = IntPtr.Zero;
        private IntPtr _winEventHookMenuEnd = IntPtr.Zero;
        private IntPtr _winEventHookFocus = IntPtr.Zero;
        private IntPtr _winEventHookSelectionAdd = IntPtr.Zero;
        private IntPtr _winEventHookShow = IntPtr.Zero;
        private IntPtr _winEventHookCreate = IntPtr.Zero;
        private WinEventDelegate _winEventDelegate;
        private bool _winEventHooksInstalled = false;
        
        // Step 2: STA worker for MSAA event processing
        private BlockingCollection<(uint evt, IntPtr hwnd, int idObj, int idChild, uint t)>? _msaaQ;
        private Thread? _msaaSta;
        
        
        // "Focus -> Enter" assist for menus that don't raise Invoke
        private volatile bool _menuOpen;
        private AutomationElement? _armedPasteElement;
        private DateTime _armedAt;
        private readonly TimeSpan _armedWindow = TimeSpan.FromMilliseconds(2000);
        
        // Keyboard paste shortcut detection fields (Phase 1-A)
        private volatile bool _ctrlDown;
        private volatile bool _shiftDown;
        private volatile bool _altDown;
        private DateTime _lastPasteShortcutAlert = DateTime.MinValue;
        private readonly TimeSpan _pasteShortcutDebounce = TimeSpan.FromMilliseconds(300);
        
        // MSAA debounce fields
        private readonly TimeSpan _msaaDebounce = TimeSpan.FromMilliseconds(350);
        private DateTime _lastMsaaFire = DateTime.MinValue;
        
        // Cross-method paste debounce to unify B.1/B.2 and avoid double alerts
        private DateTime _lastPasteIntent = DateTime.MinValue;
        private readonly TimeSpan _pasteIntentDebounce = TimeSpan.FromMilliseconds(300);
        
        // Long-lived UIA event thread to keep COM apartment alive
        private Thread? _uiaEvtThread;
        private System.Windows.Threading.Dispatcher? _uiaEvtDispatcher;
        
        // Enhanced paste detection patterns with regex support and multilingual coverage
        private static readonly System.Text.RegularExpressions.Regex[] _pasteNameRegexes = {
            new System.Text.RegularExpressions.Regex(@"\bpaste\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"\btempel\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Indonesian
            new System.Text.RegularExpressions.Regex(@"\bcolar\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Portuguese
            new System.Text.RegularExpressions.Regex(@"\bpegar\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Spanish
            new System.Text.RegularExpressions.Regex(@"\bcoller\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // French
            new System.Text.RegularExpressions.Regex(@"\beinfügen\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // German
            new System.Text.RegularExpressions.Regex(@"\bincolla\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Italian
            new System.Text.RegularExpressions.Regex(@"\b(粘贴|貼上|ペースト)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Chinese/Japanese
            new System.Text.RegularExpressions.Regex(@"\bвставить\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Russian
            // Additional language coverage
            new System.Text.RegularExpressions.Regex(@"\bplakken\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Dutch
            new System.Text.RegularExpressions.Regex(@"\bwklej\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Polish
            new System.Text.RegularExpressions.Regex(@"\bvložit\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Czech
            new System.Text.RegularExpressions.Regex(@"\byapıştır\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Turkish
            new System.Text.RegularExpressions.Regex(@"\b붙여넣기\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase), // Korean
            new System.Text.RegularExpressions.Regex(@"paste\s*special", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"paste\s*format", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"paste\s*values", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        };
        
        private static readonly System.Text.RegularExpressions.Regex[] _pasteIdRegexes = {
            new System.Text.RegularExpressions.Regex(@"(paste|edit_?paste|cmd_?paste|paste_?button|ribbon_?paste)", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"id_?(edit|cmd)?_?paste", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"(home|edit)_?paste", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        };
        
        private static readonly System.Text.RegularExpressions.Regex[] _pasteAccelRegexes = {
            new System.Text.RegularExpressions.Regex(@"ctrl\+v", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"shift\+insert", System.Text.RegularExpressions.RegexOptions.IgnoreCase),
            new System.Text.RegularExpressions.Regex(@"ctrl\+shift\+v", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
        };

        // Mouse hook fields for left-click paste button detection
        private IntPtr _mouseHook = IntPtr.Zero;
        private LowLevelMouseProc _mouseProc;
        private bool _mouseHookInstalled = false;
private readonly TimeSpan _leftClickWindow = TimeSpan.FromMilliseconds(1800); // Extended window for right-click -> menu -> click Paste
        private DateTime _lastLButtonDownAt = DateTime.MinValue;
        private DateTime _lastLButtonUpAt = DateTime.MinValue;
        private DateTime _lastRButtonUpAt = DateTime.MinValue;
        private POINT _lastLButtonUpPt;
        private Thread? _uiaHitTestSta;
        private BlockingCollection<(POINT pt, DateTime at)>? _hitQueue;
        private volatile bool _hitWorkerRunning = false;
        
        // Dedicated mouse hook thread and sync
        private Thread? _mouseHookThread;
        private AutoResetEvent _mouseReady = new(false);
        private uint _mouseHookThreadId;

        // Events
        public event EventHandler<ClipboardViolationEventArgs>? ClipboardViolationDetected;
        public event EventHandler<ScreenshotAttemptEventArgs>? ScreenshotAttemptDetected;
        public event EventHandler<PasteDetectedEventArgs>? PasteDetected;
        #endregion

        #region Constructor and Initialization
        /// <summary>
        /// Initializes the ClipboardWatcher with the specified vault path and logger.
        /// </summary>
        /// <param name="vaultPath">Path to the secure vault folder</param>
        /// <param name="logger">Logger instance for recording events</param>
        /// <param name="settingsManager">Settings manager instance</param>
        /// <param name="backupManager">Backup manager for protected file index (Steps 4-5)</param>
        public ClipboardWatcher(
            string vaultPath, 
            Logger logger, 
            SettingsManager? settingsManager = null,
            TaktisLiteDLP.GitLikeBackupManager? backupManager = null)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _settingsManager = settingsManager ?? SettingsManager.Instance;
            _authorizedProcesses = new HashSet<string>();
            
            _backupManager = backupManager;
            if (_backupManager != null)
            {
                _backupManager.FileProtectionChanged += OnProtectedListChanged;
                _backupManager.CommitCreated += OnBackupCommitCreated;
            }
            
            // Initialize keyboard hook procedure (keep reference to prevent GC)
            _keyboardProc = KeyboardHookCallback;
            
            InitializeWindowHandle();
        }

        /// <summary>
        /// Creates a hidden window handle for receiving clipboard notifications.
        /// This is required because clipboard monitoring needs a window handle.
        /// </summary>
        private void InitializeWindowHandle()
        {
            try
            {
                // Create a hidden window for clipboard notifications
                var windowParams = new HwndSourceParameters("ClipboardWatcher")
                {
                    Height = 0,
                    Width = 0,
                    PositionX = 0,
                    PositionY = 0,
                    WindowStyle = unchecked((int)0x80000000) // WS_POPUP - hidden window
                };

                _hwndSource = new HwndSource(windowParams);
                _windowHandle = _hwndSource.Handle;
                _hwndSource.AddHook(WndProc);

                _logger?.LogEvent($"ClipboardWatcher initialized with window handle: {_windowHandle}", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing ClipboardWatcher window handle: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                throw;
            }
        }
        #endregion

        #region Public Methods
        /// <summary>
        /// Starts monitoring clipboard operations and screenshot prevention.
        /// Registers this window to receive clipboard update notifications and installs keyboard hook.
        /// </summary>
        public async Task StartMonitoringAsync()
        {
            if (_isMonitoring || _windowHandle == IntPtr.Zero)
                return;

            try
            {
                // Register for clipboard format change notifications
                bool success = AddClipboardFormatListener(_windowHandle);
                if (!success)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"Failed to register clipboard listener. Error: {error}");
                }
                
                // Fix #2: Install keyboard hook on UI thread (low-level hooks need message pump)
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        InstallKeyboardHook();
                    });
                }
                else
                {
                    // Fallback: install on current thread if no WPF application context
                    InstallKeyboardHook();
                }
                
                // Start paste button detection (Phase 1-B)
                StartPasteButtonDetection();
                
                // Install mouse hook and start UIA hit-test worker for enhanced paste detection (Method 1)
                InstallMouseHook();
                StartUiaHitTestWorker();

                _isMonitoring = true;
                _logger?.LogEvent("ClipboardWatcher monitoring, screenshot prevention, and paste button detection started successfully", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting clipboard monitoring: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                throw;
            }
        }

        /// <summary>
        /// Stops monitoring clipboard operations, unregisters the listener, and removes keyboard hook.
        /// </summary>
        public async Task StopMonitoringAsync()
        {
            if (!_isMonitoring || _windowHandle == IntPtr.Zero)
                return;

            try
            {
                RemoveClipboardFormatListener(_windowHandle);
                
                // Uninstall keyboard hook
                UninstallKeyboardHook();
                
                // Stop paste button detection
                StopPasteButtonDetection();
                
                // Cleanup mouse hook and UIA hit-test worker for enhanced paste detection (Method 1)
                UninstallMouseHook();
                StopUiaHitTestWorker();
                
                _isMonitoring = false;
                _logger?.LogEvent("ClipboardWatcher monitoring, screenshot prevention, and paste button detection stopped", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping clipboard monitoring: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }

        /// <summary>
        /// Adds a process to the list of authorized processes.
        /// These processes are allowed to copy data from the vault.
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        public void AddAuthorizedProcess(string processPath)
        {
            if (!string.IsNullOrEmpty(processPath))
            {
                lock (_authorizedProcesses)
                {
                    _authorizedProcesses.Add(processPath.ToLowerInvariant());
                }
            }
        }

        /// <summary>
        /// Removes a process from the authorized list.
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        public void RemoveAuthorizedProcess(string processPath)
        {
            if (!string.IsNullOrEmpty(processPath))
            {
                lock (_authorizedProcesses)
                {
                    _authorizedProcesses.Remove(processPath.ToLowerInvariant());
                }
            }
        }
        
        /// <summary>
        /// Sets the GitLikeBackupManager instance for filename-based protection.
        /// This allows late injection of the backup manager after FileSystemOperationDetector initialization.
        /// </summary>
        /// <param name="backupManager">GitLikeBackupManager instance to use for protected filename index</param>
        public void SetBackupManager(TaktisLiteDLP.GitLikeBackupManager? backupManager)
        {
            // Unsubscribe from old backup manager events if any
            if (_backupManager != null)
            {
                _backupManager.FileProtectionChanged -= OnProtectedListChanged;
                _backupManager.CommitCreated -= OnBackupCommitCreated;
            }
            
            _backupManager = backupManager;
            
            // Subscribe to new backup manager events if provided
            if (_backupManager != null)
            {
                _backupManager.FileProtectionChanged += OnProtectedListChanged;
                _backupManager.CommitCreated += OnBackupCommitCreated;
                
                _logger?.LogEvent("Backup manager set for ClipboardWatcher - filename-based protection enabled", "ClipboardWatcher");
                
                // Clear cached index to force rebuild on next access
                lock (_protectedIndexLock)
                {
                    _protectedFilenameIndex = null;
                }
            }
            else
            {
                _logger?.LogEvent("Backup manager cleared from ClipboardWatcher - filename-based protection disabled", "ClipboardWatcher");
            }
        }
        #endregion
        
        #region Enhanced Paste Button Detection (Phase 1-B)
        /// <summary>
        /// Starts comprehensive paste detection with multiple UIA events and MSAA fallback.
        /// This implements the enhanced Phase 1-B of the paste detection system.
        /// </summary>
        private void StartPasteButtonDetection()
        {
            try
            {
                StartUiaEventHandlers();
                StartWinEventHooks();
                _logger?.LogEvent("Enhanced paste button detection started (UIA + MSAA)", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting enhanced paste button detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stops all paste detection mechanisms.
        /// </summary>
        private void StopPasteButtonDetection()
        {
            try
            {
                StopWinEventHooks();
                StopUiaEventHandlers();
                _logger?.LogEvent("Enhanced paste button detection stopped", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping enhanced paste button detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Starts UI Automation event handlers for multiple paste-related events.
        /// Creates a long-lived STA thread with message pump to keep UIA subscriptions alive.
        /// Uses CacheRequest to cache properties at subscription time to avoid ElementNotAvailableException.
        /// </summary>
        private void StartUiaEventHandlers()
        {
            if (_uiaEvtThread != null) return;

            _uiaEvtThread = new Thread(() =>
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.VerifyAccess();
                _uiaEvtDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;

                try
                {
                    // register all handlers on this STA
                    _pasteInvokeHandler    = OnUiaPasteInvoked;
                    _pasteSelectionHandler = OnUiaPasteSelection;
                    _menuOpenHandler       = OnMenuOpened;
                    _menuCloseHandler      = OnMenuClosed;
                    _focusChangeHandler    = OnAutomationFocusChanged;

                    // Create cache request to cache properties at subscription time
                    var cr = new CacheRequest();
                    cr.Add(AutomationElement.NameProperty);
                    cr.Add(AutomationElement.AutomationIdProperty);
                    cr.Add(AutomationElement.ControlTypeProperty);
                    cr.Add(AutomationElement.AcceleratorKeyProperty);
                    cr.Add(AutomationElement.AccessKeyProperty);
                    cr.Add(AutomationElement.HelpTextProperty);
                    cr.TreeScope = TreeScope.Element;

                    using (cr.Activate())
                    {
                        Automation.AddAutomationEventHandler(
                            InvokePattern.InvokedEvent, AutomationElement.RootElement, TreeScope.Subtree, _pasteInvokeHandler);

                        Automation.AddAutomationEventHandler(
                            SelectionItemPattern.ElementSelectedEvent, AutomationElement.RootElement, TreeScope.Subtree, _pasteSelectionHandler);

                        Automation.AddAutomationEventHandler(
                            AutomationElement.MenuOpenedEvent, AutomationElement.RootElement, TreeScope.Subtree, _menuOpenHandler);

                        Automation.AddAutomationEventHandler(
                            AutomationElement.MenuClosedEvent, AutomationElement.RootElement, TreeScope.Subtree, _menuCloseHandler);

                        Automation.AddAutomationFocusChangedEventHandler(_focusChangeHandler);
                        
                        // Add structure changed handler
                        _structureChangedHandler = OnStructureChanged;
                        Automation.AddStructureChangedEventHandler(
                            AutomationElement.RootElement, TreeScope.Subtree, _structureChangedHandler);
                    }

                    _logger?.LogEvent("UIA event handlers registered with cached properties (long-lived STA).", "ClipboardWatcher");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error starting UIA handlers: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }

                // keep this apartment alive
                System.Windows.Threading.Dispatcher.Run();
            })
            { IsBackground = true, Name = "UIA-Event-STA" };
            _uiaEvtThread.SetApartmentState(ApartmentState.STA);
            _uiaEvtThread.Start();
        }
        
        /// <summary>
        /// Stops UI Automation event handlers by shutting down the long-lived STA thread.
        /// </summary>
        private void StopUiaEventHandlers()
        {
            if (_uiaEvtDispatcher == null) return;

            _uiaEvtDispatcher.Invoke(() =>
            {
                try
                {
                    if (_pasteInvokeHandler != null)
                        Automation.RemoveAutomationEventHandler(InvokePattern.InvokedEvent, AutomationElement.RootElement, _pasteInvokeHandler);
                    if (_pasteSelectionHandler != null)
                        Automation.RemoveAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, AutomationElement.RootElement, _pasteSelectionHandler);
                    if (_menuOpenHandler != null)
                        Automation.RemoveAutomationEventHandler(AutomationElement.MenuOpenedEvent, AutomationElement.RootElement, _menuOpenHandler);
                    if (_menuCloseHandler != null)
                        Automation.RemoveAutomationEventHandler(AutomationElement.MenuClosedEvent, AutomationElement.RootElement, _menuCloseHandler);
                    if (_focusChangeHandler != null)
                        Automation.RemoveAutomationFocusChangedEventHandler(_focusChangeHandler);
                    if (_structureChangedHandler != null)
                        Automation.RemoveStructureChangedEventHandler(AutomationElement.RootElement, _structureChangedHandler);
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error stopping UIA handlers: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
                finally
                {
                    _logger?.LogEvent("UIA event handlers removed.", "ClipboardWatcher");
                }

                // shut down this STA
                _uiaEvtDispatcher.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
            });

            _uiaEvtThread = null;
            _uiaEvtDispatcher = null;
        }
        
        /// <summary>
        /// Starts WinEvent hooks for MSAA fallback paste detection.
        /// </summary>
        private void StartWinEventHooks()
        {
            if (_winEventHooksInstalled) return;
            
            try
            {
                _winEventDelegate = WinEventProc;
                
                // Hook OBJECT_INVOKED events with improved flags
                _winEventHookInvoked = SetWinEventHook(
                    EVENT_OBJECT_INVOKED, EVENT_OBJECT_INVOKED,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Hook OBJECT_SELECTION events with improved flags
                _winEventHookSelection = SetWinEventHook(
                    EVENT_OBJECT_SELECTION, EVENT_OBJECT_SELECTION,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Hook menu popup events with improved flags
                _winEventHookMenuStart = SetWinEventHook(
                    EVENT_SYSTEM_MENUPOPUPSTART, EVENT_SYSTEM_MENUPOPUPSTART,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                _winEventHookMenuEnd = SetWinEventHook(
                    EVENT_SYSTEM_MENUPOPUPEND, EVENT_SYSTEM_MENUPOPUPEND,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Step 3: Hook additional MSAA events Chrome prefers
                _winEventHookFocus = SetWinEventHook(
                    EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                _winEventHookSelectionAdd = SetWinEventHook(
                    EVENT_OBJECT_SELECTIONADD, EVENT_OBJECT_SELECTIONADD,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Hook OBJECT_SHOW events for Chrome menu popup detection
                _winEventHookShow = SetWinEventHook(
                    EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Hook OBJECT_CREATE events for Chrome menu popup detection
                _winEventHookCreate = SetWinEventHook(
                    EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);
                
                // Best effort: enable fallback if any core hook succeeds (don't require ALL)
                bool anyCoreHook = _winEventHookInvoked != IntPtr.Zero ||
                                  _winEventHookSelection != IntPtr.Zero ||
                                  _winEventHookMenuStart != IntPtr.Zero ||
                                  _winEventHookMenuEnd != IntPtr.Zero;
                
                _winEventHooksInstalled = anyCoreHook;
                
                // Log which hooks succeeded for debugging
                var hookStatus = $"Invoked={_winEventHookInvoked != IntPtr.Zero}, " +
                               $"Selection={_winEventHookSelection != IntPtr.Zero}, " +
                               $"MenuStart={_winEventHookMenuStart != IntPtr.Zero}, " +
                               $"MenuEnd={_winEventHookMenuEnd != IntPtr.Zero}, " +
                               $"Focus={_winEventHookFocus != IntPtr.Zero}, " +
                               $"SelAdd={_winEventHookSelectionAdd != IntPtr.Zero}, " +
                               $"Show={_winEventHookShow != IntPtr.Zero}, " +
                               $"Create={_winEventHookCreate != IntPtr.Zero}";
                _logger?.LogEvent($"[MSAA] Hook status: {hookStatus}", "ClipboardWatcher");
                
                // Step 2: Start STA worker for MSAA event processing
                if (_winEventHooksInstalled)
                {
                    StartMsaaSta();
                }
                
                if (_winEventHooksInstalled)
                {
                    _logger?.LogEvent("WinEvent hooks for MSAA paste detection started", "ClipboardWatcher");
                }
                else
                {
                    _logger?.LogEvent("Failed to install one or more WinEvent hooks", "ClipboardWatcher", LogLevel.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting WinEvent hooks: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stops WinEvent hooks.
        /// </summary>
        private void StopWinEventHooks()
        {
            if (!_winEventHooksInstalled) return;
            
            try
            {
                if (_winEventHookInvoked != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookInvoked);
                    _winEventHookInvoked = IntPtr.Zero;
                }
                
                if (_winEventHookSelection != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookSelection);
                    _winEventHookSelection = IntPtr.Zero;
                }
                
                if (_winEventHookMenuStart != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookMenuStart);
                    _winEventHookMenuStart = IntPtr.Zero;
                }
                
                if (_winEventHookMenuEnd != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookMenuEnd);
                    _winEventHookMenuEnd = IntPtr.Zero;
                }
                
                if (_winEventHookFocus != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookFocus);
                    _winEventHookFocus = IntPtr.Zero;
                }
                
                if (_winEventHookSelectionAdd != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookSelectionAdd);
                    _winEventHookSelectionAdd = IntPtr.Zero;
                }
                
                if (_winEventHookShow != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookShow);
                    _winEventHookShow = IntPtr.Zero;
                }
                
                if (_winEventHookCreate != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookCreate);
                    _winEventHookCreate = IntPtr.Zero;
                }
                
                // Step 2: Stop STA worker
                StopMsaaSta();
                
                _winEventHooksInstalled = false;
                _logger?.LogEvent("WinEvent hooks stopped", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping WinEvent hooks: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Deaccents a string by removing diacritic marks (accents) for fuzzy matching.
        /// Normalizes "Einfügen" to "Einfugen", "Ctrl-V" to "ctrl-v", etc.
        /// </summary>
        private static string Deaccent(string s)
        {
            var sb = new StringBuilder();
            foreach (var c in s.Normalize(NormalizationForm.FormD))
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
        
        /// <summary>
        /// Enhanced helper to check if element matches paste patterns using regex.
        /// Improvement 3: Diacritic-insensitive and case-insensitive fuzzy matching.
        /// </summary>
        private bool MatchesPastePattern(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            var t = Deaccent(text).ToLowerInvariant();
            return _pasteNameRegexes.Any(rx => rx.IsMatch(t)) ||
                   _pasteIdRegexes.Any(rx => rx.IsMatch(t)) ||
                   _pasteAccelRegexes.Any(rx => rx.IsMatch(t));
        }
        
        /// <summary>
        /// Safe property accessors that try cached properties first, then fall back to current.
        /// This avoids ElementNotAvailableException for transient controls like menu items.
        /// </summary>
        private static string SafeName(AutomationElement e)
        {
            try { return e.Cached.Name ?? ""; } catch { }
            try { return e.Current.Name ?? ""; } catch { }
            return "";
        }
        
        private static string SafeAutomationId(AutomationElement e)
        {
            try { return e.Cached.AutomationId ?? ""; } catch { }
            try { return e.Current.AutomationId ?? ""; } catch { }
            return "";
        }
        
        private static string SafeAcceleratorKey(AutomationElement e)
        {
            try { return e.Cached.AcceleratorKey ?? ""; } catch { }
            try { return e.Current.AcceleratorKey ?? ""; } catch { }
            return "";
        }
        
        private static string SafeAccessKey(AutomationElement e)
        {
            try { return e.Cached.AccessKey ?? ""; } catch { }
            try { return e.Current.AccessKey ?? ""; } catch { }
            return "";
        }
        
        private static string SafeHelpText(AutomationElement e)
        {
            try { return e.Cached.HelpText ?? ""; } catch { }
            try { return e.Current.HelpText ?? ""; } catch { }
            return "";
        }
        
        private static string SafeControlType(AutomationElement e)
        {
            try { return e.Cached.ControlType?.ProgrammaticName ?? "Unknown"; } catch { }
            try { return e.Current.ControlType?.ProgrammaticName ?? "Unknown"; } catch { }
            return "Unknown";
        }
        
        /// <summary>
        /// Step 3 helper: Checks if actionable element recognizes its own label or descendant text.
        /// Looks at LabeledBy relationships and performs bounded descendant scan (depth <= 3).
        /// Only looks INSIDE the actionable element, not siblings/containers.
        /// </summary>
        private bool MatchesOwnLabelOrDescendantText(AutomationElement e)
        {
            try
            {
                // 1) LabeledBy (common in toolbars/ribbons)
                try
                {
                    var label = e.Current.LabeledBy;
                    if (label != null)
                    {
                        var ln = label.Current.Name ?? "";
                        if (MatchesPastePattern(ln)) return true;
                    }
                } catch { }

                // 2) Small bounded descendant scan (depth <= 3) INSIDE this actionable element
                try
                {
                    var walker = TreeWalker.ControlViewWalker;
                    var q = new Queue<(AutomationElement el, int depth)>();
                    q.Enqueue((e, 0));
                    while (q.Count > 0)
                    {
                        var (cur, d) = q.Dequeue();
                        if (d > 3) break;

                        // Skip the root itself for the name check; we've already tested it
                        if (!Automation.Compare(cur, e))
                        {
                            string name = SafeName(cur);
                            string autoId = SafeAutomationId(cur);
                            if (MatchesPastePattern(name) || MatchesPastePattern(autoId))
                                return true;
                        }

                        var child = walker.GetFirstChild(cur);
                        while (child != null)
                        {
                            q.Enqueue((child, d + 1));
                            child = walker.GetNextSibling(child);
                        }
                    }
                } catch { }
            }
            catch { }

            return false;
        }
        
        /// <summary>
        /// Scans adjacent siblings for paste-related labels when the actionable element itself doesn't contain the text.
        /// Many menu frameworks render the glyph as actionable and the text as an adjacent sibling.
        /// </summary>
        /// <param name="e">AutomationElement to check siblings around</param>
        /// <param name="siblingScan">Number of siblings to scan in each direction</param>
        /// <returns>True if nearby siblings contain paste-related text</returns>
        private bool MatchesNearbyLabel(AutomationElement e, int siblingScan = 6)
        {
            try
            {
                var walker = TreeWalker.ControlViewWalker;
                var parent = walker.GetParent(e);
                if (parent == null) return false;

                // walk siblings before 'e'
                var before = e;
                for (int i = 0; i < siblingScan; i++)
                {
                    before = walker.GetPreviousSibling(before);
                    if (before == null) break;
                    if (MatchesPastePattern(SafeName(before)) || MatchesPastePattern(SafeAutomationId(before)))
                        return true;
                    // Also check legacy strings for siblings
                    if (TryGetLegacyStrings(before, out var lname, out var lks, out var lda))
                        if (MatchesPastePattern(lname) || MatchesPastePattern(lks) || MatchesPastePattern(lda))
                            return true;
                }

                // walk siblings after 'e'
                var after = e;
                for (int i = 0; i < siblingScan; i++)
                {
                    after = walker.GetNextSibling(after);
                    if (after == null) break;
                    if (MatchesPastePattern(SafeName(after)) || MatchesPastePattern(SafeAutomationId(after)))
                        return true;
                    // Also check legacy strings for siblings
                    if (TryGetLegacyStrings(after, out var lname, out var lks, out var lda))
                        if (MatchesPastePattern(lname) || MatchesPastePattern(lks) || MatchesPastePattern(lda))
                            return true;
                }
            } catch {}
            return false;
        }
        
        /// <summary>
        /// Checks if an automation element looks like a paste control by examining its properties.
        /// Enhanced with LegacyIAccessiblePattern fallback for LibreOffice IA2 bridge compatibility.
        /// Uses safe property accessors to avoid ElementNotAvailableException.
        /// </summary>
        private bool ElementLooksLikePaste(AutomationElement el)
        {
            try
            {
                var name  = SafeName(el);
                var id    = SafeAutomationId(el);
                var accel = SafeAcceleratorKey(el);
                var help  = SafeHelpText(el);
                var access = SafeAccessKey(el);

                if (MatchesPastePattern(name) || MatchesPastePattern(id) ||
                    MatchesPastePattern(accel) || MatchesPastePattern(help) ||
                    MatchesPastePattern(access))
                    return true;

                // Fallback to LegacyIAccessiblePattern for apps like LibreOffice
                if (TryGetLegacyStrings(el, out var lname, out var lks, out var lda))
                    if (MatchesPastePattern(lname) || MatchesPastePattern(lks) || MatchesPastePattern(lda))
                        return true;

                // Enhanced check: scan nearby siblings for paste-related labels
                if (MatchesNearbyLabel(el))
                    return true;

                return false;
            }
            catch { return false; }
        }
        
        /// <summary>
        /// Gets element properties safely for logging using cached properties.
        /// </summary>
        private string GetElementInfo(AutomationElement element)
        {
            try
            {
                if (element == null) return "<null>";
                
                var name = SafeName(element);
                var id = SafeAutomationId(element);
                var type = SafeControlType(element);
                string framework;
                try { framework = element.Cached.FrameworkId ?? ""; } catch {
                    try { framework = element.Current.FrameworkId ?? ""; } catch { framework = ""; }
                }
                
                return $"Name='{name}', ID='{id}', Type={type}, Framework={framework}";
            }
            catch (Exception ex)
            {
                return $"<error: {ex.Message}>";
            }
        }
        
        /// <summary>
        /// Handles UI Automation paste invoke events (enhanced version).
        /// Uses cached properties to avoid ElementNotAvailableException.
        /// Re-gated to prevent Chrome spam while preserving menu functionality.
        /// </summary>
        private void OnUiaPasteInvoked(object sender, AutomationEventArgs e)
        {
            try
            {
                // Hard gate: only react if a menu is open OR this follows a recent user click
                var gateNow = _menuOpen || IsRecentUserClick();
                if (!gateNow) return;

                var now = DateTime.UtcNow;
                if (now - _lastUiaInvokeTs < _uiaDebounce) return;
                _lastUiaInvokeTs = now;

                if (sender is not AutomationElement element) return;
                
                // Check if element is actionable instead of strict ControlType gating
                if (!IsActionable(element)) return;
                
                var ct = element.Current.ControlType;

                var name  = SafeName(element).ToLowerInvariant();
                var id    = SafeAutomationId(element).ToLowerInvariant();
                var accel = SafeAcceleratorKey(element).ToLowerInvariant();
                var help  = SafeHelpText(element).ToLowerInvariant();
                var access= SafeAccessKey(element).ToLowerInvariant();

                bool isPaste = MatchesPastePattern(name) || MatchesPastePattern(id)
                               || MatchesPastePattern(accel) || MatchesPastePattern(help)
                               || MatchesPastePattern(access);

                // Fallback to Legacy strings if UIA properties are empty
                if (!isPaste && TryGetLegacyStrings(element, out var lname, out var lks, out var lda))
                {
                    isPaste = MatchesPastePattern(lname) || MatchesPastePattern(lks) || MatchesPastePattern(lda);
                }

                if (!isPaste)
                    isPaste = MatchesOwnLabelOrDescendantText(element); // Step 3 helper

                // Check if this invoke matches an armed paste element
                bool isArmedMatch = _armedPasteElement != null && 
                                   _armedPasteElement.Equals(element) &&
                                   (DateTime.UtcNow - _armedAt) <= _armedWindow;

                // If not classified as paste and not armed, try hit-test fallback at last click location
                if (!isPaste && !isArmedMatch)
                {
                    // Check if we have a recent click location to test
                    if (IsRecentUserClick())
                    {
                        _logger?.LogEvent($"[UIA-Invoke] Fallback: hit-test at last click location ({_lastLButtonUpPt.x},{_lastLButtonUpPt.y})", "ClipboardWatcher");
                        
                        // Queue hit-test at last click point as fallback
                        if (_hitWorkerRunning && _hitQueue != null)
                        {
                            try
                            {
                                _hitQueue.Add((_lastLButtonUpPt, DateTime.UtcNow));
                            }
                            catch (InvalidOperationException) { /* Queue closed */ }
                        }
                    }
                }
                
                _logger?.LogEvent($"[UIA-Invoke] ct={ct?.ProgrammaticName}, isPaste={isPaste}, isArmed={isArmedMatch}, elem={GetElementInfo(element)}", "ClipboardWatcher");

                if (isPaste || isArmedMatch)
                {
                    if (isArmedMatch) _armedPasteElement = null; // consume the armed state
                    HandlePasteDetected("UIA Invoke", element, ct?.ProgrammaticName ?? "Unknown", name, id, accel);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in UIA paste invoke handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles UI Automation selection events for menu items.
        /// Uses cached properties to avoid ElementNotAvailableException.
        /// Now implements arm-then-invoke strategy to prevent firing on mere hover.
        /// </summary>
        private void OnUiaPasteSelection(object sender, AutomationEventArgs e)
        {
            try
            {
                // Hard gate: only react if a menu is open OR this follows a recent user click
                var gateNow = _menuOpen || IsRecentUserClick();
                if (!gateNow) return;

                var now = DateTime.UtcNow;
                if (now - _lastUiaSelectionTs < _uiaDebounce) return;
                _lastUiaSelectionTs = now;

                if (sender is not AutomationElement element) return;

                // Check if element is actionable instead of strict ControlType gating
                if (!IsActionable(element)) return;
                
                var ct = element.Current.ControlType;

                var name  = SafeName(element).ToLowerInvariant();
                var id    = SafeAutomationId(element).ToLowerInvariant();
                var accel = SafeAcceleratorKey(element).ToLowerInvariant();
                var help  = SafeHelpText(element).ToLowerInvariant();

                bool isPaste = MatchesPastePattern(name) || MatchesPastePattern(id)
                               || MatchesPastePattern(accel) || MatchesPastePattern(help);

                // Fallback to Legacy strings if UIA properties are empty
                if (!isPaste && TryGetLegacyStrings(element, out var lname, out var lks, out var lda))
                {
                    isPaste = MatchesPastePattern(lname) || MatchesPastePattern(lks) || MatchesPastePattern(lda);
                }

                if (!isPaste)
                {
                    // NEW: check label/descendants inside THIS actionable element (see Step 3 helper below)
                    isPaste = MatchesOwnLabelOrDescendantText(element);
                }

                // If not classified as paste, try hit-test fallback at last click location
                if (!isPaste)
                {
                    // Check if we have a recent click location to test
                    if (IsRecentUserClick())
                    {
                        _logger?.LogEvent($"[UIA-Selection] Fallback: hit-test at last click location ({_lastLButtonUpPt.x},{_lastLButtonUpPt.y})", "ClipboardWatcher");
                        
                        // Queue hit-test at last click point as fallback
                        if (_hitWorkerRunning && _hitQueue != null)
                        {
                            try
                            {
                                _hitQueue.Add((_lastLButtonUpPt, DateTime.UtcNow));
                            }
                            catch (InvalidOperationException) { /* Queue closed */ }
                        }
                    }
                }
                
                _logger?.LogEvent($"[UIA-Selection] ct={ct?.ProgrammaticName}, isPaste={isPaste}, elem={GetElementInfo(element)}", "ClipboardWatcher");

                // ARM-THEN-INVOKE strategy: only arm on selection, don't fire yet (prevents hover spam)
                if (isPaste)
                {
                    _armedPasteElement = element;
                    _armedAt = DateTime.UtcNow;
                    _logger?.LogEvent($"[UIA-Selection] Armed paste candidate: {GetElementInfo(element)}", "ClipboardWatcher");
                    // Do not call HandlePasteDetected here - wait for actual invoke or click
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in UIA paste selection handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Structure changed event handler for detecting when menu items are populated.
        /// Chrome/WinUI menus often fire MenuOpened before children are populated.
        /// </summary>
        private void OnStructureChanged(object sender, StructureChangedEventArgs e)
        {
            try
            {
                // if a menu is open, rescan quickly (items may have just been realized)
                if (_menuOpen && sender is AutomationElement element)
                {
                    ScheduleMenuRescan(element);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in structure changed handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles menu opened events to trigger deferred menu scanning.
        /// Improvement 2: Defer menu scan by a tick since items aren't there yet.
        /// </summary>
        private void OnMenuOpened(object sender, AutomationEventArgs e)
        {
            try
            {
                _menuOpen = true;
                _armedPasteElement = null;
                ScheduleMenuRescan(sender as AutomationElement); // instead of scanning immediately
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in menu opened handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Schedules a deferred menu rescan to allow virtualized menus time to populate.
        /// Enhanced with retry logic for Chrome's delayed menu population.
        /// </summary>
        private void ScheduleMenuRescan(AutomationElement? menu)
        {
            if (menu == null) return;

            _menuScanTimer?.Stop();
            _menuScanTimer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(100), // Increased from 50ms to 100ms
                System.Windows.Threading.DispatcherPriority.Background,
                (s, a) => { 
                    _menuScanTimer?.Stop(); 
                    AttachTempMenuHandlers(menu);
                    
                    // Schedule a second scan for Chrome's delayed population
                    var retryTimer = new System.Windows.Threading.DispatcherTimer(
                        TimeSpan.FromMilliseconds(200),
                        System.Windows.Threading.DispatcherPriority.Background,
                        (s2, a2) => {
                            ((System.Windows.Threading.DispatcherTimer)s2).Stop();
                            _logger?.LogEvent("[Chrome Retry] Performing second menu scan for delayed population", "ClipboardWatcher");
                            AttachTempMenuHandlers(menu); // Second attempt
                        },
                        _uiaEvtDispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher);
                },
                _uiaEvtDispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher);
        }
        
        /// <summary>
        /// Attaches temporary menu handlers using stable FindAll approach.
        /// Improvement 2: Use Condition + FindAll for more stable menu scanning.
        /// </summary>
        private void AttachTempMenuHandlers(AutomationElement menu)
        {
            try
            {
                // clear previous subs (in case of rescan)
                foreach (var (el, h1, h2) in _tempMenuSubs)
                {
                    try { Automation.RemoveAutomationEventHandler(InvokePattern.InvokedEvent, el, h1); } catch {}
                    try { Automation.RemoveAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, el, h2); } catch {}
                }
                _tempMenuSubs.Clear();

                // use a Condition + FindAll: more stable than manual BFS
                // Enhanced: Subscribe to ALL actionable items, not just those that look like paste
                // Added more control types for Chrome compatibility
                var isActionable = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Custom),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text), // Chrome labels
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink)); // Chrome links

                var cr = new CacheRequest();
                cr.Add(AutomationElement.NameProperty);
                cr.Add(AutomationElement.AutomationIdProperty);
                cr.Add(AutomationElement.ControlTypeProperty);
                cr.Add(AutomationElement.AcceleratorKeyProperty);
                cr.Add(AutomationElement.AccessKeyProperty);
                cr.Add(AutomationElement.HelpTextProperty);
                cr.TreeScope = TreeScope.Subtree;

                using (cr.Activate())
                {
                    var items = menu.FindAll(TreeScope.Subtree, isActionable);
                    for (int i = 0; i < items.Count && i < 500; i++) // cap to be safe
                    {
                        var el = items[i];
                        // Subscribe to ALL actionable items - let the enhanced handler decide at event time
                        if (IsActionable(el))
                        {
                            var hInvoke = new AutomationEventHandler(OnUiaPasteInvoked);
                            var hSel    = new AutomationEventHandler(OnUiaPasteSelection);
                            
                            // Only add handlers for patterns that the element actually supports
                            try
                            {
                                if (el.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                                    Automation.AddAutomationEventHandler(InvokePattern.InvokedEvent, el, TreeScope.Element, hInvoke);
                            } catch {}
                            
                            try
                            {
                                if (el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
                                    Automation.AddAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, el, TreeScope.Element, hSel);
                            } catch {}
                            
                            _tempMenuSubs.Add((el, hInvoke, hSel));
                        }
                    }
                }

                _logger?.LogEvent($"[UIA-MenuScan] temporary handlers: {_tempMenuSubs.Count}, menu={GetElementInfo(menu)}", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error attaching temp menu handlers: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles menu closed events.
        /// Improvement 2 & 3: Stop timer and clean up temporary menu subscriptions.
        /// </summary>
        private void OnMenuClosed(object sender, AutomationEventArgs e)
        {
            try
            {
                // If there's an armed paste element when menu closes, fire the paste event
                if (_armedPasteElement != null && 
                    (DateTime.UtcNow - _armedAt) <= _armedWindow)
                {
                    try
                    {
                        var element = _armedPasteElement;
                        var ct = element.Current.ControlType;
                        var name = SafeName(element);
                        var id = SafeAutomationId(element);
                        var accel = SafeAcceleratorKey(element);
                        
                        _logger?.LogEvent($"[UIA-MenuClose] Consuming armed paste element: {GetElementInfo(element)}", "ClipboardWatcher");
                        HandlePasteDetected("UIA Menu Close", element, ct?.ProgrammaticName ?? "Unknown", name, id, accel);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error handling armed paste on menu close: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                    }
                }
                
                _menuOpen = false;
                _armedPasteElement = null;
                
                // Stop the menu scan timer
                _menuScanTimer?.Stop();
                _menuScanTimer = null;

                // Unsubscribe temporary handlers
                foreach (var (el, h1, h2) in _tempMenuSubs)
                {
                    try
                    {
                        Automation.RemoveAutomationEventHandler(InvokePattern.InvokedEvent, el, h1);
                        Automation.RemoveAutomationEventHandler(SelectionItemPattern.ElementSelectedEvent, el, h2);
                    }
                    catch { }
                }
                _tempMenuSubs.Clear();

                _logger?.LogEvent("[UIA-MenuClose] temporary handlers removed", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in menu closed handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Handles automation focus changed events.
        /// </summary>
        private void OnAutomationFocusChanged(object sender, AutomationFocusChangedEventArgs e)
        {
            try
            {
                if (!_menuOpen) return;                 // PATCH: only care while a menu is open
                if (sender is AutomationElement element)
                {
                    var ct = element.Current.ControlType;
                    bool actionable = (ct == ControlType.MenuItem || ct == ControlType.Button);
                    if (!actionable) return;

                    string name = element.Current.Name?.ToLowerInvariant() ?? "";
                    string accel = element.Current.AcceleratorKey?.ToLowerInvariant() ?? "";
                    
                    // Use Legacy fallback if UIA properties are empty
                    if ((string.IsNullOrEmpty(name) && string.IsNullOrEmpty(accel)) &&
                        TryGetLegacyStrings(element, out var lname, out var lks, out var lda))
                    {
                        name = lname?.ToLowerInvariant() ?? name;
                        accel = lks?.ToLowerInvariant() ?? accel;
                    }
                    
                    if (MatchesPastePattern(name) || MatchesPastePattern(accel))
                    {
                        _armedPasteElement = element;   // PATCH: arm it
                        _armedAt = DateTime.UtcNow;
                        _logger?.LogEvent($"[UIA-Focus] Armed Paste candidate: {GetElementInfo(element)}", "ClipboardWatcher");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in focus changed handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// WinEvent callback for MSAA paste detection fallback.
        /// Step 1: Handle menu open/close first (no gating)
        /// Step 2: Queue events to STA worker for processing
        /// </summary>
        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                if (hwnd == IntPtr.Zero) return;

                // Step 1: HANDLE MENU OPEN/CLOSE FIRST (no gating)
                if (eventType == EVENT_SYSTEM_MENUPOPUPSTART)
                {
                    _menuOpen = true;
                    _armedPasteElement = null;
                    _logger?.LogEvent("[MSAA] MENUPOPUPSTART -> _menuOpen=true", "ClipboardWatcher");
                    return;
                }
                if (eventType == EVENT_SYSTEM_MENUPOPUPEND)
                {
                    _menuOpen = false;
                    _armedPasteElement = null;
                    _logger?.LogEvent("[MSAA] MENUPOPUPEND -> _menuOpen=false", "ClipboardWatcher");
                    return;
                }
                
                // Chrome menu popup detection via OBJECT_SHOW/CREATE
                if (eventType == EVENT_OBJECT_SHOW || eventType == EVENT_OBJECT_CREATE)
                {
                    // Quick peek: is this a popup menu? If yes, arm _menuOpen.
                    if (TryGetMsaaInfo(hwnd, idObject, idChild, out var nm, out var role, out var ks, out var da))
                    {
                        if (role == ROLE_SYSTEM_MENUPOPUP)
                        {
                            _menuOpen = true;
                            _armedPasteElement = null;
                            _logger?.LogEvent($"[MSAA] {(eventType == EVENT_OBJECT_SHOW ? "OBJECT_SHOW" : "OBJECT_CREATE")} -> detected MENUPOPUP, _menuOpen=true", "ClipboardWatcher");
                            
                            // Optional: Try to attach UIA temp handlers even if UIA_MenuOpened never fires
                            try
                            {
                                var el = AutomationElement.FromHandle(hwnd);
                                if (el != null)
                                    _uiaEvtDispatcher?.BeginInvoke(new Action(() => AttachTempMenuHandlers(el)));
                            }
                            catch { /* ignored */ }
                            
                            return;
                        }
                    }
                }

                // existing gating can remain, but AFTER we handled menu open/close
                if (!IsRecentUserClick() && !_menuOpen)
                    return;

                // Step 2: Queue event to STA worker instead of processing directly
                _msaaQ?.Add((eventType, hwnd, idObject, idChild, dwmsEventTime));
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in WinEvent callback: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Gets MSAA accessible information for an object using AccessibleObjectFromEvent.
        /// This implements the real MSAA accessibility fallback for paste detection.
        /// Properly handles COM objects and child elements.
        /// </summary>
        private bool TryGetMsaaInfo(IntPtr hwnd, int idObject, int idChild,
            out string name, out int role, out string shortcut, out string defaultAction)
        {
            name = shortcut = defaultAction = string.Empty;
            role = 0;

            IAccessible acc = null;
            IAccessible childAcc = null;
            try
            {
                object childVar;
                if (AccessibleObjectFromEvent(hwnd, idObject, idChild, out acc, out childVar) < 0 || acc == null)
                    return false;

                object target = CHILDID_SELF;
                if (childVar is int i)
                {
                    target = i;
                }
                else if (childVar is IAccessible cacc)
                {
                    childAcc = cacc;
                    acc = childAcc;
                    target = CHILDID_SELF;
                }

                try { name = acc.get_accName(target) ?? string.Empty; } catch { }
                try
                {
                    var r = acc.get_accRole(target);
                    if (r is int ri) role = ri; else if (r is uint ru) role = unchecked((int)ru);
                }
                catch { }
                try { shortcut = acc.get_accKeyboardShortcut(target) ?? string.Empty; } catch { }
                try { defaultAction = acc.get_accDefaultAction(target) ?? string.Empty; } catch { }

                return !string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(shortcut) || !string.IsNullOrEmpty(defaultAction);
            }
            finally
            {
                try { if (childAcc != null) Marshal.FinalReleaseComObject(childAcc); } catch { }
                try { if (acc != null) Marshal.FinalReleaseComObject(acc); } catch { }
            }
        }
        
        /// <summary>
        /// Common handler for detected paste operations from any detection method.
        /// Includes cross-method debounce to prevent double alerts when multiple detection methods trigger.
        /// </summary>
        private void HandlePasteDetected(string detectionMethod, AutomationElement? element, string controlType, 
            string controlName, string controlId, string accelerator)
        {
            // Cross-method debounce to avoid double alerts when multiple detection methods fire
            var now = DateTime.UtcNow;
            if (now - _lastPasteIntent < _pasteIntentDebounce) return;
            _lastPasteIntent = now;
            
            try
            {
                _logger?.LogEvent($"[{detectionMethod}] Paste detected: Type={controlType}, Name='{controlName}', ID='{controlId}'", "ClipboardWatcher");
                
                // Show alert as requested
                ShowAlert($"Paste button is pressed (via {detectionMethod})");
                
                // Trigger event for potential Phase 2 processing
                PasteDetected?.Invoke(this, new PasteDetectedEventArgs
                {
                    Timestamp = DateTime.Now,
                    ControlType = controlType,
                    ControlName = controlName,
                    ControlId = controlId,
                    Accelerator = accelerator
                });
                
                // AFTER showing paste alert, run context analysis
                try
                {
                    // D — capture and announce foreground context
                    var snapshot = CaptureContextSnapshot();
                    // N — compute normalization from context snapshot
                    var normalization = ComputeNormalization(snapshot);
                    // H/E1 — coordinated decision with destination evidence + filename fallback
                    _ = Task.Run(() => RunHEAsync(snapshot, normalization));
                }
                catch (Exception ctxEx)
                {
                    _logger?.LogEvent($"[D] Error after {detectionMethod} paste alert: {ctxEx.Message}", "ClipboardWatcher", LogLevel.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling paste detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Shows an alert message box.
        /// </summary>
        /// <param name="message">Message to display</param>
        private void ShowAlert(string message)
        {
            try
            {
                // Use Application.Current.Dispatcher if available, otherwise show directly
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        System.Windows.MessageBox.Show(message, "ClipboardWatcher Alert", MessageBoxButton.OK, MessageBoxImage.Information);
                    }));
                }
                else
                {
                    // Fallback to WinForms MessageBox
                    Task.Run(() => System.Windows.Forms.MessageBox.Show(message, "ClipboardWatcher Alert", 
                        MessageBoxButtons.OK, MessageBoxIcon.Information));
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing alert: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Synchronous version to get exe path from PID (used by ContextSnapshot).
        /// </summary>
        private string GetProcessPathSync(uint processId)
        {
            IntPtr processHandle = IntPtr.Zero;
            try
            {
                processHandle = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, processId);
                if (processHandle == IntPtr.Zero) return string.Empty;

                var pathBuffer = new StringBuilder(1024);
                uint result = GetModuleFileNameEx(processHandle, IntPtr.Zero, pathBuffer, pathBuffer.Capacity);
                return result > 0 ? pathBuffer.ToString() : string.Empty;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[D] GetProcessPathSync error for PID {processId}: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                return string.Empty;
            }
            finally
            {
                if (processHandle != IntPtr.Zero) CloseHandle(processHandle);
            }
        }
        
        /// <summary>
        /// Capture foreground window context (D): hwnd, pid, exe, title, class, timestamp.
        /// Also logs and shows an alert for immediate visual verification.
        /// </summary>
        private ContextSnapshot CaptureContextSnapshot()
        {
            try
            {
                var hwnd = GetForegroundWindow();
                var ts = DateTime.Now;

                if (hwnd == IntPtr.Zero)
                {
                    var emptySnap = new ContextSnapshot
                    {
                        Hwnd = IntPtr.Zero,
                        Pid = 0,
                        ExePath = "",
                        ProcessName = "",
                        WindowTitle = "",
                        WindowClass = "",
                        Timestamp = ts
                    };

                    _logger?.LogEvent("[D] No foreground window (HWND=0).", "ClipboardWatcher", LogLevel.Warning);
                    ShowAlert("[D] No foreground window detected.");
                    return emptySnap;
                }

                // PID
                GetWindowThreadProcessId(hwnd, out uint pid);

                // Title
                var titleSb = new StringBuilder(1024);
                _ = GetWindowText(hwnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString();

                // Class
                var classSb = new StringBuilder(256);
                _ = GetClassName(hwnd, classSb, classSb.Capacity);
                string wclass = classSb.ToString();

                // Exe path + process name
                string exePath = GetProcessPathSync(pid);
                string procName = string.IsNullOrEmpty(exePath)
                    ? (pid == 0 ? "" : $"pid:{pid}")
                    : Path.GetFileName(exePath);

                var snap = new ContextSnapshot
                {
                    Hwnd = hwnd,
                    Pid = pid,
                    ExePath = exePath,
                    ProcessName = procName,
                    WindowTitle = title,
                    WindowClass = wclass,
                    Timestamp = ts
                };

                // Log + Alert
                _logger?.LogEvent(
                    $"[D] Foreground snapshot: PID={pid}, exe='{procName}', path='{exePath}', title='{title}', class='{wclass}', at={ts:HH:mm:ss.fff}",
                    "ClipboardWatcher");

                ShowAlert(
                    $"[D] Foreground Context\n" +
                    $"PID={pid}\n" +
                    $"exe={procName}\n" +
                    $"title={title}\n" +
                    $"class={wclass}");

                return snap;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[D] CaptureContextSnapshot error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ShowAlert($"[D] Error capturing context: {ex.Message}");
                return new ContextSnapshot
                {
                    Hwnd = IntPtr.Zero,
                    Pid = 0,
                    ExePath = "",
                    ProcessName = "",
                    WindowTitle = "",
                    WindowClass = "",
                    Timestamp = DateTime.Now
                };
            }
        }
        
        // -------------- Normalization lookups (wired to your sources) --------------

        /// <summary>
        /// Use the single source of truth from ProgramScanner
        /// </summary>
        private static bool IsKnownBrowserExe(string exeName)
        {
            // exeName should be lowercased already, but BrowserExeNames is case-insensitive anyway.
            return TaktisLiteDLP.ProgramScanner.BrowserExeNames.Contains(exeName);
        }

        /// <summary>
        /// COM-supported apps (based on your future resolvers list, no COM calls yet)
        /// </summary>
        private static readonly HashSet<string> _comSupportedExeNames = new(StringComparer.OrdinalIgnoreCase)
        {
            // Office
            "winword.exe",       // WordPathResolver
            "excel.exe",         // ExcelPathResolver
            "powerpnt.exe",      // PowerPointPathResolver
            "msaccess.exe",      // AccessPathResolver
            "onenote.exe",       // OneNotePathResolver (best-effort)

            // Adobe / PDF
            "acrobat.exe",       // AcrobatPathResolver (full Acrobat only; NOT Reader)
            // (Reader is usually acrord32.exe; not listed in your COM list)

            // LibreOffice (single launcher + module exes if you decide to target them later)
            "soffice.bin",       // LibreOfficePathResolver (umbrella launcher)
            "swriter.exe",
            "scalc.exe",
            "simpress.exe",

            // Development
            "devenv.exe",        // VisualStudioPathResolver

            // Adobe Creative
            "photoshop.exe"      // PhotoshopPathResolver
        };

        /// <summary>
        /// Localized "unsaved/untitled" tokens (expand later)
        /// </summary>
        private static readonly string[] _unsavedTokens = {
            "untitled","noname","new","document","book","presentation",
            "无标题","無題","新建"
        };

        /// <summary>
        /// Very basic filename-from-title parser: "<name.ext> - App" or "App - <name.ext>"
        /// </summary>
        private string? TryExtractFilenameFromTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            var parts = title.Split(new[] { " - ", " — ", " – " }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var p in parts)
            {
                var token = p.Trim().Trim('"');
                if (token.Contains('.') &&
                    !token.Contains(Path.DirectorySeparatorChar) &&
                    !token.Contains(Path.AltDirectorySeparatorChar) &&
                    token.Length <= 255)
                {
                    return token;
                }
            }
            return null;
        }

        /// <summary>
        /// Checks if filename looks unsaved/untitled
        /// </summary>
        private bool LooksUnsaved(string? filenameOrTitleToken)
        {
            if (string.IsNullOrWhiteSpace(filenameOrTitleToken)) return true; // conservative
            var s = filenameOrTitleToken.Trim().ToLowerInvariant();

            if (_unsavedTokens.Any(t => s.StartsWith(t))) return true;
            if (!s.Contains('.')) return true;

            return false;
        }
        
        /// <summary>
        /// Compute Normalization (N) from the D snapshot:
        /// IsBrowser, IsKnownComApp, TitleFilename (parsed from title), IsTitleUnsaved.
        /// Logs and shows an alert for visual verification.
        /// </summary>
        private NormalizationResult ComputeNormalization(ContextSnapshot d)
        {
            try
            {
                var exePath = d.ExePath ?? string.Empty;
                var exeName = Path.GetFileName(exePath).ToLowerInvariant();

                bool isBrowser = IsKnownBrowserExe(exeName);
                bool isKnownComApp = _comSupportedExeNames.Contains(exeName);

                string? titleFilename = TryExtractFilenameFromTitle(d.WindowTitle ?? string.Empty);
                bool isTitleUnsaved = LooksUnsaved(titleFilename ?? d.WindowTitle);

                // Log + Alert
                _logger?.LogEvent(
                    $"[N] Browser={isBrowser}, KnownCOM={isKnownComApp}, TitleFilename='{titleFilename ?? ""}', Unsaved={isTitleUnsaved}",
                    "ClipboardWatcher");

                ShowAlert(
                    $"[N] Normalization\n" +
                    $"Browser={isBrowser}\n" +
                    $"KnownCOM={isKnownComApp}\n" +
                    $"TitleFilename={titleFilename}\n" +
                    $"Unsaved={isTitleUnsaved}");

                return new NormalizationResult
                {
                    IsBrowser = isBrowser,
                    IsKnownComApp = isKnownComApp,
                    TitleFilename = titleFilename,
                    IsTitleUnsaved = isTitleUnsaved
                };
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[N] ComputeNormalization error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ShowAlert($"[N] Error: {ex.Message}");
                return new NormalizationResult
                {
                    IsBrowser = false,
                    IsKnownComApp = false,
                    TitleFilename = null,
                    IsTitleUnsaved = true // conservative when unknown
                };
            }
        }
        
        // -------------- F/G Implementation: Filename extraction and protection decision --------------
        
        /// <summary>
        /// Event handlers for GitLikeBackupManager events (invalidate protected index)
        /// </summary>
        private void OnProtectedListChanged(object? sender, TaktisLiteDLP.FileProtectionEventArgs e)
        {
            lock (_protectedIndexLock) _protectedFilenameIndex = null;
            _logger?.LogEvent("[FG] Protected index invalidated: FileProtectionChanged.", "ClipboardWatcher");
        }
        
        private void OnBackupCommitCreated(object? sender, TaktisLiteDLP.BackupCommitEventArgs e)
        {
            lock (_protectedIndexLock) _protectedFilenameIndex = null;
            _logger?.LogEvent("[FG] Protected index invalidated: CommitCreated.", "ClipboardWatcher");
        }
        
        /// <summary>
        /// Build the protected filename index from GitLikeBackupManager
        /// Also stores raw data for debugging display
        /// </summary>
        private HashSet<string> GetProtectedFilenameIndex()
        {
            try
            {
                if (_backupManager == null)
                {
                    _logger?.LogEvent("[FG] No GitLikeBackupManager; protected index empty.", "ClipboardWatcher", LogLevel.Warning);
                    return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                
                var rawProtectedFiles = _backupManager.GetProtectedFiles().ToList();
                var names = rawProtectedFiles
                    .Select(p => Path.GetFileName(p))         // keep only filename
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .Select(n => n.Trim());
                
                var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
                _logger?.LogEvent($"[FG] Rebuilt protected filename index, count={set.Count}.", "ClipboardWatcher");
                
                // Store for debugging display
                _lastRawProtectedFiles = rawProtectedFiles;
                _lastProcessedFilenames = set.ToList();
                
                return set;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[FG] Error building protected index: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                _lastRawProtectedFiles = new List<string> { $"ERROR: {ex.Message}" };
                _lastProcessedFilenames = new List<string>();
                return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
        }
        
        /// <summary>
        /// Helper to access protected filename index with caching
        /// </summary>
        private HashSet<string> ProtectedFilenameIndex
        {
            get
            {
                lock (_protectedIndexLock)
                {
                    _protectedFilenameIndex ??= GetProtectedFilenameIndex();
                    return _protectedFilenameIndex;
                }
            }
        }
        
        /// <summary>
        /// F — Extract filename from N (NormalizationResult)
        /// Reuses the existing title parser; prefers N.TitleFilename
        /// </summary>
        private string? ExtractFilenameFromNormalization(NormalizationResult n)
        {
            // Only use what N found. If null ⇒ we failed already.
            if (string.IsNullOrWhiteSpace(n?.TitleFilename))
                return null;
            
            return n.TitleFilename.Trim();
        }
        
        /// <summary>
        /// Normalize filename for matching (basic cleanup)
        /// </summary>
        private static string? NormalizeFilenameForMatch(string? filename)
        {
            if (string.IsNullOrWhiteSpace(filename)) return null;
            return filename.Trim().ToLowerInvariant();
        }
        
        /// <summary>
        /// Decision types for F/G processing
        /// </summary>
        private enum FGDecision { AllowProtected, FlagNotProtected, FlagNoFilename }
        
        // ---------------- H/E1: Coordinator + Destination Evidence ----------------

        private enum EvidenceType
        {
            Unknown = 0,
            BrowserFlag = 1,
            PathProtected = 2,
            PathUnprotected = 3
        }

        private sealed class DecisionEvidence
        {
            public EvidenceType Type { get; init; } = EvidenceType.Unknown;
            public string Reason { get; init; } = "No destination evidence";

            // For alert/debug:
            public string Branch { get; init; } = "NONE";    // "E1", "E2", "E3", or "NONE"
            public string? ResolvedPath { get; init; }        // E2/E3 path (if any)
            public string? ProcessName { get; init; }         // e.g., "winword.exe"
            public string? SourceLabel { get; init; }         // e.g., "Word COM", "UIA Value"

            // NEW: when UIA only yields a filename, feed this to FG
            public string? FallbackFilename { get; init; }
        }

        // Final decision surface (what H outputs)
        private enum FinalDecision
        {
            Allow = 0,
            Flag = 1
        }

        /// <summary>
        /// Helper to check if a path is under the protected vault root.
        /// Used by E2 COM adapter path validation.
        /// </summary>
        /// <param name="anyPath">Path to check</param>
        /// <returns>True if the path is under the protected vault root</returns>
        private bool IsUnderProtectedRoot(string anyPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(anyPath)) return false;
                if (string.IsNullOrWhiteSpace(_vaultPath)) return false;

                var p = Path.GetFullPath(anyPath).TrimEnd('\\');
                var root = Path.GetFullPath(_vaultPath).TrimEnd('\\');

                return p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(p, root, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Async wrapper for BuildDestinationEvidence with cancellation token support.
        /// Used for parallel execution with timeout handling.
        /// </summary>
        /// <param name="n">Normalization result containing flags</param>
        /// <param name="d">Context snapshot containing process details</param>
        /// <param name="cancellationToken">Cancellation token for timeout handling</param>
        /// <returns>Evidence about paste destination</returns>
        private async Task<DecisionEvidence> BuildDestinationEvidenceAsync(NormalizationResult n, ContextSnapshot d, CancellationToken cancellationToken)
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return BuildDestinationEvidence(n, d);
            }, cancellationToken);
        }

        /// <summary>
        /// Async wrapper for FG decision evaluation with cancellation token support.
        /// Used for parallel execution with timeout handling.
        /// </summary>
        /// <param name="d">Context snapshot</param>
        /// <param name="n">Normalization result</param>
        /// <param name="cancellationToken">Cancellation token for timeout handling</param>
        /// <returns>FG decision tuple</returns>
        private async Task<(FGDecision fgDecision, string fgReason, string fgDebugInfo)> BuildFGDecisionAsync(ContextSnapshot d, NormalizationResult n, CancellationToken cancellationToken)
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return EvaluateFGDecision(d, n, null); // Initial FG without DE fallback
            }, cancellationToken);
        }

        /// <summary>
        /// Creates timeout fallback evidence when DE task times out.
        /// </summary>
        /// <param name="d">Context snapshot for basic process info</param>
        /// <param name="reason">Timeout reason</param>
        /// <returns>Fallback evidence marked as Unknown</returns>
        private DecisionEvidence CreateTimeoutEvidence(ContextSnapshot d, string reason)
        {
            return new DecisionEvidence
            {
                Type = EvidenceType.Unknown,
                Reason = reason,
                Branch = "TIMEOUT",
                ProcessName = d?.ProcessName
            };
        }

        /// <summary>
        /// Creates timeout fallback FG decision when FG task times out.
        /// </summary>
        /// <param name="reason">Timeout reason</param>
        /// <returns>Fallback FG decision tuple</returns>
        private (FGDecision decision, string reason, string debugInfo) CreateTimeoutFGDecision(string reason)
        {
            return (FGDecision.FlagNoFilename, reason, "Timeout - no filename analysis completed");
        }

        /// <summary>
        /// E1/E2/E3: Build destination evidence from normalization result and context snapshot.
        /// E1 implements browser detection fast path.
        /// E2 implements COM adapter path discovery for known COM apps.
        /// E3 implements UIA generic path/filename scraping.
        /// </summary>
        /// <param name="n">Normalization result containing flags</param>
        /// <param name="d">Context snapshot containing process details</param>
        /// <returns>Evidence about paste destination</returns>
        private DecisionEvidence BuildDestinationEvidence(NormalizationResult n, ContextSnapshot d)
        {
            try
            {
                // E1: Browser fast path
                if (n != null && n.IsBrowser)
                {
                    return new DecisionEvidence
                    {
                        Type = EvidenceType.BrowserFlag,
                        Reason = "Destination process is a web browser",
                        Branch = "E1",
                        ProcessName = d?.ProcessName
                    };
                }

                // E2: COM path discovery for known COM apps
                if (n != null && n.IsKnownComApp && !string.IsNullOrWhiteSpace(d?.ExePath))
                {
                    var processPathLower = d.ExePath.ToLowerInvariant();
                    var procName = System.IO.Path.GetFileName(processPathLower);

                    if (ComAdapterRegistry.TryResolveWithTimeoutSTA(d.Pid, processPathLower, 120,
                            out var fullPath, out var src))
                    {
                        bool isFsPath = System.IO.Path.IsPathRooted(fullPath) && fullPath.Contains(':');
                        if (isFsPath)
                        {
                            bool protectedRoot = IsUnderProtectedRoot(fullPath);
                            return new DecisionEvidence
                            {
                                Type = protectedRoot ? EvidenceType.PathProtected : EvidenceType.PathUnprotected,
                                Reason = protectedRoot
                                    ? $"COM ({src}) resolved protected path"
                                    : $"COM ({src}) resolved UNPROTECTED path",
                                Branch = "E2",
                                ResolvedPath = fullPath,
                                ProcessName = procName,
                                SourceLabel = src
                            };
                        }

                        return new DecisionEvidence
                        {
                            Type = EvidenceType.Unknown,
                            Reason = $"COM ({src}) returned non-filesystem path",
                            Branch = "E2",
                            ResolvedPath = fullPath,
                            ProcessName = procName,
                            SourceLabel = src
                        };
                    }

                    return new DecisionEvidence
                    {
                        Type = EvidenceType.Unknown,
                        Reason = "COM adapter: no active document path (timeout/unsaved)",
                        Branch = "E2",
                        ProcessName = procName
                    };
                }

                // -------- E3: UIA generic path/filename scrape --------
                // Always try UIA (works for simple editors / Notepad++ / some IDEs / viewers).
                if (d != null && d.Hwnd != IntPtr.Zero)
                {
                    if (UiaPathScraper.TryScrapeWithTimeout(d.Hwnd, 120, out var uiaPath, out var uiaFilename, out var uiaSrc))
                    {
                        var procName = d.ProcessName;
                        if (!string.IsNullOrWhiteSpace(uiaPath))
                        {
                            // treat like E2
                            bool protectedRoot = IsUnderProtectedRoot(uiaPath);
                            return new DecisionEvidence
                            {
                                Type = protectedRoot ? EvidenceType.PathProtected : EvidenceType.PathUnprotected,
                                Reason = protectedRoot
                                    ? $"UIA ({uiaSrc}) resolved protected path"
                                    : $"UIA ({uiaSrc}) resolved UNPROTECTED path",
                                Branch = "E3",
                                ResolvedPath = uiaPath,
                                ProcessName = procName,
                                SourceLabel = uiaSrc
                            };
                        }

                        if (!string.IsNullOrWhiteSpace(uiaFilename))
                        {
                            // publish filename for FG fallback
                            return new DecisionEvidence
                            {
                                Type = EvidenceType.Unknown,
                                Reason = $"UIA ({uiaSrc}) found filename only",
                                Branch = "E3",
                                ProcessName = procName,
                                SourceLabel = uiaSrc,
                                FallbackFilename = uiaFilename
                            };
                        }
                    }
                }

                // -------- Default: nothing conclusive --------
                return new DecisionEvidence
                {
                    Type = EvidenceType.Unknown,
                    Reason = "No decisive destination evidence",
                    Branch = "NONE",
                    ProcessName = d?.ProcessName
                };
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[DE] Error building destination evidence: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                return new DecisionEvidence
                {
                    Type = EvidenceType.Unknown,
                    Reason = "Error while building destination evidence",
                    Branch = "NONE",
                    ProcessName = d?.ProcessName
                };
            }
        }

        /// <summary>
        /// H: Coordinate final decision based on evidence precedence and filename fallback.
        /// Precedence: BrowserFlag -> PathProtected/PathUnprotected -> FG decision
        /// </summary>
        /// <param name="evidence">Destination evidence</param>
        /// <param name="fgDecision">Fallback filename-based decision</param>
        /// <returns>Final coordinated decision</returns>
        private FinalDecision CoordinateFinalDecision(DecisionEvidence evidence, FGDecision fgDecision)
        {
            // Higher precedence evidence types override filename decision
            switch (evidence.Type)
            {
                case EvidenceType.BrowserFlag:
                    _logger?.LogEvent($"H: Browser evidence overrides filename decision. Reason: {evidence.Reason}", "ClipboardWatcher");
                    return FinalDecision.Flag; // Always flag pastes to browsers
                    
                case EvidenceType.PathProtected:
                    _logger?.LogEvent($"H: Path evidence shows protected location. Reason: {evidence.Reason}", "ClipboardWatcher");
                    return FinalDecision.Allow; // Allow pastes to protected paths
                    
                case EvidenceType.PathUnprotected:
                    _logger?.LogEvent($"H: Path evidence shows unprotected location. Reason: {evidence.Reason}", "ClipboardWatcher");
                    return FinalDecision.Flag; // Flag pastes to unprotected paths
                    
                case EvidenceType.Unknown:
                default:
                    // Fall back to filename-based decision
                    _logger?.LogEvent($"H: Using filename fallback decision. Evidence reason: {evidence.Reason}", "ClipboardWatcher");
                    return fgDecision switch
                    {
                        FGDecision.AllowProtected => FinalDecision.Allow,
                        FGDecision.FlagNotProtected or FGDecision.FlagNoFilename => FinalDecision.Flag,
                        _ => FinalDecision.Flag // default safe
                    };
            }
        }
        
        /// <summary>
        /// FG evaluation helper - pure decision logic without side effects.
        /// Returns decision, reason, and debug info for reuse.
        /// </summary>
        private (FGDecision decision, string reason, string debugInfo) EvaluateFGDecision(
            ContextSnapshot d,
            NormalizationResult n,
            string? fallbackFilenameFromDE = null)
        {
            // Prefer E3 fallback filename when present; otherwise use N.TitleFilename
            string? filename = !string.IsNullOrWhiteSpace(fallbackFilenameFromDE)
                ? fallbackFilenameFromDE
                : ExtractFilenameFromNormalization(n);
            var (decision, reason) = DecideProtectionByFilename(filename, n);
            
            // Get debug information about the protected lists (same as RunFGAsync)
            var rawFiles = string.Join(", ", _lastRawProtectedFiles.Take(10)); // Show first 10
            var processedFiles = string.Join(", ", _lastProcessedFilenames.Take(10)); // Show first 10
            var rawCount = _lastRawProtectedFiles.Count;
            var processedCount = _lastProcessedFilenames.Count;
            
            var debugInfo =
                $"Filename='{filename ?? "<none>"}' " +
                $"GitLikeBackup Raw Files ({rawCount}): {(rawCount > 0 ? rawFiles : "<empty>")}" +
                $"{(rawCount > 10 ? "..." : "")} " +
                $"G Processed Filenames ({processedCount}): {(processedCount > 0 ? processedFiles : "<empty>")}" +
                $"{(processedCount > 10 ? "..." : "")}";
            
            return (decision, reason, debugInfo);
        }
        
        /// <summary>
        /// G — "first-match wins" filename decision against protected file index
        /// </summary>
        private (FGDecision decision, string reason) DecideProtectionByFilename(string? filename, NormalizationResult n)
        {
            if (string.IsNullOrWhiteSpace(filename))
                return (FGDecision.FlagNoFilename, "No filename available");
            
            if (n?.IsTitleUnsaved == true)
                return (FGDecision.FlagNotProtected, "Unsaved/untitled");
            
            var normalized = NormalizeFilenameForMatch(filename);
            if (string.IsNullOrEmpty(normalized))
                return (FGDecision.FlagNoFilename, "Empty filename after normalization");
            
            var index = ProtectedFilenameIndex;
            if (index.Contains(normalized))
                return (FGDecision.AllowProtected, "Matched protected filename");
            
            return (FGDecision.FlagNotProtected, "No match in protected index");
        }
        
        
        /// <summary>
        /// Step 2: Start STA worker for MSAA event processing
        /// </summary>
        private void StartMsaaSta()
        {
            if (_msaaSta != null || _msaaQ != null) return;
            
            try
            {
                _msaaQ = new BlockingCollection<(uint evt, IntPtr hwnd, int idObj, int idChild, uint t)>();
                _msaaSta = new Thread(MsaaStaWorkerProc)
                {
                    IsBackground = true,
                    Name = "MSAA-STA-Worker"
                };
                _msaaSta.SetApartmentState(ApartmentState.STA);
                _msaaSta.Start();
                
                _logger?.LogEvent("[MSAA] STA worker started", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[MSAA] Error starting STA worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Step 2: Stop STA worker for MSAA event processing
        /// </summary>
        private void StopMsaaSta()
        {
            if (_msaaQ == null || _msaaSta == null) return;
            
            try
            {
                // Signal completion
                _msaaQ.CompleteAdding();
                
                // Wait for worker to finish
                if (_msaaSta.IsAlive)
                {
                    bool joined = _msaaSta.Join(2000);
                    if (!joined)
                    {
                        _logger?.LogEvent("[MSAA] STA worker did not exit gracefully", "ClipboardWatcher", LogLevel.Warning);
                    }
                }
                
                // Cleanup
                _msaaQ.Dispose();
                _msaaQ = null;
                _msaaSta = null;
                
                _logger?.LogEvent("[MSAA] STA worker stopped", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[MSAA] Error stopping STA worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Step 2: STA worker thread procedure for MSAA event processing
        /// This runs AccessibleObjectFromEvent on STA thread for proper COM
        /// </summary>
        private void MsaaStaWorkerProc()
        {
            try
            {
                while (_msaaQ != null && !_msaaQ.IsCompleted)
                {
                    try
                    {
                        if (_msaaQ.TryTake(out var item, 100))
                        {
                            ProcessMsaaEventOnSta(item.evt, item.hwnd, item.idObj, item.idChild, item.t);
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Collection is completed
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"[MSAA] Error processing event: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[MSAA] Fatal error in STA worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
            finally
            {
                _logger?.LogEvent("[MSAA] STA worker thread exiting", "ClipboardWatcher");
            }
        }
        
        /// <summary>
        /// Step 2: Process MSAA event on STA thread with proper COM initialization
        /// This is where the original MSAA logic from WinEventProc goes
        /// Improvement 6: Gate by menu open OR recent click to reduce noise
        /// </summary>
        private void ProcessMsaaEventOnSta(uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwmsEventTime)
        {
            try
            {
                // Be permissive while a menu is open; otherwise require recent click
                if (!_menuOpen && !IsRecentUserClick()) return;
                
                var now = DateTime.UtcNow;
                
                if (!TryGetMsaaInfo(hwnd, idObject, idChild, out var name, out var role, out var shortcut, out var defAct))
                    return;

                if (role == ROLE_SYSTEM_SEPARATOR) return;

                // Expand actionable role detection to include buttons and split buttons
                bool looksActionable = (role == ROLE_SYSTEM_MENUITEM ||
                                       role == ROLE_SYSTEM_PUSHBUTTON ||
                                       role == ROLE_SYSTEM_SPLITBUTTON ||
                                       role == 0); // unknown/other
                bool isPaste = looksActionable &&
                               (MatchesPastePattern(name) ||
                                MatchesPastePattern(shortcut) ||
                                MatchesPastePattern(defAct));

                _logger?.LogEvent($"[MSAA-STA] evt=0x{eventType:X}, role={role}, name='{name}', shortcut='{shortcut}', defaultAction='{defAct}', paste={isPaste}",
                                  "ClipboardWatcher");

                // Arm paste candidates on SELECTION events (bridges cases where only selection fires)
                if ((eventType == EVENT_OBJECT_SELECTION || eventType == EVENT_OBJECT_SELECTIONADD) &&
                    role == ROLE_SYSTEM_MENUITEM && isPaste)
                {
                    // Arm for Enter/Space or mouse up action shortly after selection highlight
                    _menuOpen = true;
                    _logger?.LogEvent("[MSAA-STA] Armed paste candidate from SELECTION", "ClipboardWatcher");
                    // Do not fire yet (avoid firing just for highlighting). Let INVOKED/another SELECTION arrive,
                    // or let your click/hit-test trip. This increases odds in Chrome menus.
                }

                if (isPaste)
                {
                    // Don't throttle after you positively identify paste - move this AFTER confirmation
                    if (now - _lastMsaaFire < _msaaDebounce) return;
                    
                    _lastMsaaFire = now;
                    HandlePasteDetected("MSAA STA Worker", null, $"Event_0x{eventType:X}",
                        (name ?? "").ToLowerInvariant(), "", (shortcut ?? "").ToLowerInvariant());
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[MSAA-STA] Error processing event: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// H/E* Orchestrator — RunHEAsync (combined destination evidence + filename decision)
        /// Runs DE and FG in parallel with overall timeout budget (300ms).
        /// Missing results are treated as UNKNOWN.
        /// </summary>
        private async Task RunHEAsync(ContextSnapshot d, NormalizationResult n)
        {
            const int overallTimeoutMs = 300; // 250-400ms range, choosing 300ms
            
            try
            {
                using var cts = new CancellationTokenSource(overallTimeoutMs);
                
                // Run DE and FG in parallel
                var deTask = Task.Run(() => BuildDestinationEvidenceAsync(n, d, cts.Token), cts.Token);
                var fgTask = Task.Run(() => BuildFGDecisionAsync(d, n, cts.Token), cts.Token);
                
                // Wait for both tasks or timeout
                DecisionEvidence evidence;
                (FGDecision fgDecision, string fgReason, string fgDebugInfo) fgResult;
                
                try
                {
                    await Task.WhenAll(deTask, fgTask);
                    evidence = deTask.Result;
                    fgResult = fgTask.Result;
                    
                    _logger?.LogEvent($"[H] Parallel execution completed within {overallTimeoutMs}ms", "ClipboardWatcher");
                }
                catch (OperationCanceledException)
                {
                    // Timeout occurred - handle partial results
                    _logger?.LogEvent($"[H] Timeout after {overallTimeoutMs}ms - using fallback results", "ClipboardWatcher", LogLevel.Warning);
                    
                    evidence = deTask.IsCompletedSuccessfully ? deTask.Result : CreateTimeoutEvidence(d, "DE timeout");
                    fgResult = fgTask.IsCompletedSuccessfully ? fgTask.Result : CreateTimeoutFGDecision("FG timeout");
                }
                
                // If FG didn't provide a fallback filename but DE did, update FG with DE's fallback
                if (!fgResult.fgReason.Contains("fallback") &&
                    !string.IsNullOrWhiteSpace(evidence.FallbackFilename))
                {
                    fgResult = EvaluateFGDecision(d, n, evidence.FallbackFilename);
                }
                
                // H: Coordinate final decision
                var finalDecision = CoordinateFinalDecision(evidence, fgResult.fgDecision);
                
                var finalResultText = finalDecision switch
                {
                    FinalDecision.Allow => "ALLOW",
                    FinalDecision.Flag  => "FLAG",
                    _ => "FLAG"
                };
                
                // Include timing and parallel execution info
                var timingBit = cts.IsCancellationRequested ? " (TIMEOUT)" : " (PARALLEL)";
                
                // Include which branch produced evidence and any resolved path + process info.
                var pathBit = string.IsNullOrWhiteSpace(evidence.ResolvedPath)
                    ? ""
                    : $"\nResolvedPath: {evidence.ResolvedPath} (Source={evidence.SourceLabel}, Proc={evidence.ProcessName})";

                var fnBit = string.IsNullOrWhiteSpace(evidence.FallbackFilename)
                    ? ""
                    : $"\nFallbackFilename(E3): {evidence.FallbackFilename}";

                var msg =
                    $"[H/{evidence.Branch}{timingBit}] {fgResult.fgDebugInfo}\n" +
                    $"Evidence: {evidence.Type} - {evidence.Reason}{pathBit}{fnBit}\n" +
                    $"FG Fallback: {fgResult.fgReason}\n" +
                    $"Final Decision: {finalResultText}";
                
                _logger?.LogEvent(msg.Replace('\n', ' '), "ClipboardWatcher");
                ShowAlert(msg);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[H/E*] Error running parallel H/E: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ShowAlert($"[H/E*] Parallel Error: {ex.Message}");
            }
        }
        #endregion

        #region Private Methods - Core Logic
        /// <summary>
        /// Windows message processor - handles clipboard update notifications.
        /// This is called whenever the clipboard content changes.
        /// </summary>
        /// <param name="hwnd">Window handle</param>
        /// <param name="msg">Message type</param>
        /// <param name="wParam">Message parameter</param>
        /// <param name="lParam">Message parameter</param>
        /// <param name="handled">Whether message was handled</param>
        /// <returns>Result of message processing</returns>
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE && _isMonitoring)
            {
                // Handle clipboard change asynchronously to avoid blocking the UI thread
                Task.Run(async () => await HandleClipboardChangeAsync());
                handled = true;
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// Handles clipboard change events by analyzing the source process and context.
        /// Determines if the clipboard operation should be allowed or blocked.
        /// </summary>
        private async Task HandleClipboardChangeAsync()
        {
            try
            {
                // Get the window that owns the clipboard (the process that copied data)
                IntPtr clipboardOwner = GetClipboardOwner();
                if (clipboardOwner == IntPtr.Zero)
                    return;

                // Get the process ID and details of the clipboard owner
                uint processId;
                GetWindowThreadProcessId(clipboardOwner, out processId);

                string processPath = await GetProcessPathAsync(processId);
                if (string.IsNullOrEmpty(processPath))
                    return;

                    // Skip our own process and development environments
                    if (processId == GetCurrentProcessId() || IsSelfOrParentProcess(processPath))
                        return;
                    
                    // Check if the process is working with files in the vault
                    bool isVaultRelated = await IsProcessAccessingVaultAsync(processId, processPath);
                    
                    if (isVaultRelated)
                {
                    _logger?.LogEvent($"Clipboard activity detected from vault-related process: {processPath}", "ClipboardWatcher");
                    
                    // Check if this is an authorized process or if we need to prompt
                    if (!IsAuthorizedProcess(processPath))
                    {
                        var clipboardContent = await GetClipboardContentSummaryAsync();
                        var accessedFile = await GetAccessedVaultFileAsync(processPath, processId);
                        var operationType = await DetermineOperationTypeAsync();
                        
                        // Trigger violation event for UI handling
                        ClipboardViolationDetected?.Invoke(this, new ClipboardViolationEventArgs
                        {
                            SourceProcess = processPath,
                            ProcessId = processId,
                            ContentSummary = clipboardContent,
                            Timestamp = DateTime.Now,
                            VaultPath = _vaultPath,
                            AccessedFilePath = accessedFile,
                            OperationType = operationType
                        });

                        _logger?.LogEvent($"CLIPBOARD VIOLATION: Process {processPath} attempted to copy data from vault file: {accessedFile ?? "Unknown"}", "ClipboardWatcher", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling clipboard change: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }

        /// <summary>
        /// Gets the executable path of a process by its ID.
        /// </summary>
        /// <param name="processId">Process ID to query</param>
        /// <returns>Full path to the process executable, or null if not found</returns>
        private async Task<string> GetProcessPathAsync(uint processId)
        {
            IntPtr processHandle = IntPtr.Zero;
            try
            {
                // Open process handle with query permissions
                processHandle = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, processId);
                if (processHandle == IntPtr.Zero)
                    return null;

                // Get the executable file name
                var pathBuffer = new StringBuilder(1024);
                uint result = GetModuleFileNameEx(processHandle, IntPtr.Zero, pathBuffer, pathBuffer.Capacity);
                
                return result > 0 ? pathBuffer.ToString() : null;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting process path for PID {processId}: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                return null;
            }
            finally
            {
                if (processHandle != IntPtr.Zero)
                    CloseHandle(processHandle);
            }
        }

        /// <summary>
        /// Determines if a process is currently accessing or has recently accessed vault files.
        /// This helps identify if clipboard operations are vault-related.
        /// </summary>
        /// <param name="processId">Process ID to check</param>
        /// <param name="processPath">Path to the process executable</param>
        /// <returns>True if the process is accessing vault files</returns>
        private async Task<bool> IsProcessAccessingVaultAsync(uint processId, string processPath)
        {
            try
            {
                // Phase 2: Heuristic detection - reactive approach with process monitoring
                // TODO Phase 3: Add real-time clipboard access interception with enhanced context validation
                // TODO Phase 4: Implement actual file handle enumeration and vault file correlation
                // Get the process instance
                using (var process = Process.GetProcessById(unchecked((int)processId)))
                {
                    // Check if the process has any open file handles in the vault directory
                    // This is a simplified check - in production, you might want more sophisticated detection
                    
                    // Check current working directory
                    try
                    {
                        string workingDir = process.StartInfo.WorkingDirectory;
                        if (!string.IsNullOrEmpty(workingDir) && workingDir.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    catch { /* Ignore access denied errors */ }

                    // Enhanced process detection - addresses Issue #1 by being more precise
                    // and Issue #4 by adding LibreOffice support
                    string processName = Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant();
                    
                    // Get configurable list of clipboard vault processes from settings
                    var vaultProcesses = _settingsManager.CurrentSettings.ClipboardVaultProcessesBlacklist;
                    
                    // Check if process is known to handle files
                    bool isKnownFileHandler = vaultProcesses.Any(p => processName.Contains(p));
                    
                    if (isKnownFileHandler)
                    {
                        // Additional verification - check if process has recently interacted with vault files
                        return await HasRecentVaultFileInteraction(process).ConfigureAwait(false);
                    }
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking vault access for process {processId}: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                return false; // Assume not vault-related if we can't determine
            }
        }

        /// <summary>
        /// Checks if a process is in the authorized list for vault operations.
        /// </summary>
        /// <param name="processPath">Full path to the process executable</param>
        /// <returns>True if the process is authorized</returns>
        private bool IsAuthorizedProcess(string processPath)
        {
            if (string.IsNullOrEmpty(processPath))
                return false;

            lock (_authorizedProcesses)
            {
                return _authorizedProcesses.Contains(processPath.ToLowerInvariant());
            }
        }

        /// <summary>
        /// Checks if a process is the current application or a parent/development process that should be excluded.
        /// This prevents the application from flagging itself or its development environment.
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <returns>True if it's a self or parent process that should be excluded</returns>
        private bool IsSelfOrParentProcess(string processPath)
        {
            try
            {
                if (string.IsNullOrEmpty(processPath))
                    return false;

                // Get the current application's executable path
                string currentAppPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (!string.IsNullOrEmpty(currentAppPath) && 
                    string.Equals(processPath, currentAppPath, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                // Check if it's a development environment that might be running this application
                string processName = Path.GetFileNameWithoutExtension(processPath).ToLowerInvariant();
                var developmentProcesses = new[] { "code", "devenv", "visual studio", "vstestconsole" };
                
                if (Array.Exists(developmentProcesses, p => processName.Contains(p)))
                {
                    // Additional check: see if this development process has our application as a child process
                    // This is a heuristic to avoid false exclusions
                    try
                    {
                        var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
                        var allProcesses = System.Diagnostics.Process.GetProcesses();
                        
                        // Check if any process with our name is running (indicating we're in development)
                        bool ourAppIsRunning = Array.Exists(allProcesses, 
                            p => p.ProcessName.Equals(currentProcess.ProcessName, StringComparison.OrdinalIgnoreCase));
                        
                        if (ourAppIsRunning)
                        {
                            _logger?.LogEvent($"Excluding development process from clipboard monitoring: {processPath}", "ClipboardWatcher");
                            return true;
                        }
                    }
                    catch { /* Ignore errors in parent process detection */ }
                }

                return false;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in clipboard self-exclusion check: {ex.Message}", "ClipboardWatcher");
                return false;
            }
        }

        /// <summary>
        /// Gets the current process ID.
        /// </summary>
        /// <returns>Current process ID</returns>
        private uint GetCurrentProcessId()
        {
            return (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        /// <summary>
        /// Checks if a process has recently interacted with files in the vault
        /// This helps reduce false positives by only flagging processes that have actually accessed vault content
        /// Addresses Issue #2 - False clipboard alerts on non-vault files
        /// </summary>
        /// <param name="process">Process to check</param>
        /// <returns>True if the process has recently accessed vault files</returns>
        private async Task<bool> HasRecentVaultFileInteraction(Process process)
        {
            try
            {
                // Issue #2: More strict checking - only trigger if we can definitively prove vault interaction
                bool hasVaultInteraction = false;
                
                // Check if the process's main window title contains vault path or vault file names
                string mainWindowTitle = process.MainWindowTitle;
                if (!string.IsNullOrEmpty(mainWindowTitle))
                {
                    // Check if window title contains vault path
                    if (mainWindowTitle.Contains(Path.GetFileName(_vaultPath), StringComparison.OrdinalIgnoreCase))
                    {
                        _logger?.LogEvent($"Vault interaction detected via window title vault path: {mainWindowTitle}", "ClipboardWatcher");
                        hasVaultInteraction = true;
                    }
                    
                    // Check if window title contains any vault file references
                    if (!hasVaultInteraction)
                    {
                        try
                        {
                            var vaultFiles = Directory.GetFiles(_vaultPath, "*", SearchOption.AllDirectories)
                                                     .Take(20) // Check more files for better detection
                                                     .Select(f => Path.GetFileNameWithoutExtension(f));
                            
                            foreach (var fileName in vaultFiles)
                            {
                                if (!string.IsNullOrEmpty(fileName) && 
                                    mainWindowTitle.Contains(fileName, StringComparison.OrdinalIgnoreCase))
                                {
                                    _logger?.LogEvent($"Vault interaction detected via window title file name: {fileName}", "ClipboardWatcher");
                                    hasVaultInteraction = true;
                                    break;
                                }
                            }
                        }
                        catch
                        {
                            // Ignore errors accessing vault directory
                        }
                    }
                }
                
                // Issue #2: Additional check - look at process working directory
                if (!hasVaultInteraction)
                {
                    try
                    {
                        string workingDir = process.StartInfo.WorkingDirectory;
                        if (!string.IsNullOrEmpty(workingDir) && 
                            workingDir.StartsWith(_vaultPath, StringComparison.OrdinalIgnoreCase))
                        {
                            _logger?.LogEvent($"Vault interaction detected via working directory: {workingDir}", "ClipboardWatcher");
                            hasVaultInteraction = true;
                        }
                    }
                    catch
                    {
                        // Ignore access denied errors
                    }
                }
                
                // Issue #2: Be more conservative - don't assume vault interaction for file handlers
                // unless we have evidence
                if (!hasVaultInteraction)
                {
                    _logger?.LogEvent($"No vault interaction detected for process {process.ProcessName} - skipping alert", "ClipboardWatcher");
                    return false; // Changed from true to false to prevent false positives
                }
                
                return hasVaultInteraction;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking vault file interaction for process {process.Id}: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                return false; // Changed from true to false to prevent false positives on error
            }
        }
        
        /// <summary>
        /// Gets the specific vault file being accessed by a process (if determinable).
        /// Issue #1: Show the actual file path instead of just process name.
        /// </summary>
        /// <param name="processPath">Path to the process executable</param>
        /// <param name="processId">Process ID</param>
        /// <returns>Path to the accessed file, or null if not determinable</returns>
        private async Task<string?> GetAccessedVaultFileAsync(string processPath, uint processId)
        {
            try
            {
                using (var process = Process.GetProcessById(unchecked((int)processId)))
                {
                    // Check if the window title contains a file name
                    string mainWindowTitle = process.MainWindowTitle;
                    if (!string.IsNullOrEmpty(mainWindowTitle))
                    {
                        // Look for vault files in the window title
                        try
                        {
                            var vaultFiles = Directory.GetFiles(_vaultPath, "*", SearchOption.AllDirectories);
                            foreach (var filePath in vaultFiles)
                            {
                                string fileName = Path.GetFileNameWithoutExtension(filePath);
                                if (!string.IsNullOrEmpty(fileName) && 
                                    mainWindowTitle.Contains(fileName, StringComparison.OrdinalIgnoreCase))
                                {
                                    return filePath;
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error checking vault files for {processPath}: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                        }
                    }
                    
                    // If we can't determine the specific file, return a generic vault reference
                    return _vaultPath;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting accessed file for process {processId}: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                return null;
            }
        }
        
        /// <summary>
        /// Determines the type of operation being performed based on clipboard content.
        /// Issue #4: Provide better naming than "Unknown Copy Operation".
        /// </summary>
        /// <returns>Description of the operation type</returns>
        private async Task<string> DetermineOperationTypeAsync()
        {
            try
            {
                return await Task.Run(() =>
                {
                    try
                    {
                        if (System.Windows.Forms.Clipboard.ContainsFileDropList())
                        {
                            var files = System.Windows.Forms.Clipboard.GetFileDropList();
                            return $"File Copy Operation ({files.Count} file(s))";
                        }
                        else if (System.Windows.Forms.Clipboard.ContainsText())
                        {
                            return "Text Copy Operation";
                        }
                        else if (System.Windows.Forms.Clipboard.ContainsImage())
                        {
                            return "Image Copy Operation";
                        }
                        else
                        {
                            return "Data Copy Operation";
                        }
                    }
                    catch
                    {
                        return "Copy Operation";
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error determining operation type: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                return "Copy Operation";
            }
        }
        
        /// <summary>
        /// Gets a summary of current clipboard content without exposing sensitive data.
        /// This is used for logging purposes only.
        /// </summary>
        /// <returns>Safe summary of clipboard content</returns>
        private async Task<string> GetClipboardContentSummaryAsync()
        {
            try
            {
                await Task.Delay(100); // Small delay to ensure clipboard is ready

                // Phase 2: Basic content analysis for logging purposes only - no deep inspection
                // TODO Phase 3: Add content fingerprinting and classification for better context understanding
                // TODO Phase 4: Implement semantic analysis of clipboard content to determine sensitivity level
                // Use STA thread for clipboard access to avoid threading issues
                return await Task.Run(() =>
                {
                    try
                    {
                        if (System.Windows.Forms.Clipboard.ContainsFileDropList())
                        {
                            var files = System.Windows.Forms.Clipboard.GetFileDropList();
                            return $"File list ({files.Count} files)";
                        }
                        else if (System.Windows.Forms.Clipboard.ContainsText())
                        {
                            string text = System.Windows.Forms.Clipboard.GetText();
                            if (text.Length > 100)
                                return $"Text content ({text.Length} characters)";
                            else
                                return "Text content (short)";
                        }
                        else if (System.Windows.Forms.Clipboard.ContainsImage())
                        {
                            return "Image content";
                        }
                        else
                        {
                            return "Unknown content type";
                        }
                    }
                    catch
                    {
                        return "Unable to determine content";
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error getting clipboard content summary: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                return "Unable to determine content";
            }
        }
        #endregion
        
        #region Private Methods - Keyboard Hook and Screenshot Prevention
        
        /// <summary>
        /// Installs the low-level keyboard hook for Print Screen key detection.
        /// </summary>
        private void InstallKeyboardHook()
        {
            if (_keyboardHookInstalled || _disposed)
                return;
                
            try
            {
                // Fix #1: Use IntPtr.Zero for hMod parameter (recommended for low-level hooks)
                // This avoids module handle issues with 64-bit apps, single-file publishing, etc.
                _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, IntPtr.Zero, 0);
                
                if (_keyboardHook == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"Failed to install keyboard hook for Print Screen prevention. Error: {error}", "ClipboardWatcher", LogLevel.Warning);
                }
                else
                {
                    _keyboardHookInstalled = true;
                    _logger?.LogEvent("Keyboard hook installed successfully for Print Screen prevention (using IntPtr.Zero)", "ClipboardWatcher");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error installing keyboard hook: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Uninstalls the keyboard hook.
        /// </summary>
        private void UninstallKeyboardHook()
        {
            if (!_keyboardHookInstalled || _keyboardHook == IntPtr.Zero)
                return;
                
            try
            {
                bool success = UnhookWindowsHookEx(_keyboardHook);
                if (success)
                {
                    _logger?.LogEvent("Keyboard hook uninstalled successfully", "ClipboardWatcher");
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"Failed to uninstall keyboard hook. Error: {error}", "ClipboardWatcher", LogLevel.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error uninstalling keyboard hook: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
            finally
            {
                _keyboardHook = IntPtr.Zero;
                _keyboardHookInstalled = false;
            }
        }
        
        /// <summary>
        /// Low-level keyboard hook callback procedure.
        /// Intercepts Print Screen key combinations and detects paste keyboard shortcuts.
        /// Phase 1-A: Detects keyboard paste shortcuts (Ctrl+V, Shift+Insert, etc.)
        /// </summary>
        /// <param name="nCode">Hook code</param>
        /// <param name="wParam">Message identifier</param>
        /// <param name="lParam">Pointer to keyboard input structure</param>
        /// <returns>Result of hook processing</returns>
        private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isMonitoring && !_disposed)
            {
                try
                {
                    int msgType = wParam.ToInt32();
                    var keyInfo = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    
                    // Update modifier state tracking for paste detection (Phase 1-A)
                    UpdateModifierState(msgType, (int)keyInfo.vkCode);
                    
                    // Process key down events
                    if (msgType == WM_KEYDOWN || msgType == WM_SYSKEYDOWN)
                    {
                        // Phase 1-A: Check for paste keyboard shortcuts
                        string pasteCombo = DetectPasteCombination((int)keyInfo.vkCode);
                        if (pasteCombo != null)
                        {
                            ShowPasteShortcutAlert(pasteCombo);
                        }
                        
                        // Focus+Enter paste detection
                        if (keyInfo.vkCode == VK_RETURN && _menuOpen && _armedPasteElement != null)
                        {
                            if (DateTime.UtcNow - _armedAt <= _armedWindow)
                            {
                                try
                                {
                                    string name = _armedPasteElement.Current.Name?.ToLowerInvariant() ?? "";
                                    string accel = _armedPasteElement.Current.AcceleratorKey?.ToLowerInvariant() ?? "";
                                    if (MatchesPastePattern(name) || MatchesPastePattern(accel))
                                    {
                                        HandlePasteDetected("UIA Focus+Enter",
                                            _armedPasteElement,
                                            _armedPasteElement.Current.ControlType?.ProgrammaticName ?? "Unknown",
                                            name,
                                            _armedPasteElement.Current.AutomationId ?? "",
                                            accel);
                                    }
                                }
                                catch { /* ignore transient element errors */ }
                                finally
                                {
                                    _armedPasteElement = null; // consume the arm
                                }
                            }
                        }
                        
                        // Check if Print Screen key was pressed
                        if (keyInfo.vkCode == VK_SNAPSHOT)
                        {
                            // Check if screenshots are temporarily authorized
                            if (UnauthorizedScreenShotDialog.IsTemporarilyAuthorized())
                            {
                                // Allow the screenshot as it's temporarily authorized
                                _logger?.LogEvent("Print screen allowed due to temporary authorization", "ClipboardWatcher");
                                return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
                            }
                            
                            // Determine the type of Print Screen operation
                            bool altPressed = (GetKeyState(VK_MENU) & 0x8000) != 0;
                            bool shiftPressed = (GetKeyState(VK_SHIFT) & 0x8000) != 0;
                            
                            string operationType;
                            if (altPressed)
                                operationType = "Alt+Print Screen (Active Window Capture)";
                            else if (shiftPressed)
                                operationType = "Shift+Print Screen (Custom Region Capture)";
                            else
                                operationType = "Print Screen (Full Screen Capture)";
                            
                            // Log the screenshot attempt
                            _logger?.LogEvent($"SCREENSHOT ATTEMPT DETECTED: {operationType}", "ClipboardWatcher", LogLevel.Warning);
                            
                            // Show authorization dialog on UI thread (async to avoid blocking hook)
                            Task.Run(() =>
                            {
                                try
                                {
                                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                                    {
                                        try
                                        {
                                            var result = UnauthorizedScreenShotDialog.ShowScreenshotDialog(
                                                operationType,
                                                "Keyboard Shortcut",
                                                System.Windows.Application.Current?.MainWindow);
                                            
                                            _logger?.LogEvent($"Print screen key - User decision: {result}", "ClipboardWatcher");
                                        }
                                        catch (Exception dialogEx)
                                        {
                                            _logger?.LogEvent($"Error showing screenshot dialog for print screen: {dialogEx.Message}", "ClipboardWatcher", LogLevel.Error);
                                        }
                                    }));
                                }
                                catch (Exception taskEx)
                                {
                                    _logger?.LogEvent($"Error scheduling screenshot dialog: {taskEx.Message}", "ClipboardWatcher", LogLevel.Error);
                                }
                            });
                            
                            // Fire screenshot attempt detected event
                            ScreenshotAttemptDetected?.Invoke(this, new ScreenshotAttemptEventArgs
                            {
                                AttemptType = operationType,
                                KeyPressed = "VK_SNAPSHOT",
                                AltPressed = altPressed,
                                ShiftPressed = shiftPressed,
                                Timestamp = DateTime.Now,
                                VaultPath = _vaultPath
                            });
                            
                            // Block the key by returning 1 (do not pass to next hook)
                            return (IntPtr)1;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error in keyboard hook callback: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
            }
            
            // Pass to next hook in chain
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
        
        #endregion
        
        #region Private Methods - Mouse Hook (Method 1)
        
        /// <summary>
        /// Installs the low-level mouse hook for paste button detection.
        /// Uses dedicated long-lived thread with message pump to prevent Windows from removing the hook.
        /// </summary>
        private void InstallMouseHook()
        {
            if (_mouseHookInstalled || _disposed)
                return;
                
            try
            {
                _mouseHookThread = new Thread(() =>
                {
                    _mouseHookThreadId = GetCurrentThreadId();
                    _mouseProc = MouseHookCallback; // keep delegate alive
                    _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);
                    _mouseHookInstalled = _mouseHook != IntPtr.Zero;
                    _mouseReady.Set();

                    if (!_mouseHookInstalled)
                    {
                        int error = Marshal.GetLastWin32Error();
                        _logger?.LogEvent($"Failed to install mouse hook. Error: {error}", "ClipboardWatcher", LogLevel.Warning);
                        return;
                    }

                    _logger?.LogEvent("Mouse hook installed on dedicated thread", "ClipboardWatcher");

                    // Message pump to keep hook alive
                    MSG msg;
                    while (GetMessage(out msg, IntPtr.Zero, 0, 0) != 0)
                    {
                        TranslateMessage(ref msg);
                        DispatchMessage(ref msg);
                    }
                })
                {
                    IsBackground = true,
                    Name = "Mouse-Hook-Thread"
                };
                _mouseHookThread.Start();
                _mouseReady.WaitOne();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error installing mouse hook: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Uninstalls the mouse hook and stops the dedicated thread.
        /// </summary>
        private void UninstallMouseHook()
        {
            if (!_mouseHookInstalled || _mouseHook == IntPtr.Zero)
                return;
                
            try
            {
                bool success = UnhookWindowsHookEx(_mouseHook);
                if (success)
                {
                    _logger?.LogEvent("Mouse hook uninstalled successfully", "ClipboardWatcher");
                }
                else
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"Failed to uninstall mouse hook. Error: {error}", "ClipboardWatcher", LogLevel.Warning);
                }
                
                // Stop the mouse hook thread
                if (_mouseHookThread?.IsAlive == true)
                {
                    // Post WM_QUIT to the message loop
                    PostThreadMessage(_mouseHookThreadId, WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
                    
                    bool joined = _mouseHookThread.Join(2000); // 2 second timeout
                    if (!joined)
                    {
                        _logger?.LogEvent("Mouse hook thread did not exit gracefully", "ClipboardWatcher", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error uninstalling mouse hook: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
            finally
            {
                _mouseHook = IntPtr.Zero;
                _mouseHookInstalled = false;
                _mouseHookThread = null;
            }
        }
        
        /// <summary>
        /// Low-level mouse hook callback procedure.
        /// Detects left-button clicks and correlates them with paste detection.
        /// Tracks both mouse down and up events to catch controls that respond on different edges.
        /// </summary>
        /// <param name="nCode">Hook code</param>
        /// <param name="wParam">Message identifier</param>
        /// <param name="lParam">Pointer to mouse input structure</param>
        /// <returns>Result of hook processing</returns>
        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isMonitoring && !_disposed)
            {
                try
                {
                    int msgType = wParam.ToInt32();
                    var mouseInfo = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    
                    if (msgType == WM_LBUTTONDOWN)
                    {
                        _lastLButtonDownAt = DateTime.UtcNow;
                        // REMOVE hit-test on mouse down to avoid doubling hit-tests
                    }
                    else if (msgType == WM_LBUTTONUP)
                    {
                        _lastLButtonUpAt = DateTime.UtcNow;
                        _lastLButtonUpPt = mouseInfo.pt;
                        
                        // Queue hit test on mouse up only (main detection)
                        if (_hitWorkerRunning && _hitQueue != null)
                        {
                            try
                            {
                                _hitQueue.Add((mouseInfo.pt, _lastLButtonUpAt));
                            }
                            catch (InvalidOperationException)
                            {
                                // Queue is closed, ignore
                            }
                        }
                    }
                    else if (msgType == WM_RBUTTONUP)
                    {
                        _lastRButtonUpAt = DateTime.UtcNow;
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error in mouse hook callback: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
            }
            
            // Pass to next hook in chain
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }
        
        /// <summary>
        /// Checks if a recent user click (left or right) occurred within the specified time window.
        /// Checks both mouse down and up events to catch different framework timing behaviors.
        /// Includes right-click tracking for right-click -> menu -> click Paste scenarios.
        /// Used to gate paste detection methods to only trigger on user clicks.
        /// </summary>
        /// <returns>True if a user click occurred within the time window</returns>
        private bool IsRecentUserClick()
        {
            var now = DateTime.UtcNow;
            return (now - _lastLButtonDownAt <= _leftClickWindow) ||
                   (now - _lastLButtonUpAt <= _leftClickWindow) ||
                   (now - _lastRButtonUpAt <= _leftClickWindow);
        }
        
        /// <summary>
        /// Starts the STA worker thread for UIA hit-testing.
        /// </summary>
        private void StartUiaHitTestWorker()
        {
            if (_hitWorkerRunning || _disposed)
                return;
                
            try
            {
                _hitQueue = new BlockingCollection<(POINT pt, DateTime at)>();
                _hitWorkerRunning = true;
                
                _uiaHitTestSta = new Thread(UiaHitWorkerProc)
                {
                    IsBackground = true,
                    Name = "UIA Hit-Test Worker"
                };
                _uiaHitTestSta.SetApartmentState(ApartmentState.STA); // Set STA before starting
                _uiaHitTestSta.Start();
                
                _logger?.LogEvent("UIA hit-test worker started", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting UIA hit-test worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                _hitWorkerRunning = false;
            }
        }
        
        /// <summary>
        /// Worker thread procedure for UIA hit-testing (runs on STA thread).
        /// </summary>
        private void UiaHitWorkerProc()
        {
            try
            {
                while (_hitWorkerRunning && !_disposed)
                {
                    try
                    {
                        if (_hitQueue.TryTake(out var request, 10)) // faster than 100ms
                        {
                            TryDetectPasteByHitTest(request.pt, request.at);
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Queue is closed, exit loop
                        break;
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogEvent($"Error in UIA hit-test worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Fatal error in UIA hit-test worker thread: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
            finally
            {
                _logger?.LogEvent("UIA hit-test worker thread exiting", "ClipboardWatcher");
            }
        }
        
        /// <summary>
        /// Stops the STA worker thread for UIA hit-testing.
        /// </summary>
        private void StopUiaHitTestWorker()
        {
            if (!_hitWorkerRunning)
                return;
                
            try
            {
                _hitWorkerRunning = false;
                
                // Signal the worker to stop
                _hitQueue?.CompleteAdding();
                
                // Wait for worker thread to exit (with timeout)
                if (_uiaHitTestSta?.IsAlive == true)
                {
                    bool joined = _uiaHitTestSta.Join(2000); // 2 second timeout
                    if (!joined)
                    {
                        _logger?.LogEvent("UIA hit-test worker thread did not exit gracefully", "ClipboardWatcher", LogLevel.Warning);
                    }
                }
                
                // Dispose resources
                _hitQueue?.Dispose();
                _hitQueue = null;
                _uiaHitTestSta = null;
                
                _logger?.LogEvent("UIA hit-test worker stopped", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping UIA hit-test worker: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Converts POINT to System.Windows.Point for UIA hit-testing.
        /// UIA coordinates are in physical screen pixels, so no DPI conversion is needed.
        /// </summary>
        /// <param name="p">Physical screen coordinates from mouse hook</param>
        /// <returns>Screen pixel coordinates for UIA hit-testing</returns>
        private System.Windows.Point ToUiaPoint(POINT p)
        {
            // UIA coordinates are in physical screen pixels.
            // Do NOT convert to DIPs here.
            return new System.Windows.Point(p.x, p.y);
        }
        
        /// <summary>
        /// Performs UIA hit-testing at the specified screen coordinates to detect paste controls.
        /// Runs on STA thread for proper UI Automation support.
        /// </summary>
        /// <param name="pt">Screen coordinates to test</param>
        /// <param name="clickTime">Timestamp of the click event</param>
        private void TryDetectPasteByHitTest(POINT pt, DateTime clickTime)
        {
            try
            {
                // Create cache request for performance
                var cacheRequest = new CacheRequest();
                cacheRequest.Add(AutomationElement.NameProperty);
                cacheRequest.Add(AutomationElement.AutomationIdProperty);
                cacheRequest.Add(AutomationElement.ControlTypeProperty);
                cacheRequest.Add(AutomationElement.AcceleratorKeyProperty);
                cacheRequest.Add(AutomationElement.AccessKeyProperty);
                cacheRequest.Add(AutomationElement.HelpTextProperty);
                cacheRequest.Add(AutomationElement.BoundingRectangleProperty); // For precise hit-testing
                cacheRequest.TreeScope = TreeScope.Element;
                
                cacheRequest.Push();
                try
                {
                    // Hit test at click coordinates
                    var uiaPoint = ToUiaPoint(pt);
                    AutomationElement element = AutomationElement.FromPoint(uiaPoint);
                    if (element == null) return;
                    
                    // Find paste control that contains the exact click point
                    var pasteElement = FindPasteAtPoint(element, uiaPoint);
                    if (pasteElement != null)
                    {
                        string name = pasteElement.Current.Name ?? "";
                        string id = pasteElement.Current.AutomationId ?? "";
                        string controlType = pasteElement.Current.ControlType?.ProgrammaticName ?? "Unknown";
                        string accel = pasteElement.Current.AcceleratorKey ?? "";
                        
                        _logger?.LogEvent($"[Method 1] Paste control via hit-test: Name='{name}', Id='{id}', Type={controlType}, Accel='{accel}', Coords=({pt.x},{pt.y})", "ClipboardWatcher");
                        
                        HandlePasteDetected("UIA Hit-Test", pasteElement, controlType, name, id, accel);
                    }
                }
                finally
                {
                    cacheRequest.Pop();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in UIA hit-test detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Gets bounding rectangle from automation element safely.
        /// </summary>
        /// <param name="e">AutomationElement to get rectangle from</param>
        /// <param name="r">Output rectangle</param>
        /// <returns>True if rectangle is valid</returns>
        private static bool TryGetRect(AutomationElement e, out System.Windows.Rect r)
        {
            try { r = e.Current.BoundingRectangle; return !r.IsEmpty && r.Width > 0 && r.Height > 0; }
            catch { r = System.Windows.Rect.Empty; return false; }
        }
        
        /// <summary>
        /// Checks if an automation element contains the specified point.
        /// </summary>
        /// <param name="e">AutomationElement to check</param>
        /// <param name="p">Point to test</param>
        /// <returns>True if element contains the point</returns>
        private static bool ContainsPoint(AutomationElement e, System.Windows.Point p)
        {
            return TryGetRect(e, out var r) && r.Contains(p);
        }
        
        /// <summary>
        /// Tries to get meaningful strings from LegacyIAccessiblePattern when UIA properties are empty.
        /// This is crucial for LibreOffice IA2 bridge and other apps that expose strings only via MSAA.
        /// Enhanced with direct MSAA API fallback for LibreOffice compatibility.
        /// </summary>
        /// <param name="e">AutomationElement to check</param>
        /// <param name="name">Legacy accessible name</param>
        /// <param name="shortcut">Legacy keyboard shortcut</param>
        /// <param name="defAction">Legacy default action</param>
        /// <returns>True if any legacy strings were found</returns>
        private bool TryGetLegacyStrings(AutomationElement e,
                                         out string name, out string shortcut, out string defAction)
        {
            name = shortcut = defAction = "";
            try
            {
                // First try direct MSAA fallback for LibreOffice
                if (TryGetMsaaStrings(e, out name, out shortcut, out defAction))
                    return true;
                
                return false;
            }
            catch { /* ignored */ }
            return false;
        }
        
        /// <summary>
        /// Tries to get accessible strings via direct MSAA COM interface.
        /// This provides LibreOffice IA2 bridge compatibility when UIA patterns fail.
        /// </summary>
        private bool TryGetMsaaStrings(AutomationElement e, out string name, out string shortcut, out string defAction)
        {
            name = shortcut = defAction = "";
            try
            {
                var hwnd = new IntPtr(e.Current.NativeWindowHandle);
                if (hwnd == IntPtr.Zero) return false;
                
                // Try to get IAccessible object from the window
                if (AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, IID_IAccessible, out IntPtr pAccessible) == 0)
                {
                    var accessible = Marshal.GetObjectForIUnknown(pAccessible) as IAccessible;
                    if (accessible != null)
                    {
                        try
                        {
                            name = accessible.get_accName(0) ?? "";
                            shortcut = accessible.get_accKeyboardShortcut(0) ?? "";
                            defAction = accessible.get_accDefaultAction(0) ?? "";
                            
                            System.Diagnostics.Debug.WriteLine($"[MSAA] Retrieved: Name='{name}', Shortcut='{shortcut}', Action='{defAction}'");
                            return !string.IsNullOrEmpty(name) || !string.IsNullOrEmpty(shortcut) || !string.IsNullOrEmpty(defAction);
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(accessible);
                        }
                    }
                    Marshal.Release(pAccessible);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MSAA] Error: {ex.Message}");
            }
            return false;
        }
        
        /// <summary>
        /// Checks if an automation element is actionable (can be clicked/invoked).
        /// Enhanced to include pattern-based detection for Custom/ListItem/DataItem controls.
        /// Now includes TogglePattern for broader coverage (e.g., toggle buttons).
        /// Includes diagnostic logging to understand LibreOffice control properties.
        /// </summary>
        /// <param name="e">AutomationElement to check</param>
        /// <returns>True if element is actionable</returns>
        private static bool IsActionable(AutomationElement e)
        {
            try
            {
                var t = e.Current.ControlType;
                var name = "";
                var id = "";
                var framework = "";
                
                try { name = e.Current.Name ?? ""; } catch { }
                try { id = e.Current.AutomationId ?? ""; } catch { }
                try { framework = e.Current.FrameworkId ?? ""; } catch { }
                
                // Standard actionable types
                if (t == ControlType.Button || t == ControlType.MenuItem || t == ControlType.SplitButton)
                {
                    System.Diagnostics.Debug.WriteLine($"[IsActionable] ACCEPTED standard: Type={t?.ProgrammaticName}, Name='{name}', ID='{id}', Framework='{framework}'");
                    return true;
                }
                
                // Accept Custom controls if they have a meaningful name (likely LibreOffice)
                if (t == ControlType.Custom && !string.IsNullOrWhiteSpace(name))
                {
                    System.Diagnostics.Debug.WriteLine($"[IsActionable] ACCEPTED custom with name: Type={t?.ProgrammaticName}, Name='{name}', ID='{id}', Framework='{framework}'");
                    return true;
                }
                
                // Pattern-based detection
                bool hasInvoke = e.TryGetCurrentPattern(InvokePattern.Pattern, out _);
                bool hasSelection = e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _);
                bool hasToggle = e.TryGetCurrentPattern(TogglePattern.Pattern, out _);
                
                bool hasAnyPattern = hasInvoke || hasSelection || hasToggle;
                
                if (hasAnyPattern)
                {
                    System.Diagnostics.Debug.WriteLine($"[IsActionable] ACCEPTED by pattern: Type={t?.ProgrammaticName}, Name='{name}', ID='{id}', Framework='{framework}', Patterns=I:{hasInvoke},S:{hasSelection},T:{hasToggle}");
                }
                else if (!string.IsNullOrWhiteSpace(name) || !string.IsNullOrWhiteSpace(id))
                {
                    // Log rejections of elements that have names/IDs but no patterns
                    System.Diagnostics.Debug.WriteLine($"[IsActionable] REJECTED (no patterns): Type={t?.ProgrammaticName}, Name='{name}', ID='{id}', Framework='{framework}', Patterns=I:{hasInvoke},S:{hasSelection},T:{hasToggle}");
                }
                
                return hasAnyPattern;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[IsActionable] EXCEPTION: {ex.Message}");
                return false;
            }
        }
        
        /// <summary>
        /// Walks up the UIA tree to find a paste control that contains the clicked point.
        /// Improvement 5: More forgiving for icon vs label clicks - tries child elements when needed.
        /// Only returns elements that are actionable, contain the click point, and look like paste.
        /// </summary>
        /// <param name="start">Starting element from hit test</param>
        /// <param name="clickPoint">Exact click coordinates</param>
        /// <param name="maxAscent">Maximum levels to walk up</param>
        /// <returns>Paste control at the click point, or null if not found</returns>
        private AutomationElement? FindPasteAtPoint(AutomationElement start, System.Windows.Point clickPoint, int maxAscent = 8)
        {
            var walker = TreeWalker.ControlViewWalker;

            // 5a: try the start + parent chain (original logic)
            var cur = start;
            for (int i = 0; i < maxAscent && cur != null; i++)
            {
                if (IsActionable(cur) && ContainsPoint(cur, clickPoint) &&
                    (ElementLooksLikePaste(cur) || MatchesOwnLabelOrDescendantText(cur) || MatchesNearbyLabel(cur)))
                    return cur;
                cur = walker.GetParent(cur);
            }

            // 5b: if start wasn't actionable but is a container that contains the point, try first actionable ancestor below it
            cur = start;
            if (ContainsPoint(cur, clickPoint))
            {
                var child = walker.GetFirstChild(cur);
                int scanned = 0;
                while (child != null && scanned++ < 50)
                {
                    if (ContainsPoint(child, clickPoint))
                    {
                        if (IsActionable(child) && (ElementLooksLikePaste(child) || MatchesOwnLabelOrDescendantText(child) || MatchesNearbyLabel(child)))
                            return child;
                        // check child's parent chain one level
                        var parent = walker.GetParent(child);
                        if (parent != null && IsActionable(parent) && (ElementLooksLikePaste(parent) || MatchesOwnLabelOrDescendantText(parent) || MatchesNearbyLabel(parent)))
                            return parent;
                    }
                    child = walker.GetNextSibling(child);
                }
            }
            return null;
        }
        
        #endregion
        
        #region Keyboard Paste Shortcut Detection (Phase 1-A)
        
        /// <summary>
        /// Updates the internal modifier key state tracking for paste detection.
        /// This helps ensure accurate detection even when GetKeyState might lag.
        /// </summary>
        /// <param name="msg">Windows message type</param>
        /// <param name="vk">Virtual key code</param>
        private void UpdateModifierState(int msg, int vk)
        {
            bool down = (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN);

            switch (vk)
            {
                case VK_CONTROL:
                case VK_LCONTROL:
                case VK_RCONTROL:
                    _ctrlDown = down;
                    break;

                case VK_SHIFT:
                case VK_LSHIFT:
                case VK_RSHIFT:
                    _shiftDown = down;
                    break;

                case VK_MENU:
                case VK_LMENU:
                case VK_RMENU:
                    _altDown = down;
                    break;
            }
        }
        
        /// <summary>
        /// Detects paste keyboard shortcuts based on the pressed key and current modifier states.
        /// Supports Ctrl+V, Shift+Insert, Ctrl+Shift+V, and Ctrl+Alt+V combinations.
        /// </summary>
        /// <param name="vk">Virtual key code that was pressed</param>
        /// <returns>String description of the paste combination, or null if not a paste shortcut</returns>
        private string DetectPasteCombination(int vk)
        {
            // Get live modifier state using both sticky flags and GetKeyState for reliability
            bool ctrl = _ctrlDown || (GetKeyState(VK_CONTROL) & 0x8000) != 0
                                   || (GetKeyState(VK_LCONTROL) & 0x8000) != 0
                                   || (GetKeyState(VK_RCONTROL) & 0x8000) != 0;

            bool shift = _shiftDown || (GetKeyState(VK_SHIFT) & 0x8000) != 0
                                     || (GetKeyState(VK_LSHIFT) & 0x8000) != 0
                                     || (GetKeyState(VK_RSHIFT) & 0x8000) != 0;

            bool alt = _altDown || (GetKeyState(VK_MENU) & 0x8000) != 0
                                || (GetKeyState(VK_LMENU) & 0x8000) != 0
                                || (GetKeyState(VK_RMENU) & 0x8000) != 0;

            // Check for recognized paste key combinations
            if (vk == VK_V)
            {
                if (ctrl && shift) return "ctrl+shift+v";
                if (ctrl && alt) return "ctrl+alt+v";
                if (ctrl) return "ctrl+v";
            }
            else if (vk == VK_INSERT)
            {
                if (shift) return "shift+insert";
            }

            return null;
        }
        
        /// <summary>
        /// Shows an alert for detected paste keyboard shortcuts (Phase 1-A).
        /// Includes debounce logic to prevent duplicate alerts from key repeat.
        /// </summary>
        /// <param name="combination">The detected paste key combination</param>
        private void ShowPasteShortcutAlert(string combination)
        {
            var now = DateTime.Now;
            if (now - _lastPasteShortcutAlert < _pasteShortcutDebounce) return;
            _lastPasteShortcutAlert = now;

            string message = $"paste keyboard shortcut is pressed. combination: {combination}";
            
            _logger?.LogEvent($"[Phase 1-A] Paste keyboard shortcut detected: {combination}", "ClipboardWatcher");

            try
            {
                // Show alert using the same method as paste button detection
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            System.Windows.MessageBox.Show(message, "ClipboardWatcher Alert", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error showing paste shortcut alert (WPF): {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                        }
                    }));
                }
                else
                {
                    // Fallback to WinForms MessageBox on background thread
                    Task.Run(() =>
                    {
                        try
                        {
                            System.Windows.Forms.MessageBox.Show(
                                message,
                                "ClipboardWatcher Alert",
                                System.Windows.Forms.MessageBoxButtons.OK,
                                System.Windows.Forms.MessageBoxIcon.Information);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogEvent($"Error showing paste shortcut alert (WinForms): {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error showing paste shortcut alert: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
            
            // AFTER showing the paste shortcut alert
            try
            {
                // D — capture and announce foreground context
                var snapshot = CaptureContextSnapshot();
                // N — compute normalization from context snapshot
                var normalization = ComputeNormalization(snapshot);
                // H/E1 — coordinated decision with destination evidence + filename fallback
                _ = Task.Run(() => RunHEAsync(snapshot, normalization));
            }
            catch (Exception ctxEx)
            {
                _logger?.LogEvent($"[D] Error after paste shortcut alert: {ctxEx.Message}", "ClipboardWatcher", LogLevel.Warning);
            }
        }
        
        #endregion

        #region IDisposable Implementation
        /// <summary>
        /// Releases all resources used by the ClipboardWatcher.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected dispose method for proper cleanup.
        /// </summary>
        /// <param name="disposing">True if called from Dispose(), false if from finalizer</param>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    // Unsubscribe from backup manager events
                    if (_backupManager != null)
                    {
                        _backupManager.FileProtectionChanged -= OnProtectedListChanged;
                        _backupManager.CommitCreated -= OnBackupCommitCreated;
                    }
                    
                    // Stop monitoring first
                    if (_isMonitoring)
                    {
                        Task.Run(async () => await StopMonitoringAsync()).Wait(1000);
                    }

                    // Uninstall hooks and cleanup workers before disposing other resources
                    UninstallKeyboardHook();
                    UninstallMouseHook();
                    StopUiaHitTestWorker();
                    
                    // Dispose managed resources
                    _hwndSource?.RemoveHook(WndProc);
                    _hwndSource?.Dispose();
                    lock (_authorizedProcesses)
                    {
                        _authorizedProcesses?.Clear();
                    }
                }

                _disposed = true;
            }
        }

        /// <summary>
        /// Finalizer to ensure cleanup even if Dispose is not called.
        /// </summary>
        ~ClipboardWatcher()
        {
            Dispose(false);
        }
        #endregion
    }

    /// <summary>
    /// Event arguments for clipboard violation events.
    /// Contains information about unauthorized clipboard operations.
    /// </summary>
    public class ClipboardViolationEventArgs : EventArgs
    {
        public string SourceProcess { get; set; } = null!;
        public uint ProcessId { get; set; }
        public string ContentSummary { get; set; } = null!;
        public DateTime Timestamp { get; set; }
        public string VaultPath { get; set; } = null!;
        public string? AccessedFilePath { get; set; }
        public string OperationType { get; set; } = "Copy Operation";
    }
    
    /// <summary>
    /// Event arguments for screenshot attempt events.
    /// Contains information about blocked screenshot attempts via Print Screen key.
    /// </summary>
    public class ScreenshotAttemptEventArgs : EventArgs
    {
        public string AttemptType { get; set; } = null!;
        public string KeyPressed { get; set; } = null!;
        public bool AltPressed { get; set; }
        public bool ShiftPressed { get; set; }
        public DateTime Timestamp { get; set; }
        public string VaultPath { get; set; } = null!;
    }
    
    /// <summary>
    /// Event arguments for paste detection events (Phase 1-B).
    /// Contains information about detected paste operations via UI Automation.
    /// </summary>
    public class PasteDetectedEventArgs : EventArgs
    {
        public DateTime Timestamp { get; set; }
        public string ControlType { get; set; } = "";
        public string ControlName { get; set; } = "";
        public string ControlId { get; set; } = "";
        public string Accelerator { get; set; } = "";
    }
    
    /// <summary>
    /// Immutable snapshot of the current foreground context (D).
    /// </summary>
    public sealed class ContextSnapshot
    {
        public IntPtr Hwnd { get; init; }
        public uint Pid { get; init; }
        public string ExePath { get; init; } = "";
        public string ProcessName { get; init; } = "";
        public string WindowTitle { get; init; } = "";
        public string WindowClass { get; init; } = "";
        public DateTime Timestamp { get; init; }
    }
    
    /// <summary>
    /// Normalization results (N) computed from context snapshot.
    /// </summary>
    public sealed class NormalizationResult
    {
        public bool IsBrowser { get; init; }
        public bool IsKnownComApp { get; init; }
        public string? TitleFilename { get; init; }
        public bool IsTitleUnsaved { get; init; }
    }
}
