using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Monitors for native file picker dialogs from browsers and provides upload authorization.
    /// Uses UIAutomation and WinEvents to detect Common Item Dialog (IFileDialog) instances.
    /// </summary>
    public class UploadDialogMonitor : IDisposable
    {
        #region Win32 API Declarations
        
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, 
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
            
        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
        
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
        
        [DllImport("user32.dll")]
        private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder lpString, int nMaxCount);
        
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        
        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
        
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
        
        [DllImport("user32.dll")]
        private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);
        
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);
        
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }
        
        // WinEvent constants
        private const uint EVENT_OBJECT_CREATE = 0x8000;
        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_OBJECT_DESTROY = 0x8001;
        private const uint EVENT_SYSTEM_DIALOGSTART = 0x0010;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        
        // WinEvent hook flags
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint WINEVENT_SKIPOWNTHREAD = 0x0001;
        
        // GetAncestor flags
        private const uint GA_ROOT = 2;
        
        // GetWindow flags
        private const uint GW_OWNER = 4;
        
        // GetWindowLongPtr constants
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_DLGMODALFRAME = 0x00000001L;
        
        // Object/Child constants for filtering
        private const int OBJID_WINDOW = unchecked((int)0xFFFFFFFC); // -4
        private const int CHILDID_SELF = 0;
        
        // Window message constants
        private const uint WM_CLOSE = 0x0010;
        private const uint WM_SYSCOMMAND = 0x0112;
        private const uint SC_CLOSE = 0xF060;
        
        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
            
        #endregion
        
        #region Private Fields
        
        private IntPtr _winEventHookShow;
        private IntPtr _winEventHookDialogStart;
        private IntPtr _winEventHookCreate;
        private WinEventDelegate _winEventDelegate;
        private readonly HashSet<string> _browserProcessNames;
        private DateTime _authorizationExpiresAt = DateTime.MinValue;
        private readonly object _authorizationLock = new object();
        private readonly TimeSpan _authorizationDuration = TimeSpan.FromSeconds(20);
        private volatile bool _disposed = false;
        private readonly Dispatcher _uiDispatcher;
        
        // STA thread for UIAutomation work
        private Thread _staThread;
        private readonly BlockingCollection<IntPtr> _uiaWorkQueue = new BlockingCollection<IntPtr>();
        private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        
        // Debouncing for dialog detection - now includes event type to allow different events for same HWND
        private readonly Dictionary<(IntPtr hwnd, uint evt), DateTime> _recentDialogs = new Dictionary<(IntPtr, uint), DateTime>();
        private readonly object _debouncelock = new object();
        private readonly TimeSpan _debounceInterval = TimeSpan.FromMilliseconds(300);
        
        // Event logging
        private Action<string, string, LogLevel> _logger;
        
        #endregion
        
        #region Constructor and Initialization
        
        /// <summary>
        /// Initializes a new instance of the UploadDialogMonitor
        /// </summary>
        /// <param name="logger">Logger function for diagnostic messages</param>
        /// <param name="uiDispatcher">UI dispatcher to use for showing dialogs (if null, will try to get from Application.Current)</param>
        public UploadDialogMonitor(Action<string, string, LogLevel> logger = null, Dispatcher uiDispatcher = null)
        {
            _logger = logger ?? ((msg, source, level) => { }); // Default no-op logger
            
            // Use provided dispatcher, or try Application.Current, but throw if neither available
            _uiDispatcher = uiDispatcher ?? Application.Current?.Dispatcher;
            if (_uiDispatcher == null)
                throw new InvalidOperationException("No UI dispatcher available. UploadDialogMonitor must be constructed with a valid UI dispatcher or from the UI thread.");
            
            // Initialize browser process names to monitor
            _browserProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "chrome",
                "msedge", 
                "firefox",
                "opera",
                "safari",
                "brave",
                "vivaldi",
                "iexplore"
            };
            
            _logger("UploadDialogMonitor initialized", nameof(UploadDialogMonitor), LogLevel.Info);
        }
        
        /// <summary>
        /// Starts monitoring for file upload dialogs
        /// </summary>
        public void StartMonitoring()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(UploadDialogMonitor));
                
            try
            {
                // Start the STA thread for UIAutomation work
                StartStaWorkerThread();
                
                // Set up WinEvent hooks for dialog detection
                _winEventDelegate = new WinEventDelegate(WinEventProc);
                
                // Remove WINEVENT_SKIPOWNPROCESS flag to capture all dialog events
                // Hook EVENT_OBJECT_SHOW for window show events
                _winEventHookShow = SetWinEventHook(
                    EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNTHREAD);
                    
                // Hook EVENT_SYSTEM_DIALOGSTART for dialog start events
                _winEventHookDialogStart = SetWinEventHook(
                    EVENT_SYSTEM_DIALOGSTART, EVENT_SYSTEM_DIALOGSTART,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNTHREAD);
                    
                // Hook EVENT_OBJECT_CREATE for dialogs that create and immediately show
                _winEventHookCreate = SetWinEventHook(
                    EVENT_OBJECT_CREATE, EVENT_OBJECT_CREATE,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNTHREAD);
                    
                if (_winEventHookShow == IntPtr.Zero || _winEventHookDialogStart == IntPtr.Zero || _winEventHookCreate == IntPtr.Zero)
                {
                    _logger("Failed to set up WinEvent hooks", nameof(UploadDialogMonitor), LogLevel.Error);
                    return;
                }
                
                _logger("Upload dialog monitoring started successfully", nameof(UploadDialogMonitor), LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger($"Error starting upload dialog monitoring: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Stops monitoring for file upload dialogs
        /// </summary>
        public void StopMonitoring()
        {
            try
            {
                // Stop the WinEvent hooks
                if (_winEventHookShow != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookShow);
                    _winEventHookShow = IntPtr.Zero;
                }
                
                if (_winEventHookDialogStart != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookDialogStart);
                    _winEventHookDialogStart = IntPtr.Zero;
                }
                
                if (_winEventHookCreate != IntPtr.Zero)
                {
                    UnhookWinEvent(_winEventHookCreate);
                    _winEventHookCreate = IntPtr.Zero;
                }
                
                _logger("WinEvent hooks removed", nameof(UploadDialogMonitor), LogLevel.Info);
                
                // Stop the STA worker thread
                try
                {
                    _cancellationTokenSource?.Cancel();
                    _uiaWorkQueue?.CompleteAdding();
                    
                    if (_staThread != null && _staThread.IsAlive)
                    {
                        if (!_staThread.Join(5000)) // Wait 5 seconds
                        {
                            _logger("STA worker thread did not stop gracefully", nameof(UploadDialogMonitor), LogLevel.Warning);
                        }
                        else
                        {
                            _logger("STA worker thread stopped gracefully", nameof(UploadDialogMonitor), LogLevel.Info);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger($"Error stopping STA worker thread: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Warning);
                }
                
                _logger("Upload dialog monitoring stopped", nameof(UploadDialogMonitor), LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger($"Error stopping upload dialog monitoring: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }
        
        #endregion
        
        #region Public Methods
        
        /// <summary>
        /// Authorizes upload attempts for the next 20 seconds.
        /// During this time window, file upload dialogs will be allowed to proceed normally.
        /// </summary>
        public void AuthorizeNextUpload()
        {
            lock (_authorizationLock)
            {
                _authorizationExpiresAt = DateTime.Now.Add(_authorizationDuration);
                _logger($"Upload authorized until {_authorizationExpiresAt:HH:mm:ss} (for {_authorizationDuration.TotalSeconds} seconds)", nameof(UploadDialogMonitor), LogLevel.Info);
            }
        }
        
        /// <summary>
        /// Checks if uploads are currently authorized.
        /// Returns true if we are still within the authorization time window.
        /// </summary>
        /// <returns>True if upload is authorized, false otherwise</returns>
        public bool IsUploadAuthorized()
        {
            lock (_authorizationLock)
            {
                bool isAuthorized = DateTime.Now < _authorizationExpiresAt;
                if (isAuthorized)
                {
                    var remainingTime = _authorizationExpiresAt - DateTime.Now;
                    _logger($"Upload authorized - remaining time: {remainingTime.TotalSeconds:F1} seconds", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                else
                {
                    _logger("Upload not authorized - authorization window has expired", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                return isAuthorized;
            }
        }
        
        #endregion
        
        #region Private Methods
        
        /// <summary>
        /// WinEvent callback procedure for detecting dialogs
        /// </summary>
        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd, 
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            if (_disposed || hwnd == IntPtr.Zero) return;

            bool isSystem = (eventType == EVENT_SYSTEM_DIALOGSTART);
            bool isObject = (eventType == EVENT_OBJECT_SHOW || eventType == EVENT_OBJECT_CREATE);

            // Add temporary logging to debug event detection
            _logger($"WinEvent: type=0x{eventType:X}, hwnd=0x{hwnd:X}, idObject={idObject}, idChild={idChild}", 
                   nameof(UploadDialogMonitor), LogLevel.Info);

            // Chrome uses custom object IDs for its dialogs, so we need to be more lenient
            // Only filter out clearly irrelevant events
            if (isObject)
            {
                // Chrome dialogs often have high positive idObject values
                // Only skip if idChild is not CHILDID_SELF (0)
                if (idChild != CHILDID_SELF) return;
            }
            else if (!isSystem)
            {
                return; // we only care about dialog start and object show/create
            }

            try
            {
                // For SYSTEM_* events, hwnd is already the dialog; for OBJECT_* normalize to top-level
                IntPtr topWindow = isSystem ? hwnd : GetAncestor(hwnd, GA_ROOT);
                if (topWindow == IntPtr.Zero) topWindow = hwnd;

                // Only require visibility for OBJECT_* (SHOW). At DIALOGSTART it may not be visible yet.
                if (isObject && !IsWindowVisible(topWindow)) return;

                // Debounce key SHOULD include event type, so SHOW after DIALOGSTART is not suppressed.
                if (!ShouldProcessWindow(topWindow, eventType)) return;

                if (!_uiaWorkQueue.IsAddingCompleted)
                {
                    _uiaWorkQueue.TryAdd(topWindow, 100);
                }
            }
            catch (Exception ex)
            {
                _logger($"Error in WinEvent callback: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }
        
        
        /// <summary>
        /// Shows the authorization dialog to the user
        /// </summary>
        private void ShowAuthorizationDialog(string browserName)
        {
            try
            {
                var result = UnauthorizedFileUploadDialog.ShowUploadAuthorizationDialog(browserName);
                
                if (result == UploadAuthorizationResult.Authorize)
                {
                    // User authorized the upload - allow next attempt
                    AuthorizeNextUpload();
                    _logger($"User authorized upload for {browserName}", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                else
                {
                    _logger($"User denied upload for {browserName}", nameof(UploadDialogMonitor), LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _logger($"Error showing authorization dialog: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }

        /// <summary>
        /// Starts the dedicated STA worker thread for UIAutomation operations with proper message pump
        /// </summary>
        private void StartStaWorkerThread()
        {
            _staThread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                _logger("STA worker thread started for UIAutomation with message pump", nameof(UploadDialogMonitor), LogLevel.Info);

                // Start queue processing on the dispatcher
                Task.Run(() =>
                {
                    try
                    {
                        foreach (var hwnd in _uiaWorkQueue.GetConsumingEnumerable(_cancellationTokenSource.Token))
                        {
                            if (_disposed) break;
                            
                            // Marshal UIAutomation work to the STA dispatcher
                            dispatcher.Invoke(() =>
                            {
                                try
                                {
                                    CheckPotentialFileDialogOnStaThread(hwnd);
                                }
                                catch (Exception ex)
                                {
                                    _logger($"Error processing window in STA thread: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
                                }
                            });
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected when shutting down
                    }
                    catch (Exception ex)
                    {
                        _logger($"Error in STA worker queue processing: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
                    }
                    finally
                    {
                        // Shutdown the dispatcher when queue processing is done
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                    }
                });

                // Run the message pump
                Dispatcher.Run();
                _logger("STA worker thread stopped", nameof(UploadDialogMonitor), LogLevel.Info);
            })
            {
                IsBackground = true,
                Name = "UploadDialogMonitor_STA_Worker"
            };
            
            _staThread.SetApartmentState(ApartmentState.STA);
            _staThread.Start();
        }

        /// <summary>
        /// Checks if a window should be processed (applies debouncing with event type)
        /// </summary>
        private bool ShouldProcessWindow(IntPtr hwnd, uint evt)
        {
            lock (_debouncelock)
            {
                var key = (hwnd, evt);
                var now = DateTime.Now;
                
                // Clean up old entries
                var toRemove = new List<(IntPtr, uint)>();
                foreach (var kvp in _recentDialogs)
                {
                    if (now - kvp.Value > _debounceInterval)
                    {
                        toRemove.Add(kvp.Key);
                    }
                }
                
                foreach (var k in toRemove)
                {
                    _recentDialogs.Remove(k);
                }
                
                // Check if this window+event combination was recently processed
                if (_recentDialogs.ContainsKey(key))
                {
                    return false; // Skip - already processed recently
                }
                
                // Mark this window+event as recently processed
                _recentDialogs[key] = now;
                return true;
            }
        }

        /// <summary>
        /// Processes a window handle on the STA thread for UIAutomation operations
        /// </summary>
        private void CheckPotentialFileDialogOnStaThread(IntPtr hwnd)
        {
            try
            {
                if (!IsWindow(hwnd))
                    return;
                    
                // Get the process that owns this window
                uint processId;
                GetWindowThreadProcessId(hwnd, out processId);
                
                // Get process information
                Process process;
                try
                {
                    process = Process.GetProcessById((int)processId);
                }
                catch
                {
                    return; // Process might have exited
                }
                
                string processName = Path.GetFileNameWithoutExtension(process.ProcessName).ToLowerInvariant();
                
                // Get window class name to help identify dialog type
                var classNameBuilder = new System.Text.StringBuilder(256);
                GetClassName(hwnd, classNameBuilder, classNameBuilder.Capacity);
                string className = classNameBuilder.ToString();
                
                _logger($"Window class: {className}, Process: {processName}", nameof(UploadDialogMonitor), LogLevel.Info);
                
                // Check if this is a browser process
                if (!_browserProcessNames.Contains(processName))
                    return;
                    
                // Get window title first for logging
                var titleBuilder = new System.Text.StringBuilder(256);
                GetWindowText(hwnd, titleBuilder, titleBuilder.Capacity);
                string title = titleBuilder.ToString();
                string titleLower = title.ToLowerInvariant();
                
                _logger($"Checking window - Title: '{title}', Class: '{className}'", nameof(UploadDialogMonitor), LogLevel.Info);
                
                // Check if this is a standard Windows file dialog (#32770)
                bool isStandardDialog = className == "#32770";
                
                // For standard dialogs, check if title matches file dialog patterns
                if (isStandardDialog)
                {
                    // Common file dialog title patterns
                    if (titleLower.Contains("open") || titleLower.Contains("upload") || 
                        titleLower.Contains("choose") || titleLower.Contains("select") || 
                        titleLower.Contains("file") || titleLower.Contains("browse") ||
                        titleLower.Contains("pick") || title == "")
                    {
                        _logger($"Standard file dialog detected based on title", nameof(UploadDialogMonitor), LogLevel.Info);
                    }
                    else
                    {
                        _logger($"Standard dialog but title doesn't match file dialog patterns - checking anyway", nameof(UploadDialogMonitor), LogLevel.Info);
                    }
                }
                else
                {
                    _logger($"Non-standard dialog class {className} - will check with UIAutomation", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                    
                _logger($"Potential dialog from browser: {processName} (PID: {processId}, HWND: 0x{hwnd:X})", nameof(UploadDialogMonitor), LogLevel.Info);
                
                // Use improved UIAutomation to check if this is a file dialog with retry
                if (IsFileDialogImprovedWithRetry(hwnd))
                {
                    _logger($"File dialog confirmed from browser: {processName}", nameof(UploadDialogMonitor), LogLevel.Info);
                    
                    // Check if upload is authorized using timer-based approach
                    bool isAuthorized = IsUploadAuthorized();
                    
                    if (isAuthorized)
                    {
                        // Upload is authorized - allow the dialog to proceed
                        _logger($"Allowing authorized file dialog from {processName}", nameof(UploadDialogMonitor), LogLevel.Info);
                        return;
                    }
                    
                    // Upload not authorized - close dialog and show authorization prompt
                    _logger($"Blocking unauthorized file dialog from {processName}", nameof(UploadDialogMonitor), LogLevel.Warning);
                    
                    // Close the file dialog immediately with proper method
                    CloseDialogImproved(hwnd);
                    
                    // Show authorization dialog on UI thread
                    _uiDispatcher.BeginInvoke(new Action(() => ShowAuthorizationDialog(processName)));
                }
            }
            catch (Exception ex)
            {
                _logger($"Error checking potential file dialog on STA thread: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }

        /// <summary>
        /// Three-tier file dialog detection system for improved accuracy
        /// Tier 1: Quick Win32 checks and disqualifiers
        /// Tier 2: UIAutomation pattern analysis  
        /// Tier 3: Windows dialog style verification
        /// </summary>
        private bool IsFileDialogImprovedWithRetry(IntPtr hwnd, int attempts = 3, int delayMs = 120)
        {
            uint processId;
            GetWindowThreadProcessId(hwnd, out processId);
            
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    // TIER 1: Quick disqualifiers and cheap checks
                    var element = AutomationElement.FromHandle(hwnd);
                    if (element == null)
                    {
                        if (i < attempts - 1) { Thread.Sleep(delayMs); continue; }
                        return false;
                    }

                    if (element.Current.ControlType != ControlType.Window)
                    {
                        if (i < attempts - 1) { Thread.Sleep(delayMs); continue; }
                        return false;
                    }

                    // Quick check: Is this likely a browser top window?
                    if (IsLikelyBrowserTop(element))
                    {
                        _logger($"Window identified as browser top window - skipping", nameof(UploadDialogMonitor), LogLevel.Info);
                        return false;
                    }

                    // TIER 2: UIAutomation pattern analysis for Common Item Dialog
                    int uiaScore = AnalyzeFileDialogPatterns(element);
                    _logger($"UIAutomation pattern score: {uiaScore}/10 (attempt {i + 1}/{attempts})", nameof(UploadDialogMonitor), LogLevel.Info);

                    // TIER 3: Windows dialog style verification
                    int dialogScore = VerifyDialogCharacteristics(hwnd, processId);
                    _logger($"Dialog characteristics score: {dialogScore}/5 (attempt {i + 1}/{attempts})", nameof(UploadDialogMonitor), LogLevel.Info);

                    // Combined scoring with weighted tiers
                    int totalScore = (uiaScore * 2) + (dialogScore * 3); // Dialog characteristics weighted higher
                    int maxScore = (10 * 2) + (5 * 3); // 35 total
                    
                    _logger($"Total weighted score: {totalScore}/{maxScore} (attempt {i + 1}/{attempts})", nameof(UploadDialogMonitor), LogLevel.Info);

                    // Confidence thresholds:
                    // High confidence: 80%+ (28/35)
                    // Medium confidence: 60%+ (21/35) 
                    // Minimum threshold: 50%+ (18/35)
                    
                    if (totalScore >= 28) // High confidence
                    {
                        _logger($"HIGH confidence file dialog detected (score: {totalScore}/{maxScore})", nameof(UploadDialogMonitor), LogLevel.Info);
                        return true;
                    }
                    else if (totalScore >= 21) // Medium confidence - additional verification
                    {
                        // For medium confidence, require modal behavior
                        try
                        {
                            var wp = element.GetCurrentPattern(WindowPattern.Pattern) as WindowPattern;
                            if (wp?.Current.IsModal == true)
                            {
                                _logger($"MEDIUM confidence file dialog detected with modal verification (score: {totalScore}/{maxScore})", nameof(UploadDialogMonitor), LogLevel.Info);
                                return true;
                            }
                        }
                        catch { }
                    }
                    else if (totalScore >= 18) // Minimum threshold
                    {
                        _logger($"LOW confidence potential dialog (score: {totalScore}/{maxScore}) - need more evidence", nameof(UploadDialogMonitor), LogLevel.Info);
                        // Continue to next attempt for more evidence
                    }
                    else
                    {
                        _logger($"Score too low for file dialog (score: {totalScore}/{maxScore})", nameof(UploadDialogMonitor), LogLevel.Info);
                        return false; // Don't bother retrying if score is very low
                    }
                    
                    // If not the last attempt, wait before retrying
                    if (i < attempts - 1)
                    {
                        Thread.Sleep(delayMs);
                    }
                }
                catch (ElementNotAvailableException ex)
                {
                    _logger($"UIAutomation element not available during file dialog check (attempt {i + 1}/{attempts}): {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Info);
                    if (i < attempts - 1) { Thread.Sleep(delayMs); continue; }
                    return false;
                }
                catch (Exception ex)
                {
                    _logger($"Error in file dialog detection (attempt {i + 1}/{attempts}): {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
                    if (i < attempts - 1) { Thread.Sleep(delayMs); continue; }
                    return false;
                }
            }
            
            return false;
        }

        /// <summary>
        /// TIER 1: Check if window is likely a browser top window (quick disqualifier)
        /// </summary>
        private bool IsLikelyBrowserTop(AutomationElement window)
        {
            try
            {
                // Check FrameworkId - Chrome main windows typically have "Chrome" framework
                var frameworkId = window.Current.FrameworkId;
                if (string.Equals(frameworkId, "Chrome", StringComparison.OrdinalIgnoreCase))
                {
                    _logger($"Window has Chrome FrameworkId - likely browser top", nameof(UploadDialogMonitor), LogLevel.Info);
                    return true;
                }

                // Check window size - very large windows are likely main browser windows
                var rect = window.Current.BoundingRectangle;
                var area = rect.Width * rect.Height;
                
                // Get screen dimensions
                var screenWidth = System.Windows.SystemParameters.PrimaryScreenWidth;
                var screenHeight = System.Windows.SystemParameters.PrimaryScreenHeight;
                var screenArea = screenWidth * screenHeight;
                
                // Heuristic: > 70% of primary screen is likely main window
                if (area > 0.7 * screenArea)
                {
                    _logger($"Window area ({area:F0}) > 70% of screen area ({screenArea:F0}) - likely browser top", nameof(UploadDialogMonitor), LogLevel.Info);
                    return true;
                }
                
                _logger($"Window area: {area:F0}, Framework: {frameworkId} - not identified as browser top", nameof(UploadDialogMonitor), LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger($"Error checking browser top characteristics: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Warning);
            }
            return false;
        }

        /// <summary>
        /// TIER 2: Analyze UIAutomation patterns specific to Windows Common Item Dialog
        /// Returns score 0-10 based on file dialog characteristics
        /// </summary>
        private int AnalyzeFileDialogPatterns(AutomationElement element)
        {
            int score = 0;
            
            try
            {
                // Check FrameworkId - native dialogs should be Win32
                var frameworkId = element.Current.FrameworkId;
                if (string.Equals(frameworkId, "Win32", StringComparison.OrdinalIgnoreCase))
                {
                    score += 2; // Strong indicator
                    _logger($"Win32 FrameworkId detected (+2 points)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check for ComboBox with ExpandCollapsePattern ("Files of type")
                if (HasFileTypeComboBox(element))
                {
                    score += 2;
                    _logger($"File type ComboBox detected (+2 points)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check for Tree with ExpandCollapsePattern (navigation pane)
                if (HasNavigationTree(element))
                {
                    score += 1;
                    _logger($"Navigation tree detected (+1 point)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check for List/Grid with SelectionPattern (items view)
                if (HasItemsView(element))
                {
                    score += 1;
                    _logger($"Items view detected (+1 point)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check for Button with AutomationId == "1" (default Open button)
                if (HasDefaultOpenButton(element))
                {
                    score += 2;
                    _logger($"Default Open button (ID=1) detected (+2 points)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check for file name edit field
                if (HasFileNameEdit(element))
                {
                    score += 1;
                    _logger($"File name edit field detected (+1 point)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check modal behavior
                try
                {
                    var wp = element.GetCurrentPattern(WindowPattern.Pattern) as WindowPattern;
                    if (wp?.Current.IsModal == true)
                    {
                        score += 1;
                        _logger($"Modal window pattern detected (+1 point)", nameof(UploadDialogMonitor), LogLevel.Info);
                    }
                }
                catch { }
                
                _logger($"UIAutomation pattern analysis complete: {score}/10 points", nameof(UploadDialogMonitor), LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger($"Error in UIAutomation pattern analysis: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Warning);
            }
            
            return score;
        }

        /// <summary>
        /// TIER 3: Verify dialog characteristics at Windows level
        /// Returns score 0-5 based on dialog properties
        /// </summary>
        private int VerifyDialogCharacteristics(IntPtr hwnd, uint processId)
        {
            int score = 0;
            
            try
            {
                // Check if window has dialog modal frame style
                if (HasDlgModalFrame(hwnd))
                {
                    score += 2;
                    _logger($"Dialog modal frame style detected (+2 points)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check if window is owned by another window in same process
                if (IsOwnedWindow(hwnd, processId))
                {
                    score += 2;
                    _logger($"Owned window relationship detected (+2 points)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                // Check window size - dialogs are typically smaller
                if (IsTypicalDialogSize(hwnd))
                {
                    score += 1;
                    _logger($"Typical dialog size detected (+1 point)", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                
                _logger($"Dialog characteristics verification complete: {score}/5 points", nameof(UploadDialogMonitor), LogLevel.Info);
            }
            catch (Exception ex)
            {
                _logger($"Error in dialog characteristics verification: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Warning);
            }
            
            return score;
        }

        /// <summary>
        /// Check for Windows dialog modal frame style
        /// </summary>
        private bool HasDlgModalFrame(IntPtr hwnd)
        {
            try
            {
                var exStyle = (long)GetWindowLongPtr(hwnd, GWL_EXSTYLE);
                return (exStyle & WS_EX_DLGMODALFRAME) != 0;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Check if window is owned by another window in the same process
        /// </summary>
        private bool IsOwnedWindow(IntPtr hwnd, uint processId)
        {
            try
            {
                var owner = GetWindow(hwnd, GW_OWNER);
                if (owner == IntPtr.Zero) return false;
                
                GetWindowThreadProcessId(owner, out uint ownerPid);
                return ownerPid == processId;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Check if window size is typical for a file dialog
        /// </summary>
        private bool IsTypicalDialogSize(IntPtr hwnd)
        {
            try
            {
                if (GetWindowRect(hwnd, out RECT rect))
                {
                    int width = rect.Right - rect.Left;
                    int height = rect.Bottom - rect.Top;
                    
                    // Typical file dialogs are 600-1200px wide, 400-800px tall
                    return (width >= 400 && width <= 1400 && height >= 300 && height <= 900);
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Check for ComboBox with ExpandCollapsePattern (file type selector)
        /// </summary>
        private bool HasFileTypeComboBox(AutomationElement element)
        {
            try
            {
                var comboCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox);
                var combos = element.FindAll(TreeScope.Descendants, comboCondition);
                
                foreach (AutomationElement combo in combos)
                {
                    if (combo.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Check for Tree with ExpandCollapsePattern (navigation pane)
        /// </summary>
        private bool HasNavigationTree(AutomationElement element)
        {
            try
            {
                var treeCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tree);
                var trees = element.FindAll(TreeScope.Descendants, treeCondition);
                
                foreach (AutomationElement tree in trees)
                {
                    if (tree.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out _))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Check for List/Grid with SelectionPattern (items view)
        /// </summary>
        private bool HasItemsView(AutomationElement element)
        {
            try
            {
                var listCondition = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid)
                );
                
                var lists = element.FindAll(TreeScope.Descendants, listCondition);
                foreach (AutomationElement list in lists)
                {
                    if (list.TryGetCurrentPattern(SelectionPattern.Pattern, out _) ||
                        list.TryGetCurrentPattern(GridPattern.Pattern, out _))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Check for Button with AutomationId == "1" (default Open button)
        /// </summary>
        private bool HasDefaultOpenButton(AutomationElement element)
        {
            try
            {
                var buttonCondition = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "1")
                );
                
                var button = element.FindFirst(TreeScope.Descendants, buttonCondition);
                return button != null;
            }
            catch { }
            return false;
        }

        /// <summary>
        /// Check for file name edit control using flexible patterns
        /// </summary>
        private bool HasFileNameEdit(AutomationElement element)
        {
            try
            {
                // Look for any edit control that supports ValuePattern
                var editCondition = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)
                );
                
                var editElement = element.FindFirst(TreeScope.Descendants, editCondition);
                return editElement != null && editElement.TryGetCurrentPattern(ValuePattern.Pattern, out _);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Check for open/OK button using flexible patterns
        /// </summary>
        private bool HasOpenButton(AutomationElement element)
        {
            try
            {
                // Look for a button that can be invoked and might be default
                var buttonCondition = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true)
                );
                
                var buttons = element.FindAll(TreeScope.Descendants, buttonCondition);
                foreach (AutomationElement button in buttons)
                {
                    if (button.TryGetCurrentPattern(InvokePattern.Pattern, out _))
                    {
                        // Check button names (flexible matching)
                        string buttonName = button.Current.Name?.ToLower() ?? "";
                        
                        // Exclude Save dialogs
                        if (buttonName.Contains("save"))
                            continue;
                            
                        if (buttonName.Contains("open") || buttonName.Contains("ok") || 
                            buttonName.Contains("select") || buttonName.Contains("choose"))
                        {
                            return true;
                        }
                        
                        // Check if button is focused or is default button
                        try
                        {
                            // Check if this button is the default button by examining its properties
                            var isDefault = button.Current.AcceleratorKey?.Contains("Enter") == true ||
                                          button.Current.AccessKey?.Contains("Enter") == true ||
                                          buttonName.Contains("default");
                            
                            if (isDefault)
                                return true;
                        }
                        catch { }
                    }
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Check for file list/tree control
        /// </summary>
        private bool HasFileList(AutomationElement element)
        {
            try
            {
                // Look for list, tree, or data grid controls
                var listCondition = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.List),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataGrid),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tree)
                );
                
                var listElement = element.FindFirst(TreeScope.Descendants, listCondition);
                return listElement != null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Improved dialog closing that targets the correct window
        /// </summary>
        private void CloseDialogImproved(IntPtr hwnd)
        {
            try
            {
                // Get the top-level window
                IntPtr topWindow = GetAncestor(hwnd, GA_ROOT);
                if (topWindow == IntPtr.Zero)
                    topWindow = hwnd;

                _logger($"Attempting to close dialog - Original HWND: 0x{hwnd:X}, Top HWND: 0x{topWindow:X}", nameof(UploadDialogMonitor), LogLevel.Info);

                // Try WM_SYSCOMMAND with SC_CLOSE (more reliable than WM_CLOSE)
                bool result = PostMessage(topWindow, WM_SYSCOMMAND, (IntPtr)SC_CLOSE, IntPtr.Zero);
                
                if (result)
                {
                    _logger("File dialog close command sent successfully", nameof(UploadDialogMonitor), LogLevel.Info);
                }
                else
                {
                    // Fallback to WM_CLOSE
                    PostMessage(topWindow, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    _logger("File dialog close command sent via WM_CLOSE fallback", nameof(UploadDialogMonitor), LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _logger($"Error closing file dialog: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
            }
        }
        
        /// <summary>
        /// Verifies that a dialog is owned by a browser top-level window
        /// </summary>
        private bool IsOwnedByBrowserTop(IntPtr hwnd, uint pid)
        {
            try
            {
                var owner = GetWindow(hwnd, GW_OWNER);
                if (owner != IntPtr.Zero)
                {
                    // Check if owner is same process
                    GetWindowThreadProcessId(owner, out uint ownerPid);
                    if (ownerPid != pid)
                        return false;
                    
                    // Check if owner looks like a browser top-level window
                    var className = new System.Text.StringBuilder(256);
                    GetClassName(owner, className, className.Capacity);
                    string ownerClass = className.ToString().ToLower();
                    
                    // Look for typical browser window classes
                    if (ownerClass.Contains("chrome_widgetwin") || 
                        ownerClass.Contains("mozillawindowclass") ||
                        ownerClass.Contains("applicationframewindow") || // legacy Edge
                        ownerClass.Contains("ieframe") || // IE
                        ownerClass.Contains("internetexplorer"))
                    {
                        return true;
                    }
                }
                
                // If no owner, assume it's valid (top-level dialog)
                return true;
            }
            catch
            {
                return true; // Default to allowing if we can't determine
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
            if (!_disposed)
            {
                _disposed = true;
                
                if (disposing)
                {
                    StopMonitoring();
                    
                    // Clean up resources
                    try
                    {
                        _uiaWorkQueue?.Dispose();
                        _cancellationTokenSource?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        _logger?.Invoke($"Error disposing resources: {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Warning);
                    }
                }
            }
        }
        
        ~UploadDialogMonitor()
        {
            Dispose(false);
        }
        
        #endregion
    }
}
