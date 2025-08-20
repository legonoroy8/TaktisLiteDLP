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
        private volatile int _authorizedUploadCounter = 0;
        private readonly object _counterLock = new object();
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
        /// Authorizes the next upload attempt from any browser.
        /// Sets _authorizedUploadCounter to 1, allowing one file dialog to proceed.
        /// After one dialog is processed, the counter will be decremented back to 0.
        /// </summary>
        public void AuthorizeNextUpload()
        {
            lock (_counterLock)
            {
                _authorizedUploadCounter = 1;
                _logger($"Next upload attempt authorized - counter set to: {_authorizedUploadCounter}", nameof(UploadDialogMonitor), LogLevel.Info);
            }
        }
        
        /// <summary>
        /// Checks if an upload is currently authorized.
        /// Returns true if _authorizedUploadCounter > 0, meaning an upload was authorized
        /// but hasn't been used yet. Default value is 0 (no authorization).
        /// </summary>
        /// <returns>True if upload is authorized, false otherwise</returns>
        public bool IsUploadAuthorized()
        {
            lock (_counterLock)
            {
                bool isAuthorized = _authorizedUploadCounter > 0;
                _logger($"Upload authorization check - counter: {_authorizedUploadCounter}, authorized: {isAuthorized}", nameof(UploadDialogMonitor), LogLevel.Info);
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
                    
                    // Check if upload is authorized
                    bool isAuthorized = false;
                    lock (_counterLock)
                    {
                        isAuthorized = _authorizedUploadCounter > 0;
                        if (isAuthorized)
                        {
                            _authorizedUploadCounter--;
                            _logger($"Upload authorized - remaining authorizations: {_authorizedUploadCounter}", nameof(UploadDialogMonitor), LogLevel.Info);
                        }
                    }
                    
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
        /// Improved file dialog detection with retry logic for timing issues.
        /// Uses structural patterns rather than hardcoded values to identify file dialogs.
        /// Retries multiple times to handle timing issues where dialogs may not be fully initialized.
        /// </summary>
        private bool IsFileDialogImprovedWithRetry(IntPtr hwnd, int attempts = 3, int delayMs = 120)
        {
            for (int i = 0; i < attempts; i++)
            {
                try
                {
                    var element = AutomationElement.FromHandle(hwnd);
                    if (element == null) 
                    {
                        if (i < attempts - 1) 
                        {
                            Thread.Sleep(delayMs);
                            continue;
                        }
                        return false;
                    }

                    if (element.Current.ControlType != ControlType.Window)
                    {
                        if (i < attempts - 1) 
                        {
                            Thread.Sleep(delayMs);
                            continue;
                        }
                        return false;
                    }

                    // Do NOT hard-fail solely on IsOffscreen — treat as a hint.
                    bool off = element.Current.IsOffscreen;

                    var wp = element.GetCurrentPattern(WindowPattern.Pattern) as WindowPattern;
                    bool modalHint = wp?.Current.IsModal == true; // hint only, don't gate

                    bool hasEdit = HasFileNameEdit(element);
                    bool hasBtn = HasOpenButton(element);
                    bool hasList = HasFileList(element);

                    int score = (hasEdit ? 1 : 0) + (hasBtn ? 1 : 0) + (hasList ? 1 : 0);

                    _logger($"File dialog check (attempt {i + 1}/{attempts}) - Off: {off}, Modal: {modalHint}, Edit: {hasEdit}, Btn: {hasBtn}, List: {hasList}, Score: {score}", 
                           nameof(UploadDialogMonitor), LogLevel.Info);

                    // If it's offscreen, require a stronger pattern (e.g., all 3); if visible, 2-of-3 is fine.
                    bool isFileDialog = (!off && score >= 2) || (off && score >= 3);
                    
                    if (isFileDialog)
                    {
                        _logger($"File dialog confirmed on attempt {i + 1}", nameof(UploadDialogMonitor), LogLevel.Info);
                        return true;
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
                    
                    // If not the last attempt, wait before retrying
                    if (i < attempts - 1)
                    {
                        Thread.Sleep(delayMs);
                        continue;
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    _logger($"Error in file dialog detection (attempt {i + 1}/{attempts}): {ex.Message}", nameof(UploadDialogMonitor), LogLevel.Error);
                    
                    // If not the last attempt, wait before retrying
                    if (i < attempts - 1)
                    {
                        Thread.Sleep(delayMs);
                        continue;
                    }
                    return false;
                }
            }
            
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
