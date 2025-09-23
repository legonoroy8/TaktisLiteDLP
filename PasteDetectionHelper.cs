using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using TaktisLiteDLP;

namespace Taktis_Lite_DLP
{
    /// <summary>
    /// Helper class for improved paste detection using pre-scanning of context menus.
    /// This replaces the old Method B (UIA Hit-Test) with a more efficient approach.
    /// </summary>
    internal class PasteDetectionHelper : IDisposable
    {
        #region Windows API Declarations
        // Mouse hook constants
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_RBUTTONUP = 0x0205;

        // Native Menu API constants
        private const uint MF_BYPOSITION = 0x400;

        // WinEvent constants
        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        private const uint EVENT_SYSTEM_MENUPOPUPSTART = 0x0006;
        private const uint EVENT_SYSTEM_MENUPOPUPEND = 0x0007;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const uint WINEVENT_SKIPOWNTHREAD = 0x0001;
        private const uint HOOK_FLAGS = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNTHREAD | WINEVENT_SKIPOWNPROCESS;

        private delegate void WinEventDelegate(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

        // Native Menu API declarations
        [DllImport("user32.dll")]
        private static extern IntPtr GetMenu(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetMenuItemCount(IntPtr hMenu);

        [DllImport("user32.dll")]
        private static extern uint GetMenuItemID(IntPtr hMenu, int nPos);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetMenuString(IntPtr hMenu, uint uIDItem, StringBuilder lpString, int nMaxCount, uint uFlag);

        [DllImport("user32.dll")]
        private static extern bool GetMenuItemRect(IntPtr hWnd, IntPtr hMenu, uint uItem, out RECT lprcItem);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;

            public bool Contains(int x, int y)
            {
                return x >= left && x <= right && y >= top && y <= bottom;
            }
        }

        // Mouse hook declarations
        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct POINT { public int x; public int y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        // Message pump
        [DllImport("user32.dll")] static extern sbyte GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG lpMsg);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint idThread, uint Msg, UIntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
        private const uint WM_QUIT = 0x0012;
        #endregion

        #region Private Fields
        private bool _isRunning;
        private bool _disposed;
        private Logger? _logger;

        // Context menu tracking
        private class ContextMenuInfo
        {
            public IntPtr MenuHandle { get; set; }
            public DateTime OpenedAt { get; set; }
            public POINT OpenLocation { get; set; }
            public Dictionary<int, MenuItemInfo> MenuItems { get; set; } = new();
            public int PasteItemIndex { get; set; } = -1;
        }

        private class MenuItemInfo
        {
            public string Text { get; set; } = "";
            public uint Id { get; set; }
            public RECT Bounds { get; set; }
            public bool IsPaste { get; set; }
        }

        private ContextMenuInfo? _activeContextMenu;
        private DateTime _lastRightClick = DateTime.MinValue;
        private POINT _lastRightClickLocation;

        // Hooks
        private IntPtr _mouseHook = IntPtr.Zero;
        private LowLevelMouseProc _mouseProc;
        private bool _mouseHookInstalled = false;
        private Thread? _mouseHookThread;
        private AutoResetEvent _mouseReady = new(false);
        private uint _mouseHookThreadId;

        private IntPtr _winEventHookMenuStart = IntPtr.Zero;
        private IntPtr _winEventHookMenuEnd = IntPtr.Zero;
        private WinEventDelegate _winEventDelegate;

        // Paste patterns
        private static readonly string[] _exactPasteWords = {
            "paste", "paste special", "paste as",
            "coller", "pegar", "einfügen", "incolla", "tempel", "colar",
            "粘贴", "貼上", "ペースト", "вставить", "plakken", "wklej",
            "vložit", "yapıştır", "붙여넣기"
        };

        // Callback for paste detection
        public delegate void PasteDetectedCallback(string method, string details);
        private PasteDetectedCallback? _pasteCallback;
        #endregion

        #region Constructor
        public PasteDetectionHelper(Logger? logger)
        {
            _logger = logger;
            _mouseProc = MouseHookCallback;
            _winEventDelegate = WinEventProc;
        }
        #endregion

        #region Public Methods
        /// <summary>
        /// Starts the improved paste detection system
        /// </summary>
        public void Start(PasteDetectedCallback callback)
        {
            if (_isRunning) return;

            _pasteCallback = callback;
            _isRunning = true;

            try
            {
                // Install mouse hook for tracking right-clicks
                InstallMouseHook();

                // Install menu event hooks
                StartMenuEventHooks();

                _logger?.LogEvent("PasteDetectionHelper started (improved pre-scan method)", "PasteDetection");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error starting PasteDetectionHelper: {ex.Message}", "PasteDetection", LogLevel.Error);
                _isRunning = false;
                throw;
            }
        }

        /// <summary>
        /// Stops the paste detection system
        /// </summary>
        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                UninstallMouseHook();
                StopMenuEventHooks();

                _isRunning = false;
                _logger?.LogEvent("PasteDetectionHelper stopped", "PasteDetection");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error stopping PasteDetectionHelper: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }
        #endregion

        #region Mouse Hook Implementation
        private void InstallMouseHook()
        {
            if (_mouseHookInstalled || _disposed) return;

            try
            {
                _mouseHookThread = new Thread(() =>
                {
                    _mouseHookThreadId = GetCurrentThreadId();
                    _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, IntPtr.Zero, 0);
                    _mouseHookInstalled = _mouseHook != IntPtr.Zero;
                    _mouseReady.Set();

                    if (!_mouseHookInstalled)
                    {
                        int error = Marshal.GetLastWin32Error();
                        _logger?.LogEvent($"Failed to install mouse hook. Error: {error}", "PasteDetection", LogLevel.Warning);
                        return;
                    }

                    _logger?.LogEvent("Mouse hook installed for paste detection", "PasteDetection");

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
                    Name = "PasteDetection-Mouse-Hook"
                };
                _mouseHookThread.Start();
                _mouseReady.WaitOne();
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error installing mouse hook: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }

        private void UninstallMouseHook()
        {
            if (!_mouseHookInstalled || _mouseHook == IntPtr.Zero) return;

            try
            {
                UnhookWindowsHookEx(_mouseHook);
                _logger?.LogEvent("Mouse hook uninstalled", "PasteDetection");

                if (_mouseHookThread?.IsAlive == true)
                {
                    PostThreadMessage(_mouseHookThreadId, WM_QUIT, UIntPtr.Zero, IntPtr.Zero);
                    _mouseHookThread.Join(2000);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error uninstalling mouse hook: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
            finally
            {
                _mouseHook = IntPtr.Zero;
                _mouseHookInstalled = false;
                _mouseHookThread = null;
            }
        }

        private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isRunning && !_disposed)
            {
                try
                {
                    int msgType = wParam.ToInt32();
                    var mouseInfo = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

                    if (msgType == WM_RBUTTONUP)
                    {
                        // Record right-click for context menu detection
                        _lastRightClick = DateTime.UtcNow;
                        _lastRightClickLocation = mouseInfo.pt;
                        _logger?.LogEvent($"Right-click detected at ({mouseInfo.pt.x},{mouseInfo.pt.y})", "PasteDetection");
                    }
                    else if (msgType == WM_LBUTTONUP)
                    {
                        // Check if this click is on a pre-scanned paste menu item
                        if (_activeContextMenu != null &&
                            (DateTime.UtcNow - _activeContextMenu.OpenedAt).TotalSeconds < 5)
                        {
                            CheckForPasteClick(mouseInfo.pt);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error in mouse hook callback: {ex.Message}", "PasteDetection", LogLevel.Error);
                }
            }

            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void CheckForPasteClick(POINT clickPoint)
        {
            try
            {
                if (_activeContextMenu == null || _activeContextMenu.PasteItemIndex == -1) return;

                // Check each menu item's bounds
                foreach (var item in _activeContextMenu.MenuItems.Values)
                {
                    if (item.IsPaste && item.Bounds.Contains(clickPoint.x, clickPoint.y))
                    {
                        _logger?.LogEvent($"Paste click detected on '{item.Text}' at ({clickPoint.x},{clickPoint.y})", "PasteDetection");
                        _pasteCallback?.Invoke("Context Menu Click", item.Text);
                        return;
                    }
                }

                // Proximity fallback
                if (_activeContextMenu.PasteItemIndex >= 0)
                {
                    var expectedY = _activeContextMenu.OpenLocation.y + (_activeContextMenu.PasteItemIndex * 20);
                    var distance = Math.Abs(clickPoint.y - expectedY);

                    if (distance < 30 && Math.Abs(clickPoint.x - _activeContextMenu.OpenLocation.x) < 200)
                    {
                        var pasteItem = _activeContextMenu.MenuItems.Values.FirstOrDefault(m => m.IsPaste);
                        if (pasteItem != null)
                        {
                            _logger?.LogEvent($"Paste click detected by proximity on '{pasteItem.Text}'", "PasteDetection");
                            _pasteCallback?.Invoke("Context Menu Click (Proximity)", pasteItem.Text);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error checking for paste click: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }
        #endregion

        #region Menu Event Hooks
        private void StartMenuEventHooks()
        {
            try
            {
                _winEventHookMenuStart = SetWinEventHook(
                    EVENT_SYSTEM_MENUPOPUPSTART, EVENT_SYSTEM_MENUPOPUPSTART,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);

                _winEventHookMenuEnd = SetWinEventHook(
                    EVENT_SYSTEM_MENUPOPUPEND, EVENT_SYSTEM_MENUPOPUPEND,
                    IntPtr.Zero, _winEventDelegate,
                    0, 0, HOOK_FLAGS);

                if (_winEventHookMenuStart != IntPtr.Zero || _winEventHookMenuEnd != IntPtr.Zero)
                {
                    _logger?.LogEvent("Menu event hooks installed", "PasteDetection");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error installing menu event hooks: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }

        private void StopMenuEventHooks()
        {
            try
            {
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

                _logger?.LogEvent("Menu event hooks removed", "PasteDetection");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error removing menu event hooks: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }

        private void WinEventProc(IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
            int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            try
            {
                if (eventType == EVENT_SYSTEM_MENUPOPUPSTART)
                {
                    // Check if this is likely a context menu (follows right-click)
                    var timeSinceRightClick = DateTime.UtcNow - _lastRightClick;
                    if (timeSinceRightClick.TotalMilliseconds < 500)
                    {
                        // This is a context menu - scan it immediately
                        Task.Run(() => ScanContextMenu(hwnd));
                    }
                }
                else if (eventType == EVENT_SYSTEM_MENUPOPUPEND)
                {
                    // Menu closed - clear cache
                    if (_activeContextMenu != null &&
                        (DateTime.UtcNow - _activeContextMenu.OpenedAt).TotalSeconds < 10)
                    {
                        _activeContextMenu = null;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error in menu event handler: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }

        private void ScanContextMenu(IntPtr hwnd)
        {
            try
            {
                var startTime = DateTime.UtcNow;

                // Get the menu handle
                IntPtr hMenu = GetMenu(hwnd);
                if (hMenu == IntPtr.Zero)
                {
                    hMenu = hwnd; // Try as popup menu
                }

                var menuInfo = new ContextMenuInfo
                {
                    MenuHandle = hMenu,
                    OpenedAt = DateTime.UtcNow,
                    OpenLocation = _lastRightClickLocation
                };

                // Scan menu items
                int itemCount = GetMenuItemCount(hMenu);
                if (itemCount > 0 && itemCount < 100) // Sanity check
                {
                    var buffer = new StringBuilder(256);

                    for (int i = 0; i < itemCount; i++)
                    {
                        buffer.Clear();
                        int textLength = GetMenuString(hMenu, (uint)i, buffer, 256, MF_BYPOSITION);

                        if (textLength > 0)
                        {
                            var menuItem = new MenuItemInfo
                            {
                                Text = buffer.ToString(),
                                Id = GetMenuItemID(hMenu, i)
                            };

                            // Get item rectangle
                            RECT bounds;
                            GetMenuItemRect(hwnd, hMenu, (uint)i, out bounds);
                            menuItem.Bounds = bounds;

                            // Check if this is a paste item
                            menuItem.IsPaste = IsPasteMenuItem(menuItem.Text);

                            if (menuItem.IsPaste)
                            {
                                menuInfo.PasteItemIndex = i;
                                _logger?.LogEvent($"Found paste item: '{menuItem.Text}' at index {i}", "PasteDetection");
                            }

                            menuInfo.MenuItems[i] = menuItem;
                        }
                    }
                }

                // Store the scanned menu
                _activeContextMenu = menuInfo;

                var scanTime = (DateTime.UtcNow - startTime).TotalMilliseconds;
                _logger?.LogEvent($"Context menu scanned in {scanTime:F1}ms: {itemCount} items, paste at index {menuInfo.PasteItemIndex}", "PasteDetection");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error scanning context menu: {ex.Message}", "PasteDetection", LogLevel.Error);
            }
        }

        private bool IsPasteMenuItem(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;

            // Remove accelerator key indicators
            text = text.Replace("&", "").Replace("\t", " ").Trim();

            // Check exact matches (case-insensitive)
            foreach (var pasteWord in _exactPasteWords)
            {
                if (text.Equals(pasteWord, StringComparison.OrdinalIgnoreCase))
                    return true;

                // Also check if it starts with paste word followed by space/punctuation
                if (text.StartsWith(pasteWord + " ", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith(pasteWord + "...", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            // Check for keyboard shortcuts in the text
            var lowerText = text.ToLowerInvariant();
            if (lowerText.Contains("ctrl+v") || lowerText.Contains("ctrl-v") ||
                lowerText.Contains("shift+insert") || lowerText.Contains("shift-insert"))
                return true;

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
            if (!_disposed)
            {
                if (disposing)
                {
                    if (_isRunning)
                    {
                        Stop();
                    }

                    _mouseReady?.Dispose();
                }

                _disposed = true;
            }
        }
        #endregion
    }
}