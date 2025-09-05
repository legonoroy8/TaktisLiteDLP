using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;
using System.Windows.Interop;
using TaktisLiteDLP;
using TaktisLiteDLP.ComAdapters;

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
        
        // Windows API functions for clipboard monitoring
        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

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

        // Windows API functions for keyboard hook
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);
        
        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        // Foreground window + metadata
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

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

        // UI Automation fields for paste button detection (Phase 1-B)
        private AutomationEventHandler _pasteInvokeHandler;
        private bool _uiaInvokeSubscribed;
        private DateTime _lastPasteInvoke = DateTime.MinValue;
        private readonly TimeSpan _invokeDebounce = TimeSpan.FromMilliseconds(300);
        
        // Keyboard paste shortcut detection fields (Phase 1-A)
        private volatile bool _ctrlDown;
        private volatile bool _shiftDown;
        private volatile bool _altDown;
        private DateTime _lastPasteShortcutAlert = DateTime.MinValue;
        private readonly TimeSpan _pasteShortcutDebounce = TimeSpan.FromMilliseconds(300);
        
        // Paste detection indicators (English, Indonesian, Chinese)
        private readonly string[] _pasteNameIndicators = { "paste", "tempel", "粘贴", "貼上" };
        private readonly string[] _pasteIdIndicators = { "paste", "editpaste", "cmdpaste", "pastebutton", "id_editpaste" };
        private readonly string[] _pasteAcceleratorIndicators = { "ctrl+v", "shift+insert", "ctrl+shift+v" };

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
        
        #region Paste Button Detection (Phase 1-B)
        /// <summary>
        /// Starts watching for Paste actions via UI Automation (menu or button invokes).
        /// This implements Phase 1-B of the paste detection system.
        /// </summary>
        private void StartPasteButtonDetection()
        {
            if (_uiaInvokeSubscribed) return;

            var staThread = new Thread(() =>
            {
                try
                {
                    _pasteInvokeHandler = OnUiaPasteInvoked;
                    Automation.AddAutomationEventHandler(
                        InvokePattern.InvokedEvent,
                        AutomationElement.RootElement,
                        TreeScope.Subtree,
                        _pasteInvokeHandler);

                    _uiaInvokeSubscribed = true;
                    _logger?.LogEvent("Paste button detection (UI Automation) started successfully", "ClipboardWatcher");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error starting paste button detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
            })
            {
                IsBackground = true
            };
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();
        }
        
        /// <summary>
        /// Stops watching for Paste actions via UI Automation.
        /// </summary>
        private void StopPasteButtonDetection()
        {
            if (!_uiaInvokeSubscribed) return;

            var staThread = new Thread(() =>
            {
                try
                {
                    Automation.RemoveAutomationEventHandler(
                        InvokePattern.InvokedEvent,
                        AutomationElement.RootElement,
                        _pasteInvokeHandler);
                    _uiaInvokeSubscribed = false;
                    _logger?.LogEvent("Paste button detection (UI Automation) stopped", "ClipboardWatcher");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error stopping paste button detection: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
            })
            {
                IsBackground = true
            };
            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();
        }
        
        /// <summary>
        /// Handles UI Automation paste invoke events (Phase 1-B).
        /// Shows alert when paste buttons are detected.
        /// </summary>
        /// <param name="sender">Automation element that triggered the event</param>
        /// <param name="e">Event arguments</param>
        private void OnUiaPasteInvoked(object sender, AutomationEventArgs e)
        {
            var now = DateTime.Now;
            if (now - _lastPasteInvoke < _invokeDebounce) return;
            _lastPasteInvoke = now;

            try
            {
                if (sender is not AutomationElement element) return;

                var ct = element.Current.ControlType;
                if (ct != ControlType.MenuItem && ct != ControlType.Button) return;

                string name = element.Current.Name?.ToLowerInvariant() ?? "";
                string id = element.Current.AutomationId?.ToLowerInvariant() ?? "";
                string help = element.Current.HelpText?.ToLowerInvariant() ?? "";
                string accel = element.Current.AcceleratorKey?.ToLowerInvariant() ?? "";

                bool isPaste =
                    _pasteNameIndicators.Any(ind => name.Contains(ind) || help.Contains(ind)) ||
                    _pasteIdIndicators.Any(ind => id.Contains(ind)) ||
                    _pasteAcceleratorIndicators.Any(ind => accel.Contains(ind));

                if (isPaste)
                {
                    _logger?.LogEvent($"[Phase 1-B] Paste button detected: Name='{name}', ID='{id}', Type={ct.ProgrammaticName}", "ClipboardWatcher");
                    
                    // Show alert as requested
                    ShowAlert("Paste button is pressed");
                    
                    // Trigger event for potential Phase 2 processing
                    PasteDetected?.Invoke(this, new PasteDetectedEventArgs
                    {
                        Timestamp = DateTime.Now,
                        ControlType = ct.ProgrammaticName,
                        ControlName = name,
                        ControlId = id,
                        Accelerator = accel
                    });
                    
                    // AFTER showing "Paste button is pressed" alert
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
                        _logger?.LogEvent($"[D] Error after UIA paste alert: {ctxEx.Message}", "ClipboardWatcher", LogLevel.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in paste button detection handler: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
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
            public string Branch { get; init; } = "NONE";    // "E1" or "E2" or "NONE"
            public string? ResolvedPath { get; init; }        // E2 path (if any)
            public string? ProcessName { get; init; }         // e.g., "winword.exe"
            public string? SourceLabel { get; init; }         // e.g., "Word COM"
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
        /// E1/E2: Build destination evidence from normalization result and context snapshot.
        /// E1 implements browser detection fast path.
        /// E2 implements COM adapter path discovery for known COM apps.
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

                // Default: nothing conclusive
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
        /// Precedence: BrowserFlag -> FG decision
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
        private (FGDecision decision, string reason, string debugInfo) EvaluateFGDecision(ContextSnapshot d, NormalizationResult n)
        {
            var filename = ExtractFilenameFromNormalization(n);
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
        /// Orchestrator — RunFGAsync (one combined alert for F/G)
        /// Call this right after you compute D and N
        /// </summary>
        private async Task RunFGAsync(ContextSnapshot d, NormalizationResult n)
        {
            try
            {
                var (decision, reason, debugInfo) = EvaluateFGDecision(d, n);
                
                var resultText = decision switch
                {
                    FGDecision.AllowProtected => "ALLOW (protected)",
                    FGDecision.FlagNotProtected => "FLAG (not protected)",
                    FGDecision.FlagNoFilename => "FLAG (no filename)",
                    _ => "FLAG"
                };
                
                var msg =
                    $"[F/G] {debugInfo}\n" +
                    $"Decision={resultText}\n" +
                    $"Reason={reason}";
                
                _logger?.LogEvent(msg.Replace('\n', ' '), "ClipboardWatcher");
                ShowAlert(msg);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[F/G] Error running F/G: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ShowAlert($"[F/G] Error: {ex.Message}");
            }
        }
        
        /// <summary>
        /// H/E1 Orchestrator — RunHEAsync (combined destination evidence + filename decision)
        /// Replaces RunFGAsync calls for coordinated decision making.
        /// </summary>
        private async Task RunHEAsync(ContextSnapshot d, NormalizationResult n)
        {
            try
            {
                // E1/E2: Build destination evidence from normalization result and context snapshot
                var evidence = BuildDestinationEvidence(n, d);
                
                // FG: Get filename-based decision as fallback
                var (fgDecision, fgReason, fgDebugInfo) = EvaluateFGDecision(d, n);
                
                // H: Coordinate final decision
                var finalDecision = CoordinateFinalDecision(evidence, fgDecision);
                
                // Format results for single alert/log
                var finalResultText = finalDecision switch
                {
                    FinalDecision.Allow => "ALLOW",
                    FinalDecision.Flag => "FLAG",
                    _ => "FLAG" // default safe
                };
                
                var msg =
                    $"[H/E1] {fgDebugInfo}\n" +
                    $"Evidence: {evidence.Type} - {evidence.Reason}\n" +
                    $"FG Fallback: {fgReason}\n" +
                    $"Final Decision: {finalResultText}";
                
                _logger?.LogEvent(msg.Replace('\n', ' '), "ClipboardWatcher");
                ShowAlert(msg);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[H/E1] Error running H/E1: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ShowAlert($"[H/E1] Error: {ex.Message}");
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

                    // Uninstall keyboard hook before disposing other resources
                    UninstallKeyboardHook();
                    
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
