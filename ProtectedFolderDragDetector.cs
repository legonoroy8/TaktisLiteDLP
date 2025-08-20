using System;
using System.Diagnostics;
using System.IO;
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
        private const int HoldMillis = 500; // Hold threshold in milliseconds
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const ushort VK_ESCAPE = 0x1B;
        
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
        
        private const uint GA_ROOT = 2;
        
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
        
        #endregion
        
        #region Private Fields
        
        private readonly MainWindow _mainWindow;
        private readonly Logger _logger;
        private IntPtr _hook = IntPtr.Zero;
        private readonly LowLevelMouseProc _mouseProc;
        private bool _isDisposed = false;
        private DateTime _lastScopeCheck = DateTime.MinValue;
        
        // Drag detection state
        private bool _lButtonDown = false;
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
        
        #endregion
        
        #region Constructor & Initialization
        
        public ProtectedFolderDragDetector(MainWindow mainWindow)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _logger = new Logger();
            _mouseProc = MouseHookCallback;
            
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
                        HandleLeftButtonDown();
                        break;
                        
                   case WM_MOUSEMOVE:
                            if (_lButtonDown && _blockMovesUntilUp)
                                {
                                        var now = DateTime.UtcNow;
                                        if ((now - _lastScopeCheck).TotalMilliseconds >= 120)
                                            {
                                                   _lastScopeCheck = now;
                                                  var path = GetCurrentExplorerPath();
                                                    if (IsPathProtected(path))
                                                           return (IntPtr)1; // swallow
                                                       else
                                                          _blockMovesUntilUp = false; // user left scope; stop blocking
                                               }
                                           else
                                           {
                                                   return (IntPtr)1; // keep swallowing between checks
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
            
            _logger.LogEvent("Left button down detected - starting drag detection timer", "ProtectedFolderDragDetector", LogLevel.Info);
            
            // Cancel any existing hold timer
            try 
            { 
                _holdCancellationTokenSource?.Cancel(); 
            } 
            catch { }
            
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
                    
                    // Check if we're in a protected folder
                    var protectedPath = GetCurrentExplorerPath();
                    _logger.LogEvent($"Hold fired. Current Explorer path detected: '{protectedPath ?? "<null>"}", "ProtectedFolderDragDetector", LogLevel.Info);
                    
                    var vaultPath = _mainWindow.GetSelectedVaultPath();
                    _logger.LogEvent($"Configured vault path: '{vaultPath}'", "ProtectedFolderDragDetector", LogLevel.Info);
                    
                    if (IsPathProtected(protectedPath))
                    {
                        _logger.LogEvent($"Drag operation detected from protected path: {protectedPath}", "ProtectedFolderDragDetector", LogLevel.Warning);
                        
                        // Check if drag is authorized
                        if (!IsDragAuthorized())
                        {
                            _logger.LogEvent("Drag operation not authorized - blocking", "ProtectedFolderDragDetector", LogLevel.Warning);
                            
                            // Block the drag operation
                            SendEscapeKey();
                            _blockMovesUntilUp = true;
                            
                            // Show authorization dialog on UI thread
                            _mainWindow.Dispatcher.BeginInvoke(DispatcherPriority.Normal, 
                                new Action(() => ShowDragAuthorizationDialog(protectedPath)));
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
            _lButtonDown = false;
            _blockMovesUntilUp = false;
            
            try 
            { 
                _holdCancellationTokenSource?.Cancel(); 
            } 
            catch { }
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
        
        private string GetCurrentExplorerPath()
        {
            try
            {
                var fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return null;

                // Always resolve to the top-level Explorer window
                var root = GetAncestor(fg, GA_ROOT);
                if (root == IntPtr.Zero) root = fg;

                // Quick process check
                GetWindowThreadProcessId(root, out uint pid);
                using (var p = Process.GetProcessById((int)pid))
                {
                    if (!p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                        return null;
                }

                // Small cache to avoid repeatedly querying during hold period
                if (root == _lastHwndCached && (DateTime.UtcNow - _lastPathWhen).TotalMilliseconds < PathCacheMs)
                    return _lastPathCached;

                // 1) UIA (broad search, language-agnostic)
                var path = RunOnSta(() => TryGetPathViaUIA_Broad(root));
                if (!string.IsNullOrEmpty(path))
                {
                    _logger.LogEvent($"UIA path resolved: {path}", "ProtectedFolderDragDetector", LogLevel.Info);
                    _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow;
                    return path;
                }

                // 2) Shell COM fallback (robust on Win10/11)
                path = RunOnSta(() => TryGetPathViaShellCom(root));
                if (!string.IsNullOrEmpty(path))
                {
                    _logger.LogEvent($"ShellCOM path resolved: {path}", "ProtectedFolderDragDetector", LogLevel.Info);
                    _lastHwndCached = root; _lastPathCached = path; _lastPathWhen = DateTime.UtcNow;
                    return path;
                }

                // Optional diagnostic
                var sb = new System.Text.StringBuilder(128);
                GetClassName(root, sb, sb.Capacity);
                _logger.LogEvent($"Explorer path not found (class={sb})", "ProtectedFolderDragDetector", LogLevel.Warning);

                _lastHwndCached = root; _lastPathCached = null; _lastPathWhen = DateTime.UtcNow;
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
            if (string.IsNullOrEmpty(path))
                return false;
            
            try
            {
                var vaultPath = _mainWindow.GetSelectedVaultPath();
                if (string.IsNullOrEmpty(vaultPath))
                    return false;
                
                var normalizedPath = Path.GetFullPath(path).TrimEnd('\\');
                var normalizedVault = Path.GetFullPath(vaultPath).TrimEnd('\\');
                
                return normalizedPath.StartsWith(normalizedVault, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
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

        // Shell COM fallback: match by HWND, then read LocationURL (active tab)
        // Late-bound to avoid references; requires x64 + adequate privileges.
        private string TryGetPathViaShellCom(IntPtr rootExplorerHwnd)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;

                dynamic shell = Activator.CreateInstance(shellType);
                dynamic windows = shell.Windows();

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
                }
            }
            catch
            {
                // COM not available / access denied / bitness mismatch
            }
            return null;
        }

        // Simple path heuristics
        private static bool LooksLikeFsPath(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();
            if (s.StartsWith(@"\\\\")) return true;      // UNC
            if (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')) return true; // C:\...
            return false;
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
