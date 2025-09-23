using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Taktis_Lite_DLP
{
    /// <summary>
    /// Simple keyboard hook test to diagnose why the main hook isn't working
    /// </summary>
    public class KeyboardHookTest : IDisposable
    {
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_V = 0x56;
        private const int VK_CONTROL = 0x11;

        [DllImport("user32.dll")]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern short GetKeyState(int nVirtKey);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private IntPtr _hookId = IntPtr.Zero;
        private LowLevelKeyboardProc _proc;

        public KeyboardHookTest()
        {
            _proc = HookCallback;
        }

        public void StartHook()
        {
            _hookId = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
            if (_hookId == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                MessageBox.Show($"Hook installation failed! Error: {error}", "Hook Test");
            }
            else
            {
                MessageBox.Show("Hook installed successfully! Try pressing Ctrl+V", "Hook Test");
            }
        }

        public void StopHook()
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam.ToInt32() == WM_KEYDOWN)
            {
                var keyInfo = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                
                // Check for V key
                if (keyInfo.vkCode == VK_V)
                {
                    bool ctrlDown = (GetKeyState(VK_CONTROL) & 0x8000) != 0;
                    if (ctrlDown)
                    {
                        MessageBox.Show("Ctrl+V detected!", "Hook Working");
                    }
                    else
                    {
                        Console.WriteLine($"V key detected (no Ctrl)");
                    }
                }
                else
                {
                    // Log all key presses for debugging
                    Console.WriteLine($"Key pressed: {keyInfo.vkCode}");
                }
            }

            return CallNextHookEx(_hookId, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            StopHook();
        }
    }
}