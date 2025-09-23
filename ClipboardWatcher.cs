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
    /// Clean, focused ClipboardWatcher:
    /// 1) Watches clipboard changes (source + content snapshot)
    /// 2) Detects paste intent (A: keyboard chords, B: new helper for context menu paste)
    /// 3) Resolves destination and applies policy (NDEFGH)
    /// 4) Detects screenshot attempts via keyboard and can block
    /// </summary>
    public sealed class ClipboardWatcher : IDisposable
    {
        // --- Windows messages / hooks / keys (matches your backup) ---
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

        // --- Interop (matches signatures used in your backup) ---
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AddClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern IntPtr GetClipboardOwner();

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("psapi.dll")]
        private static extern uint GetModuleFileNameEx(IntPtr hProcess, IntPtr hModule, 
            [Out] StringBuilder lpBaseName, [In] [MarshalAs(UnmanagedType.U4)] int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        [DllImport("user32.dll")] 
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private const int SW_SHOWNOACTIVATE = 4;

        private const uint PROCESS_QUERY_INFORMATION = 0x0400;
        private const uint PROCESS_VM_READ = 0x0010;
        private const int INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;
        private const uint MAPVK_VK_TO_VSC = 0x00;
        private const byte VK_Z = 0x5A;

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

        // --- FIX: make INPUT match native size (include all union arms) ---
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public int type;                 // 1 = keyboard
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public int mouseData;
            public int dwFlags;
            public int time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public int uMsg;
            public short wParamL;
            public short wParamH;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        // ------------------- Fields -------------------

        private IntPtr _windowHandle;
        private HwndSource? _hwndSource;

        private readonly string _vaultPath;
        private readonly Logger _logger;
        private readonly SettingsManager _settingsManager;
        private bool _disposed;
        private bool _isMonitoring;

        // Optional filename-protection support (N/F/G)
        private TaktisLiteDLP.GitLikeBackupManager? _backupManager;
        // Debug storage for troubleshooting F/G operations
        private List<string> _lastRawProtectedFiles = new();
        private List<string> _lastProcessedFilenames = new();
        
        // Authorized processes for clipboard operations
        private HashSet<string> _authorizedProcesses;

        // Keyboard hook fields for Print Screen prevention
        private IntPtr _keyboardHook = IntPtr.Zero;
        private LowLevelKeyboardProc _keyboardProc;
        private bool _keyboardHookInstalled = false;
        
        // Keyboard paste shortcut detection fields (Phase 1-A)
        private volatile bool _ctrlDown;
        private volatile bool _shiftDown;
        private volatile bool _altDown;
        private DateTime _lastPasteShortcutAlert = DateTime.MinValue;
        private readonly TimeSpan _pasteShortcutDebounce = TimeSpan.FromMilliseconds(300);

        // New Method B helper (your improved context-menu paste detector)
        private PasteDetectionHelper? _pasteDetectionHelper;

        // Last clipboard snapshot (lightweight)
        private ClipboardSnapshot? _lastClipboard;
        
        // Track whether the last copy was protected (for 3-rule policy)
        private volatile bool _lastCopyWasProtected = false;
        private string? _lastSourcePath = null;
        
        // Per-process MRU cache to avoid repeated work within a short window
        private readonly ConcurrentDictionary<uint, (string path, DateTime ts)> _procPathCache = new();
        
        // Vault filename → full path maps (rebuilt on backup events)
        private readonly object _vaultIndexLock = new();
        private HashSet<string>? _vaultFilenames; // normalized names (e.g., "report Q3.xlsx")
        private Dictionary<string, string>? _vaultNameToFullPath; // name -> full path
        
        // COM-supported executable names for fast lookup (matches existing COM adapters)
        private static readonly HashSet<string> _comSupportedExeNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "winword.exe", "excel.exe", "powerpnt.exe", "msaccess.exe", "onenote.exe", 
            "acrobat.exe", "acrord32.exe", "soffice.exe", "soffice.bin", "devenv.exe", "photoshop.exe"
        };
        
        // De-dupe state for unified paste handler
        private DateTime _lastPasteEventUtc = DateTime.MinValue;
        private readonly TimeSpan _pasteEventDebounce = TimeSpan.FromMilliseconds(250);
        private string _lastPasteSignature = "";
        
        // Global free-period across all PIDs (using ticks for thread safety)
        private long _freeUntilTicks = DateTime.MinValue.Ticks;
        
        /// <summary>
        /// Thread-safe property to get/set the free period end time.
        /// </summary>
        private DateTime FreeUntilUtc
        {
            get => new DateTime(Interlocked.Read(ref _freeUntilTicks));
            set => Interlocked.Exchange(ref _freeUntilTicks, value.Ticks);
        }

        // -------------------- Events (as in your backup) --------------------

        public event EventHandler<ClipboardViolationEventArgs>? ClipboardViolationDetected;
        public event EventHandler<ScreenshotAttemptEventArgs>?    ScreenshotAttemptDetected;
        public event EventHandler<PasteDetectedEventArgs>?        PasteDetected;

        // -------------------- Construction --------------------

        /// <summary>
        /// Matches your backup signature to keep wiring intact.
        /// </summary>
        public ClipboardWatcher(
            string vaultPath,
            Logger logger,
            SettingsManager? settingsManager = null,
            TaktisLiteDLP.GitLikeBackupManager? backupManager = null)
        {
            _vaultPath = vaultPath ?? throw new ArgumentNullException(nameof(vaultPath));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _settingsManager = settingsManager ?? SettingsManager.Instance;
            _backupManager = backupManager;
            _authorizedProcesses = new HashSet<string>();
            
            // Vault path validation guard
            if (string.IsNullOrWhiteSpace(_vaultPath))
            {
                _logger?.LogEvent("Vault path is not set; SourceProtected will always be false.", "ClipboardWatcher", LogLevel.Warning);
            }

            if (_backupManager != null)
            {
                // Subscribe to events to invalidate protected index when needed
                _backupManager.FileProtectionChanged += OnProtectedListChanged;
                _backupManager.CommitCreated += OnBackupCommitCreated;
            }
            
            // Always rebuild vault index at startup, even if _backupManager is null
            RebuildVaultFileIndexCache();
            
            // Initialize keyboard hook procedure (keep reference to prevent GC)
            _keyboardProc = KeyboardHookCallback;

            InitializeWindowHandle(); // creates hidden window + stores _windowHandle
        }

        // -------------------- Lifecycle --------------------

        public async Task StartMonitoringAsync()
        {
            _logger?.LogEvent($"[DEBUG] StartMonitoringAsync called. disposed={_disposed}, monitoring={_isMonitoring}, handle=0x{_windowHandle.ToString("X")}", "ClipboardWatcher");
            
            if (_disposed || _isMonitoring || _windowHandle == IntPtr.Zero)
            {
                _logger?.LogEvent($"[DEBUG] StartMonitoringAsync early return: disposed={_disposed}, monitoring={_isMonitoring}, handle={_windowHandle}", "ClipboardWatcher");
                return;
            }

            try
            {
                _logger?.LogEvent("[DEBUG] Adding clipboard format listener...", "ClipboardWatcher");
                if (!AddClipboardFormatListener(_windowHandle))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new InvalidOperationException($"Failed to register clipboard listener. Win32={err}");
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

                // IMPROVED: Start new paste detection helper instead of old Method B
                _pasteDetectionHelper = new PasteDetectionHelper(_logger);
                _pasteDetectionHelper.Start(OnPasteDetectedByHelper);

                _isMonitoring = true;
                _logger?.LogEvent("ClipboardWatcher started.", "ClipboardWatcher");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"StartMonitoringAsync error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                await StopMonitoringAsync(); // best-effort cleanup
                throw;
            }
        }

        public async Task StopMonitoringAsync()
        {
            if (!_isMonitoring || _windowHandle == IntPtr.Zero)
                return;

            try
            {
                RemoveClipboardFormatListener(_windowHandle);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Stop: RemoveClipboardFormatListener failed: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
            }

            // Uninstall keyboard hook
            UninstallKeyboardHook();

            // IMPROVED: Stop the paste detection helper
            _pasteDetectionHelper?.Stop();
            _pasteDetectionHelper?.Dispose();
            _pasteDetectionHelper = null;

            _isMonitoring = false;
            _logger?.LogEvent("ClipboardWatcher stopped.", "ClipboardWatcher");
            await Task.CompletedTask;
        }

        public void Dispose()
        {
            if (_disposed) return;
            try
            {
                _ = StopMonitoringAsync();

                if (_hwndSource != null)
                {
                    _hwndSource.RemoveHook(WndProc);
                    _hwndSource.Dispose();
                    _hwndSource = null;
                    _windowHandle = IntPtr.Zero;
                }
            }
            catch { /* swallow */ }
            finally
            {
                _disposed = true;
            }
        }

        // -------------------- Hidden window & WndProc --------------------

        private void InitializeWindowHandle()
        {
            var ps = new HwndSourceParameters("ClipboardWatcherHidden")
            {
                Height = 0,
                Width = 0,
                PositionX = 0,
                PositionY = 0,
                WindowStyle = unchecked((int)0x80000000) // WS_POPUP
            };

            _hwndSource = new HwndSource(ps);
            _windowHandle = _hwndSource.Handle;
            _hwndSource.AddHook(WndProc);

            _logger?.LogEvent($"Initialized hidden window: 0x{_windowHandle.ToString("X")}", "ClipboardWatcher");
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_CLIPBOARDUPDATE && _isMonitoring)
            {
                // handle async to avoid blocking UI thread/pump
                _ = Task.Run(async () => await HandleClipboardChangeAsync());
                handled = true;
            }
            return IntPtr.Zero;
        }

        // -------------------- Path normalization helpers --------------------
        
        private static string NormalizeDirectoryPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                string full = Path.GetFullPath(path);
                // Trim trailing separators and ensure exactly one directory separator at the end
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return full + Path.DirectorySeparatorChar;
            }
            catch
            {
                // Fallback to original string trimmed
                string trimmed = path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return trimmed + Path.DirectorySeparatorChar;
            }
        }
        
        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            try
            {
                return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
        }
        
        private static bool IsPathUnderDirectory(string filePath, string normalizedDirPath)
        {
            if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(normalizedDirPath))
                return false;
            // Ensure normalizedDirPath ends with separator (NormalizeDirectoryPath guarantees it)
            if (!normalizedDirPath.EndsWith(Path.DirectorySeparatorChar))
                normalizedDirPath += Path.DirectorySeparatorChar;
            // Compare with OrdinalIgnoreCase for Windows
            return filePath.StartsWith(normalizedDirPath, StringComparison.OrdinalIgnoreCase);
        }

        // -------------------- Clipboard change handling --------------------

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
                
                // Optional: try reading clipboard on STA for telemetry, but don't gate SourceProtected on it
                TryUpdateClipboardSnapshotSTA(processId);
                
                // NEW: Fast tiered source resolution (COM → UIA → cached title match)
                var resolved = ResolveSourcePath(processId, processPath, clipboardOwner);
                _lastSourcePath = resolved; // store for logging/diagnostics
                _lastCopyWasProtected = !string.IsNullOrEmpty(resolved) && IsUnderProtectedRoot(resolved);

                _logger?.LogEvent($"[SRC] Resolved='{resolved ?? "<none>"}' | SourceProtected={_lastCopyWasProtected}", "ClipboardWatcher");
                
                // If protected, log for telemetry only - visible alert happens on paste (H path)
                if (_lastCopyWasProtected && !IsAuthorizedProcess(processPath))
                {
                    var operationType = await DetermineOperationTypeAsync();
                    
                    // Telemetry only at copy-time; visible alert happens on paste (H path)
                    _logger?.LogEvent($"COPY OF PROTECTED DATA: {processPath} → {resolved ?? "Unknown"} ({operationType})", "ClipboardWatcher", LogLevel.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error handling clipboard change: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Best-effort clipboard snapshot reading on STA thread
        /// </summary>
        private void TryUpdateClipboardSnapshotSTA(uint pid)
        {
            try
            {
                ClipboardSnapshot? snap = null;
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() => snap = ClipboardSnapshot.TryRead(_logger));
                }
                else
                {
                    var t = new Thread(() => snap = ClipboardSnapshot.TryRead(_logger));
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start(); t.Join(1000); // 1s max
                }
                if (snap != null)
                {
                    Process? srcProc = null;
                    try { srcProc = Process.GetProcessById(unchecked((int)pid)); } catch { }
                    _lastClipboard = snap with { Source = srcProc };
                }
            }
            catch
            {
                // best-effort, ignore failures
            }
        }


        // -------------------- New Method B (helper) callback --------------------

        private void OnPasteDetectedByHelper(string method, string details)
        {
            try
            {
                _logger?.LogEvent($"[B] Paste detected via {method}: {details}", "ClipboardWatcher");
                HandlePasteDetected(method, details);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Helper-B callback error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }

        // -------------------- Unified paste handler (A & B converge) --------------------
        
        /// <summary>
        /// Unified handler that both Method A (keyboard) and Method B (helper) route through.
        /// Implements de-dupe logic and raises PasteDetected event before launching D→N→H/E pipeline.
        /// </summary>
        private void HandlePasteDetected(string method, string details)
        {
            try
            {
                // Check if within global free period - skip H processing
                if (DateTime.UtcNow <= FreeUntilUtc)
                {
                    _logger?.LogEvent("[H] Paste allowed: within global free period", "ClipboardWatcher");
                    return;
                }
                
                // simple de-dupe: (method + foreground pid)
                var hwnd = GetForegroundWindow();
                GetWindowThreadProcessId(hwnd, out uint pid);
                string sig = $"{method}|{pid}|{details}";
                var now = DateTime.UtcNow;
                if (sig == _lastPasteSignature && (now - _lastPasteEventUtc) < _pasteEventDebounce)
                    return; // drop duplicate

                _lastPasteSignature = sig;
                _lastPasteEventUtc = now;

                // event for telemetry/UX (no popups)
                PasteDetected?.Invoke(this, new PasteDetectedEventArgs
                {
                    Timestamp = DateTime.Now,
                    ControlType = method,   // e.g., "Keyboard" or "MenuItem"
                    ControlName = details,  // e.g., "Ctrl+V" or "ContextMenu:Paste"
                    ControlId = "",
                    Accelerator = ""
                });

                // Run D→N→H/E pipeline
                var d = CaptureContextSnapshot();
                var n = ComputeNormalization(d);
                _ = Task.Run(() => RunHEAsync(d, n, method, details));
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"HandlePasteDetected error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }

        // -------------------- Core pipeline: dest + policy (NDEFGH) --------------------

        private void OnPasteIntent(string trigger, string details)
        {
            try
            {
                var dest = CaptureContextSnapshot();
                var norm = ComputeNormalization(dest);
                _ = Task.Run(() => RunHEAsync(dest, norm, trigger, details)); // async offload
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"OnPasteIntent error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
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


                return snap;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[D] CaptureContextSnapshot error: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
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
                return new NormalizationResult
                {
                    IsBrowser = false,
                    IsKnownComApp = false,
                    TitleFilename = null,
                    IsTitleUnsaved = true // conservative when unknown
                };
            }
        }

        /// <summary>
        /// H/E* Orchestrator — RunHEAsync (combined destination evidence + filename decision)
        /// Runs DE and FG in parallel with overall timeout budget (300ms).
        /// Missing results are treated as UNKNOWN.
        /// </summary>
        private async Task RunHEAsync(ContextSnapshot d, NormalizationResult n, string trigger = "", string details = "")
        {
            const int overallTimeoutMs = 300;
            
            try
            {
                using var cts = new CancellationTokenSource(overallTimeoutMs);
                
                // Log trigger information for debugging
                if (!string.IsNullOrEmpty(trigger))
                {
                    _logger?.LogEvent($"[H] Trigger={trigger}, Details={details}", "ClipboardWatcher");
                }
                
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
                
                // H: Apply 3-rule policy using source sensitivity + destination evidence
                FinalDecision finalDecision;
                
                if (!_lastCopyWasProtected)
                {
                    // Copy was UNPROTECTED → Allow everywhere
                    finalDecision = FinalDecision.Allow;
                }
                else
                {
                    // Copy was PROTECTED
                    if (evidence.Type == EvidenceType.PathProtected)
                    {
                        // Destination is protected → Allow
                        finalDecision = FinalDecision.Allow;
                    }
                    else if (evidence.Type == EvidenceType.BrowserFlag || evidence.Type == EvidenceType.PathUnprotected)
                    {
                        // Destination is browser or explicitly unprotected → Flag
                        finalDecision = FinalDecision.Flag;
                    }
                    else
                    {
                        // Unknown destination: defer to FG (filename) fallback.
                        finalDecision = (fgResult.fgDecision == FGDecision.AllowProtected)
                            ? FinalDecision.Allow
                            : FinalDecision.Flag;
                    }
                }
                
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
                    
                // Include last source path for debugging clipboard source resolution
                var sourceBit = string.IsNullOrWhiteSpace(_lastSourcePath)
                    ? ""
                    : $"\nLastSourcePath: {_lastSourcePath}";

                var fnBit = string.IsNullOrWhiteSpace(evidence.FallbackFilename)
                    ? ""
                    : $"\nFallbackFilename(E3): {evidence.FallbackFilename}";

                var msg =
                    $"[H/{evidence.Branch}{timingBit}] {fgResult.fgDebugInfo}\n" +
                    $"Source Protected: {_lastCopyWasProtected}{sourceBit}\n" +
                    $"Evidence: {evidence.Type} - {evidence.Reason}{pathBit}{fnBit}\n" +
                    $"FG Fallback: {fgResult.fgReason}\n" +
                    $"Final Decision: {finalResultText}";
                
                _logger?.LogEvent(msg.Replace('\n', ' '), "ClipboardWatcher");
                
                if (finalDecision == FinalDecision.Flag)
                {
                    _logger?.LogEvent($"[H] FLAGGED → undo + authorization dialog", "ClipboardWatcher");

                    // optional telemetry (no UI)
                    ClipboardViolationDetected?.Invoke(this, new ClipboardViolationEventArgs
                    {
                        SourceProcess = d.ExePath ?? "Unknown",
                        ProcessId = d.Pid,
                        ContentSummary = "Protected content paste attempt",
                        Timestamp = DateTime.Now,
                        VaultPath = _vaultPath,
                        AccessedFilePath = evidence.ResolvedPath,
                        OperationType = "Paste Operation"
                    });

                    HandlePasteFlagged(d, evidence);
                }
                else
                {
                    // ALLOW: no alerts/popups
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[H/E*] Error running parallel H/E: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
            }
        }


        // -------------------- Keyboard Hook Methods --------------------
        
        /// <summary>
        /// Installs the low-level keyboard hook for Print Screen key detection.
        /// </summary>
        private void InstallKeyboardHook()
        {
            if (_keyboardHookInstalled || _disposed)
            {
                _logger?.LogEvent($"[DEBUG] InstallKeyboardHook skipped: installed={_keyboardHookInstalled}, disposed={_disposed}", "ClipboardWatcher");
                return;
            }
                
            try
            {
                _logger?.LogEvent("[DEBUG] Attempting to install keyboard hook...", "ClipboardWatcher");
                
                // Fix #1: Use IntPtr.Zero for hMod parameter (recommended for low-level hooks)
                // This avoids module handle issues with 64-bit apps, single-file publishing, etc.
                _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, IntPtr.Zero, 0);
                
                if (_keyboardHook == IntPtr.Zero)
                {
                    int error = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"[DEBUG] Failed to install keyboard hook! Error: {error}", "ClipboardWatcher", LogLevel.Warning);
                }
                else
                {
                    _keyboardHookInstalled = true;
                    _logger?.LogEvent($"[DEBUG] Keyboard hook installed successfully! Handle: 0x{_keyboardHook.ToString("X")}", "ClipboardWatcher");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[DEBUG] Exception installing keyboard hook: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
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
            // Debug: Log hook callback entry (only occasionally to avoid spam)
            if (nCode >= 0)
            {
                var keyInfo = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                if (keyInfo.vkCode == VK_V || keyInfo.vkCode == VK_CONTROL)
                {
                    _logger?.LogEvent($"[DEBUG] Hook callback: nCode={nCode}, monitoring={_isMonitoring}, disposed={_disposed}, key={keyInfo.vkCode}", "ClipboardWatcher");
                }
            }
            
            if (nCode >= 0 && _isMonitoring && !_disposed)
            {
                try
                {
                    int msgType = wParam.ToInt32();
                    var keyInfo = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    
                    // Debug log for key presses (only for V key to avoid spam)
                    if (keyInfo.vkCode == VK_V)
                    {
                        _logger?.LogEvent($"[DEBUG] V key detected! msgType={msgType}, monitoring={_isMonitoring}, disposed={_disposed}", "ClipboardWatcher");
                    }
                    
                    // Update modifier state tracking for paste detection (Phase 1-A)
                    UpdateModifierState(msgType, (int)keyInfo.vkCode);
                    
                    // Process key down events
                    if (msgType == WM_KEYDOWN || msgType == WM_SYSKEYDOWN)
                    {
                        // Phase 1-A: Check for paste keyboard shortcuts
                        string pasteCombo = DetectPasteCombination((int)keyInfo.vkCode);
                        if (pasteCombo != null)
                        {
                            _logger?.LogEvent($"[DEBUG] Paste combination detected: {pasteCombo}", "ClipboardWatcher");
                            HandlePasteDetected("Keyboard", pasteCombo);
                        }
                        else if (keyInfo.vkCode == VK_V)
                        {
                            _logger?.LogEvent("[DEBUG] V key pressed but no paste combo detected", "ClipboardWatcher");
                        }
                        
                        // Check if Print Screen key was pressed
                        if (keyInfo.vkCode == VK_SNAPSHOT)
                        {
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
                            
                            // Fire screenshot attempt detected event
                            ScreenshotAttemptDetected?.Invoke(this, new ScreenshotAttemptEventArgs
                            {
                                AttemptType = "PrintScreen",
                                KeyPressed = "VK_SNAPSHOT",
                                AltPressed = altPressed,
                                ShiftPressed = shiftPressed,
                                Timestamp = DateTime.Now,
                                VaultPath = _vaultPath
                            });
                            
                            // Block the screenshot by not calling next hook
                            if (TryGetBoolSetting("BlockScreenshots", false))
                                return (IntPtr)1; // swallow
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error in keyboard hook callback: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                }
            }
            
            return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
        
        /// <summary>
        /// Update modifier key state tracking for paste detection
        /// </summary>
        private void UpdateModifierState(int msgType, int vkCode)
        {
            bool keyDown = (msgType == WM_KEYDOWN || msgType == WM_SYSKEYDOWN);
            
            switch (vkCode)
            {
                case VK_CONTROL:
                case VK_LCONTROL:
                case VK_RCONTROL:
                    _ctrlDown = keyDown;
                    break;
                    
                case VK_SHIFT:
                case VK_LSHIFT:
                case VK_RSHIFT:
                    _shiftDown = keyDown;
                    break;
                    
                case VK_MENU:
                case VK_LMENU:
                case VK_RMENU:
                    _altDown = keyDown;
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
        /// Now properly routes through unified handler to avoid duplicate pipeline execution.
        /// </summary>
        /// <param name="combination">The detected paste key combination</param>
        private void ShowPasteShortcutAlert(string combination)
        {
            // keep the telemetry, remove any UI
            _logger?.LogEvent($"[Phase 1-A] Paste keyboard shortcut detected: {combination}", "ClipboardWatcher");
            try
            {
                HandlePasteDetected("Keyboard", combination);
            }
            catch (Exception ctxEx)
            {
                _logger?.LogEvent($"[A] Error routing to unified handler: {ctxEx.Message}", "ClipboardWatcher", LogLevel.Warning);
            }
        }

        // -------------------- Helpers --------------------

        /// <summary>
        /// Safe helper to get boolean settings with fallback for missing properties.
        /// </summary>
        private bool TryGetBoolSetting(string settingName, bool defaultValue)
        {
            try
            {
                // Try to use reflection to get the property value if it exists
                var settingsType = _settingsManager.GetType();
                var property = settingsType.GetProperty(settingName);
                if (property != null && property.PropertyType == typeof(bool))
                {
                    return (bool)(property.GetValue(_settingsManager) ?? defaultValue);
                }
                return defaultValue;
            }
            catch
            {
                return defaultValue;
            }
        }

        private static string SafeGetPath(Process? p)
        {
            try { return p?.MainModule?.FileName ?? ""; } catch { return ""; }
        }

        private static bool IsBrowser(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            processName = processName.ToLowerInvariant();
            return processName is "chrome" or "msedge" or "brave" or "firefox" or "opera" or "iexplore";
        }

        private static bool IsOffice(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            processName = processName.ToLowerInvariant();
            return processName is "winword" or "excel" or "powerpnt" or "onenote" or "outlook";
        }

        private static void ShowWarning(string msg)
        {
            try { System.Windows.MessageBox.Show(msg, "Warning", MessageBoxButton.OK, MessageBoxImage.Warning); } catch { /* ignore */ }
        }

        private static void ShowBlocked(string msg)
        {
            try { System.Windows.MessageBox.Show(msg, "Blocked", MessageBoxButton.OK, MessageBoxImage.Stop); } catch { /* ignore */ }
        }

        private Process? TryGetClipboardOwnerProcess()
        {
            // Best-effort inference: current foreground window when update happened
            try
            {
                var hwnd = GetForegroundWindow();
                uint pid = 0;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pid != 0) return Process.GetProcessById((int)pid);
            }
            catch { /* ignore */ }
            return null;
        }

        // -------------------- Backup helper methods from ClipboardWatcher.cs.backup --------------------
        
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
                    _logger?.LogEvent($"Excluding development process from clipboard monitoring: {processPath}", "ClipboardWatcher");
                    return true;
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
        /// Determines the type of operation being performed based on clipboard content.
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
        /// </summary>
        /// <returns>Safe summary of clipboard content</returns>
        private async Task<string> GetClipboardContentSummaryAsync()
        {
            try
            {
                await Task.Delay(100); // Small delay to ensure clipboard is ready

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
        
        
        /// <summary>
        /// Adds a process to the list of authorized processes.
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

        // -------------------- Inner models / args (match your backup) --------------------

        private sealed record ClipboardSnapshot(string[] Formats, string? Text, string? PrimaryFilePath, Process? Source)
        {
            public string Describe() =>
                (Formats == null || Formats.Length == 0) ? "<empty>" :
                string.Join(",", Formats);

            public bool IsLikelySensitive(string vaultPath, TaktisLiteDLP.GitLikeBackupManager? backup)
            {
                // Enhanced detection logic using multiple sources of information
                
                // Method 1: Check if clipboard contains files from vault or protected locations
                if (!string.IsNullOrEmpty(PrimaryFilePath))
                {
                    // Direct vault path check
                    if (PrimaryFilePath.StartsWith(vaultPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                    
                    // Use backup manager to check if file is actually protected
                    if (backup?.IsFileProtected(PrimaryFilePath) == true)
                        return true;
                }
                
                // Method 2: Check source process information
                if (Source != null)
                {
                    try
                    {
                        // Check if source process window title contains vault file references
                        string windowTitle = Source.MainWindowTitle;
                        if (!string.IsNullOrEmpty(windowTitle))
                        {
                            // Check if window title contains vault folder name
                            string vaultFolderName = Path.GetFileName(vaultPath.TrimEnd('\\', '/'));
                            if (!string.IsNullOrEmpty(vaultFolderName) && 
                                windowTitle.Contains(vaultFolderName, StringComparison.OrdinalIgnoreCase))
                                return true;
                            
                            // Check if window title contains protected file names
                            if (backup != null)
                            {
                                var protectedFiles = backup.GetProtectedFiles();
                                foreach (var protectedFile in protectedFiles.Take(50)) // Limit for performance
                                {
                                    string fileName = Path.GetFileNameWithoutExtension(protectedFile);
                                    if (!string.IsNullOrEmpty(fileName) && 
                                        windowTitle.Contains(fileName, StringComparison.OrdinalIgnoreCase))
                                        return true;
                                }
                            }
                        }
                        
                        // Check if source process executable path is in/near vault
                        string processPath = Source.MainModule?.FileName ?? "";
                        if (!string.IsNullOrEmpty(processPath))
                        {
                            string processDir = Path.GetDirectoryName(processPath) ?? "";
                            if (processDir.StartsWith(vaultPath, StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    catch
                    {
                        // Ignore process access errors
                    }
                }
                
                // Method 3: Content-based heuristics (fallback)
                if (!string.IsNullOrEmpty(Text))
                {
                    // Check for sensitive content markers
                    var sensitiveMarkers = new[] { "CONFIDENTIAL", "SENSITIVE", "INTERNAL", "PROPRIETARY", "RESTRICTED" };
                    foreach (var marker in sensitiveMarkers)
                    {
                        if (Text.Contains(marker, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                    
                    // Check if text contains vault path references
                    if (Text.Contains(vaultPath, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                
                return false;
            }

            public static ClipboardSnapshot? TryRead(Logger log)
            {
                try
                {
                    var dataObj = System.Windows.Clipboard.GetDataObject();
                    if (dataObj == null) return new ClipboardSnapshot(Array.Empty<string>(), null, null, null);

                    var formats = dataObj.GetFormats();
                    string? text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;

                    string? primaryFile = null;
                    try
                    {
                        if (System.Windows.Clipboard.ContainsFileDropList())
                        {
                            var files = System.Windows.Clipboard.GetFileDropList();
                            if (files != null && files.Count > 0)
                                primaryFile = files[0];
                        }
                    }
                    catch { /* ignore */ }

                    return new ClipboardSnapshot(formats, text, primaryFile, null);
                }
                catch (Exception ex)
                {
                    log?.LogEvent($"Clipboard read failed: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                    return null;
                }
            }
        }

        private sealed class ContextSnapshot
        {
            public IntPtr Hwnd { get; set; }
            public uint Pid { get; set; }
            public string ExePath { get; set; } = "";
            public string ProcessName { get; set; } = "";
            public string? WindowTitle { get; set; }
            public string WindowClass { get; set; } = "";
            public DateTime Timestamp { get; set; }
        }

        private sealed class NormalizationResult
        {
            public bool IsBrowser { get; set; }
            public bool IsKnownComApp { get; set; }
            public string? TitleFilename { get; set; }
            public bool IsTitleUnsaved { get; set; }
        }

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
            public string Branch { get; init; } = "NONE";    // "E1", "E2", "E3", or "NONE"
            public string? ResolvedPath { get; init; }        // E2/E3 path (if any)
            public string? ProcessName { get; init; }         // e.g., "winword.exe"
            public string? SourceLabel { get; init; }         // e.g., "Word COM", "UIA Value"
            public string? FallbackFilename { get; init; }    // when UIA only yields a filename
        }

        private enum FinalDecision
        {
            Allow = 0,
            Flag = 1
        }

        private enum FGDecision { AllowProtected, FlagNotProtected, FlagNoFilename }

        private enum PolicyAction { Allow, Warn, Block }

        /// <summary>
        /// Async wrapper for BuildDestinationEvidence with cancellation token support.
        /// </summary>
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
        /// </summary>
        private async Task<(FGDecision fgDecision, string fgReason, string fgDebugInfo)> BuildFGDecisionAsync(ContextSnapshot d, NormalizationResult n, CancellationToken cancellationToken)
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return EvaluateFGDecision(d, n, null); // Initial FG without DE fallback
            }, cancellationToken);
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

                // E2: COM adapter path discovery for known COM apps
                if (n != null && n.IsKnownComApp && !string.IsNullOrWhiteSpace(d?.ExePath))
                {
                    var processPathLower = d.ExePath.ToLowerInvariant();
                    var procName = System.IO.Path.GetFileName(processPathLower);

                    if (TaktisLiteDLP.ComAdapters.ComAdapterRegistry.TryResolveWithTimeoutSTA(d.Pid, processPathLower, 120,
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
                    if (TaktisLiteDLP.Uia.UiaPathScraper.TryScrapeWithTimeout(d.Hwnd, 120, out var uiaPath, out var uiaFilename, out var uiaSrc))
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
        /// </summary>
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
            
            // Get debug information about the protected lists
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
            
            // Use single source of truth: _vaultFilenames from the cached vault index
            HashSet<string>? vaultFiles;
            lock (_vaultIndexLock) { vaultFiles = _vaultFilenames; }
            
            if (vaultFiles != null && vaultFiles.Contains(normalized))
                return (FGDecision.AllowProtected, "Matched protected filename");
            
            return (FGDecision.FlagNotProtected, "No match in protected index");
        }

        /// <summary>
        /// Creates timeout fallback evidence when DE task times out.
        /// </summary>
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
        private (FGDecision decision, string reason, string debugInfo) CreateTimeoutFGDecision(string reason)
        {
            return (FGDecision.FlagNoFilename, reason, "Timeout - no filename analysis completed");
        }


        /// <summary>
        /// Event handlers for GitLikeBackupManager events (invalidate protected index)
        /// </summary>
        private void OnProtectedListChanged(object? sender, TaktisLiteDLP.FileProtectionEventArgs e)
        {
            RebuildVaultFileIndexCache(); // rebuild fast lookup cache
            _logger?.LogEvent("[FG] Protected index invalidated: FileProtectionChanged.", "ClipboardWatcher");
        }
        
        private void OnBackupCommitCreated(object? sender, TaktisLiteDLP.BackupCommitEventArgs e)
        {
            RebuildVaultFileIndexCache(); // rebuild fast lookup cache
            _logger?.LogEvent("[FG] Protected index invalidated: CommitCreated.", "ClipboardWatcher");
        }
        
        /// <summary>
        /// Rebuild vault filename index for fast title matching
        /// </summary>
        private void RebuildVaultFileIndexCache()
        {
            try
            {
                lock (_vaultIndexLock)
                {
                    var files = _backupManager != null
                        ? _backupManager.GetProtectedFiles()
                        : Directory.EnumerateFiles(_vaultPath, "*", SearchOption.AllDirectories);

                    var nameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    
                    foreach (var relativeOrFullPath in files)
                    {
                        try
                        {
                            // Convert relative paths to full paths if needed
                            var fullPath = Path.IsPathRooted(relativeOrFullPath) 
                                ? relativeOrFullPath 
                                : Path.Combine(_vaultPath, relativeOrFullPath);
                                
                            var fileName = Path.GetFileName(fullPath)?.Trim();
                            if (!string.IsNullOrWhiteSpace(fileName))
                            {
                                nameSet.Add(fileName);
                                map[fileName] = fullPath; // last wins if duplicates, OK
                            }
                        }
                        catch
                        {
                            // Skip files that can't be processed
                        }
                    }
                    
                    _vaultFilenames = nameSet;
                    _vaultNameToFullPath = map;
                    
                    _logger?.LogEvent($"Vault index rebuilt: {nameSet.Count} files indexed for fast title matching", "ClipboardWatcher");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error rebuilding vault index: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Fast resolver with strict time budgets: COM → UIA → cached title match
        /// </summary>
        private string? ResolveSourcePath(uint pid, string exePath, IntPtr hwnd)
        {
            // MRU: if we resolved this process recently, reuse it (e.g., 800ms)
            if (_procPathCache.TryGetValue(pid, out var cached) &&
                (DateTime.UtcNow - cached.ts) < TimeSpan.FromMilliseconds(800))
            {
                return cached.path;
            }

            string? path = null;
            var procName = Path.GetFileName(exePath ?? "").ToLowerInvariant();

            // 1) COM (≤120ms) - only for supported apps
            if (_comSupportedExeNames.Contains(procName))
            {
                try
                {
                    if (ComAdapterRegistry.TryResolveWithTimeoutSTA(
                            pid, exePath?.ToLowerInvariant() ?? "", 120, out var comPath, out _)
                        && !string.IsNullOrWhiteSpace(comPath) && Path.IsPathRooted(comPath))
                    {
                        path = comPath;
                        _logger?.LogEvent($"[SRC] COM resolved: {Path.GetFileName(comPath)}", "ClipboardWatcher");
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"[SRC] COM resolution failed: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                }
            }

            // 2) UIA (≤80ms) - if COM failed
            if (path == null && hwnd != IntPtr.Zero)
            {
                try
                {
                    if (UiaPathScraper.TryScrapeWithTimeout(hwnd, 80, out var uiaPath, out _, out _)
                        && !string.IsNullOrWhiteSpace(uiaPath) && Path.IsPathRooted(uiaPath))
                    {
                        path = uiaPath;
                        _logger?.LogEvent($"[SRC] UIA resolved: {Path.GetFileName(uiaPath)}", "ClipboardWatcher");
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"[SRC] UIA resolution failed: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                }
            }

            // 3) Title match against cached vault names (≤5ms)
            if (path == null)
            {
                try
                {
                    using var proc = Process.GetProcessById(unchecked((int)pid));
                    var title = proc.MainWindowTitle;
                    if (!string.IsNullOrWhiteSpace(title))
                    {
                        HashSet<string>? names; 
                        Dictionary<string, string>? map;
                        lock (_vaultIndexLock) 
                        { 
                            names = _vaultFilenames; 
                            map = _vaultNameToFullPath; 
                        }

                        if (names != null && map != null)
                        {
                            // Fast path: exact filename with extension first
                            foreach (var name in names)
                            {
                                if (title.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    path = map[name];
                                    _logger?.LogEvent($"[SRC] Title match resolved: {name} → {Path.GetFileName(path)}", "ClipboardWatcher");
                                    break;
                                }
                            }
                        }
                        
                        if (path == null)
                        {
                            _logger?.LogEvent($"[SRC] Title match failed for: '{title}'", "ClipboardWatcher");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"[SRC] Title match failed: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                }
            }

            // Cache & return
            _procPathCache[pid] = (path ?? "", DateTime.UtcNow);
            
            if (path != null)
            {
                _logger?.LogEvent($"[SRC] Final resolved path: {path}", "ClipboardWatcher");
            }
            else
            {
                _logger?.LogEvent($"[SRC] No path resolved for {procName} (pid={pid})", "ClipboardWatcher", LogLevel.Warning);
            }
            
            return path;
        }
        
        /// <summary>
        /// Helper method to check if path is under protected vault root using normalized comparison
        /// </summary>
        private bool IsUnderProtectedRoot(string anyPath)
        {
            if (string.IsNullOrWhiteSpace(anyPath) || string.IsNullOrWhiteSpace(_vaultPath))
                return false;
                
            try
            {
                string normVault = NormalizeDirectoryPath(_vaultPath);
                string normFile = NormalizePath(anyPath);
                return IsPathUnderDirectory(normFile, normVault);
            }
            catch
            {
                return false;
            }
        }

        // -------------------- Helper methods from backup for N,D,E,F,G,H pipeline --------------------

        /// <summary>
        /// Known browser executables for fast detection
        /// </summary>
        private static bool IsKnownBrowserExe(string exeName)
        {
            return TaktisLiteDLP.ProgramScanner.BrowserExeNames.Contains(exeName);
        }


        /// <summary>
        /// Localized "unsaved/untitled" tokens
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

        // -------------------- Free Period Management --------------------

        /// <summary>
        /// TTL (pull from settings; fallback 15s)
        /// </summary>
        private TimeSpan FreePeriodTtl =>
            TimeSpan.FromSeconds(Math.Max(0, GetIntSetting("ClipboardFreePeriodSeconds", 15)));
        
        /// <summary>
        /// Paste commit delay - time to wait for app to process paste before sending undo
        /// </summary>
        private int PasteCommitDelayMs => GetIntSetting("PasteCommitDelayMs", 80);

        private int GetIntSetting(string name, int @default)
        {
            try
            {
                var p = _settingsManager?.GetType().GetProperty(name);
                if (p != null && p.PropertyType == typeof(int))
                    return (int)(p.GetValue(_settingsManager) ?? @default);
            }
            catch { }
            return @default;
        }

        private void BeginFreePeriod()
        {
            FreeUntilUtc = DateTime.UtcNow + FreePeriodTtl;
            _logger?.LogEvent($"[H] Free period started for {FreePeriodTtl.TotalSeconds:N0}s (global)", "ClipboardWatcher");
        }

        // -------------------- SendInput Helpers --------------------

        private static ushort ToScan(int vk) => (ushort)MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC);
        
        private static INPUT DownScan(int vk) => new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ToScan(vk), dwFlags = KEYEVENTF_SCANCODE } }
        };
        
        private static INPUT UpScan(int vk) => new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ToScan(vk), dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP } }
        };
        
        private static INPUT DownVk(int vk) => new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = 0, dwFlags = 0 } }
        };
        
        private static INPUT UpVk(int vk) => new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = (ushort)vk, wScan = 0, dwFlags = KEYEVENTF_KEYUP } }
        };

        private void SendCtrlZ()
        {
            var inputs = new[] { DownScan(VK_CONTROL), DownScan(VK_Z), UpScan(VK_Z), UpScan(VK_CONTROL) };
            var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
            if (sent != inputs.Length)
                _logger?.LogEvent($"[H] SendCtrlZ: SendInput sent {sent}/{inputs.Length}", "ClipboardWatcher", LogLevel.Warning);
        }
        
        /// <summary>
        /// Sends Ctrl+Z on UI thread for reliable input injection
        /// </summary>
        private async Task SendCtrlZOnUiAsync()
        {
            if (System.Windows.Application.Current != null)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {

                    // Try VK path
                    var vkInputs = new[] { DownVk(VK_CONTROL), DownVk(VK_Z), UpVk(VK_Z), UpVk(VK_CONTROL) };
                    var sentVk = SendInput((uint)vkInputs.Length, vkInputs, Marshal.SizeOf<INPUT>());
                    if (sentVk != vkInputs.Length)
                    {
                        var err = Marshal.GetLastWin32Error();
                        _logger?.LogEvent($"[H] Undo (VK) SendInput sent {sentVk}/{vkInputs.Length} lastError={err}", "ClipboardWatcher", LogLevel.Warning);
                    }
                    else
                    {
                        _logger?.LogEvent($"[H] Undo (VK) SendInput sent {sentVk}/{vkInputs.Length}", "ClipboardWatcher", LogLevel.Info);
                    }

                    // Try SCANCODE path as well (gives you two data points)
                    var scInputs = new[] { DownScan(VK_CONTROL), DownScan(VK_Z), UpScan(VK_Z), UpScan(VK_CONTROL) };
                    var sentSc = SendInput((uint)scInputs.Length, scInputs, Marshal.SizeOf<INPUT>());
                    if (sentSc != scInputs.Length)
                    {
                        var err = Marshal.GetLastWin32Error();
                        _logger?.LogEvent($"[H] Undo (SCAN) SendInput sent {sentSc}/{scInputs.Length} lastError={err}", "ClipboardWatcher", LogLevel.Warning);
                    }
                    else
                    {
                        _logger?.LogEvent($"[H] Undo (SCAN) SendInput sent {sentSc}/{scInputs.Length}", "ClipboardWatcher", LogLevel.Info);
                    }
                });
            }
            else
            {
                // Non-WPF fallback

                var vkInputs = new[] { DownVk(VK_CONTROL), DownVk(VK_Z), UpVk(VK_Z), UpVk(VK_CONTROL) };
                var sentVk = SendInput((uint)vkInputs.Length, vkInputs, Marshal.SizeOf<INPUT>());
                if (sentVk != vkInputs.Length)
                {
                    var err = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"[H] Undo (VK/NON-WPF) {sentVk}/{vkInputs.Length} lastError={err}", "ClipboardWatcher", LogLevel.Warning);
                }
                else
                {
                    _logger?.LogEvent($"[H] Undo (VK/NON-WPF) {sentVk}/{vkInputs.Length}", "ClipboardWatcher", LogLevel.Info);
                }

                var scInputs = new[] { DownScan(VK_CONTROL), DownScan(VK_Z), UpScan(VK_Z), UpScan(VK_CONTROL) };
                var sentSc = SendInput((uint)scInputs.Length, scInputs, Marshal.SizeOf<INPUT>());
                if (sentSc != scInputs.Length)
                {
                    var err = Marshal.GetLastWin32Error();
                    _logger?.LogEvent($"[H] Undo (SCAN/NON-WPF) {sentSc}/{scInputs.Length} lastError={err}", "ClipboardWatcher", LogLevel.Warning);
                }
                else
                {
                    _logger?.LogEvent($"[H] Undo (SCAN/NON-WPF) {sentSc}/{scInputs.Length}", "ClipboardWatcher", LogLevel.Info);
                }
            }
        }

        private void TryRefocusTargetWindow(ContextSnapshot d)
        {
            try 
            { 
                if (d?.Hwnd != IntPtr.Zero) 
                    SetForegroundWindow(d.Hwnd); 
            } 
            catch { }
        }
        
        /// <summary>
        /// Thread-safe clipboard clear that ensures STA execution
        /// </summary>
        private void ClipboardClearStaSafe()
        {
            try
            {
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() => System.Windows.Forms.Clipboard.Clear());
                }
                else
                {
                    var t = new Thread(() => System.Windows.Forms.Clipboard.Clear());
                    t.SetApartmentState(ApartmentState.STA);
                    t.Start();
                    t.Join(1000); // 1s max wait
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Failed to clear clipboard: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
            }
        }
        
        /// <summary>
        /// Helper to prepare a WPF dialog on top without activation (does not show the window)
        /// </summary>
        private void PrepareWindowTopMostNoActivate(Window w, IntPtr ownerHwnd)
        {
            // ❌ REMOVED: Don't set WPF Owner to external process HWND
            // This is the source of close-time crashes on some systems
            // if (ownerHwnd != IntPtr.Zero)
            // {
            //     try { new System.Windows.Interop.WindowInteropHelper(w).Owner = ownerHwnd; } catch { }
            // }

            w.Topmost = true;
            w.ShowActivated = false;
            w.ShowInTaskbar = false;

            w.SourceInitialized += (s, e) =>
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
                if (hwnd != IntPtr.Zero)
                {
                    // Position window as topmost without activation
                    SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                }
            };
        }

        // -------------------- Flagged Paste Handling --------------------

        private void HandlePasteFlagged(ContextSnapshot context, DecisionEvidence evidence)
        {
            // Fire-and-forget call to async handler to avoid blocking the HE pipeline
            _ = Task.Run(() => HandlePasteFlaggedAsync(context, evidence));
        }

        private async Task HandlePasteFlaggedAsync(ContextSnapshot context, DecisionEvidence evidence)
        {
            try
            {
                int preUndoDelayMs = PasteCommitDelayMs;           // NEW small delay
                int graceDelayMs   = GetIntSetting("PasteUndoGraceDelayMs", 150);

                // 1) Refocus with retry
                await RefocusTargetWindowWithRetryAsync(context, maxRetries: 3, delayMs: 50);

                // 1.5) Wait for paste to fully land
                await Task.Delay(preUndoDelayMs);

                // 2) Undo on UI thread
                await SendCtrlZOnUiAsync();
                _logger?.LogEvent($"[H] Undo sent (Ctrl+Z) for flagged paste: proc={context.ProcessName}, pid={context.Pid}", "ClipboardWatcher");

                // 3) Give the target app time to process Undo
                await Task.Delay(graceDelayMs);
                _logger?.LogEvent($"[H] Grace delay completed ({graceDelayMs}ms)", "ClipboardWatcher");

                // 4) Show the auth dialog (synchronous, on UI thread with ShutdownMode protection)
                ClipboardAuthorizationResult result = ShowAuthorizationDialog(context);

                // 5) Handle decision
                HandleAuthorizationResult(result);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[H] Error handling flagged paste: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                ClipboardClearStaSafe();
            }
        }

        /// <summary>
        /// Attempts to refocus the target window with retry logic
        /// </summary>
        private async Task RefocusTargetWindowWithRetryAsync(ContextSnapshot context, int maxRetries = 3, int delayMs = 50)
        {
            if (context?.Hwnd == IntPtr.Zero)
                return;

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                try
                {
                    SetForegroundWindow(context.Hwnd);
                    
                    // Check if refocus was successful
                    var currentForeground = GetForegroundWindow();
                    if (currentForeground == context.Hwnd)
                    {
                        _logger?.LogEvent($"[H] Target window refocused successfully (attempt {attempt})", "ClipboardWatcher");
                        return;
                    }
                    
                    if (attempt < maxRetries)
                    {
                        _logger?.LogEvent($"[H] Refocus attempt {attempt} failed, retrying after {delayMs}ms", "ClipboardWatcher", LogLevel.Warning);
                        await Task.Delay(delayMs);
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"[H] Refocus attempt {attempt} exception: {ex.Message}", "ClipboardWatcher", LogLevel.Warning);
                    if (attempt < maxRetries)
                        await Task.Delay(delayMs);
                }
            }
            
            _logger?.LogEvent($"[H] Failed to refocus target window after {maxRetries} attempts", "ClipboardWatcher", LogLevel.Warning);
        }

        /// <summary>
        /// Shows the authorization dialog synchronously on the UI thread.
        /// Falls back to spinning an STA thread if there is no WPF Application.
        /// </summary>
        private ClipboardAuthorizationResult ShowAuthorizationDialog(ContextSnapshot context)
        {
            try
            {
                // Prefer the WPF UI thread if available
                if (System.Windows.Application.Current != null)
                {
                    return System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        return ClipboardAuthorizationDialogHost.Show(
                            context.ExePath ?? "Unknown Process",
                            context.Pid,
                            "Paste Operation",
                            System.Windows.Application.Current.MainWindow   // same owner strategy as drag detector
                        );
                    });
                }

                // Fallback: create a temporary STA thread to host the dialog
                ClipboardAuthorizationResult result = ClipboardAuthorizationResult.Deny;
                var t = new Thread(() =>
                {
                    try
                    {
                        result = ClipboardAuthorizationDialogHost.Show(
                            context.ExePath ?? "Unknown Process",
                            context.Pid,
                            "Paste Operation",
                            owner: null
                        );
                    }
                    catch { result = ClipboardAuthorizationResult.Deny; }
                });

                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                t.Join(); // block until the dialog returns
                return result;
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"[H] Error showing authorization dialog: {ex.Message}", "ClipboardWatcher", LogLevel.Error);
                return ClipboardAuthorizationResult.Deny;
            }
        }


        private void HandleAuthorizationResult(ClipboardAuthorizationResult result)
        {
            switch (result)
            {
                case ClipboardAuthorizationResult.AllowOnce:
                case ClipboardAuthorizationResult.AllowTemporarily:
                    // Start global free period; user will paste again manually
                    BeginFreePeriod();
                    _logger?.LogEvent("[H] Authorization granted (no replay). User can paste again within free period.", "ClipboardWatcher");
                    break;

                case ClipboardAuthorizationResult.Deny:
                default:
                    // Keep the undo; clear clipboard to avoid leakage
                    ClipboardClearStaSafe();
                    _logger?.LogEvent("[H] Authorization denied; clipboard cleared.", "ClipboardWatcher");
                    break;
            }
        }

        

        /// <summary>
        /// F — Extract filename from N (NormalizationResult)
        /// </summary>
        private string? ExtractFilenameFromNormalization(NormalizationResult n)
        {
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
        /// REMOVED: ShowAlert method eliminated to keep UI clean. Only authorization dialog remains.
        /// All debug information now flows through logging only.
        /// </summary>

        // -------------------- Additional Methods for Backward Compatibility --------------------

        /// <summary>
        /// Removes a process from the authorized list.
        /// </summary>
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
        /// Sets the backup manager for filename-based protection (for backward compatibility).
        /// </summary>
        public void SetBackupManager(TaktisLiteDLP.GitLikeBackupManager? backupManager)
        {
            _backupManager = backupManager;
            _logger?.LogEvent($"SetBackupManager called: {(backupManager != null ? "set" : "cleared")}", "ClipboardWatcher");
        }
    }

    // -------------------- Event arg types (same names/properties as your backup) --------------------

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

    public class ScreenshotAttemptEventArgs : EventArgs
    {
        public string AttemptType { get; set; } = null!;
        public string KeyPressed { get; set; } = null!;
        public bool AltPressed { get; set; }
        public bool ShiftPressed { get; set; }
        public DateTime Timestamp { get; set; }
        public string VaultPath { get; set; } = null!;
    }

    public class PasteDetectedEventArgs : EventArgs
    {
        public DateTime Timestamp { get; set; }
        public string ControlType { get; set; } = "";
        public string ControlName { get; set; } = "";
        public string ControlId { get; set; } = "";
        public string Accelerator { get; set; } = "";
    }
}
