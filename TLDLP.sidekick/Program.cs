using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace TLDLP.sidekick
{
    class Program
    {
        // Phase 1 Step 3: Windows API for power throttling control
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(
            IntPtr hProcess,
            int ProcessInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
            int ProcessInformationSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        private const int PROCESS_INFORMATION_CLASS_POWER_THROTTLING = 4;
        private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;
        
        const int CheckIntervalMs = 3000;
        const int MaxBackoffMs = 30000;

        static int Main(string[] args)
        {
            try
            {
                string mainExePath = GetArg(args, "--main-path") 
                                     ?? Path.Combine(AppContext.BaseDirectory, "TaktisLiteDLP.exe");
                string mainProcessName = GetArg(args, "--main-name") ?? "TaktisLiteDLP";

                string sid = WindowsIdentity.GetCurrent()?.User?.Value ?? "UNKNOWN";
                using var mutex = new Mutex(false, $@"Local\TLDLP_SIDEKICK_{sid}", out bool createdNew);
                if (!createdNew)
                {
                    // Another sidekick instance is already running
                    return 0;
                }

                using var exitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\TLDLP_EXIT_{sid}");
                string sentinel = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TLDLP", "clean_shutdown.flag");
                
                Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);

                int backoff = 1000;
                string logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TLDLP", "watchdog.log");

                LogMessage(logPath, "Sidekick watchdog started");
                
                // Phase 1 Step 3: Disable power throttling and set process priority
                DisablePowerThrottling(logPath);
                SetProcessPriority(logPath);

                while (true)
                {
                    // Check if we should exit
                    if (exitEvent.WaitOne(0) || File.Exists(sentinel))
                    {
                        LogMessage(logPath, "Clean shutdown signal received, exiting");
                        return 0;
                    }

                    // Check if main app is alive
                    bool mainAlive = false;
                    foreach (var p in Process.GetProcessesByName(mainProcessName))
                    {
                        try 
                        { 
                            if (!p.HasExited) 
                                mainAlive = true; 
                        }
                        catch { /* Process may have exited between enumeration and check */ }
                        finally 
                        { 
                            p.Dispose(); 
                        }
                        if (mainAlive) break;
                    }

                    // Restart main app if not alive and not clean shutdown
                    if (!mainAlive && !File.Exists(sentinel))
                    {
                        try
                        {
                            LogMessage(logPath, $"Main app not detected, restarting: {mainExePath}");
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = mainExePath,
                                UseShellExecute = true,
                                WorkingDirectory = Path.GetDirectoryName(mainExePath)!
                            });
                            backoff = 1000; // Reset backoff on successful start
                        }
                        catch (Exception ex)
                        {
                            LogMessage(logPath, $"Failed to restart main app: {ex.Message}");
                            backoff = Math.Min(backoff * 2, MaxBackoffMs);
                        }
                    }

                    Thread.Sleep(Math.Max(CheckIntervalMs, backoff));
                }
            }
            catch (Exception ex)
            {
                string logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TLDLP", "watchdog.log");
                LogMessage(logPath, $"Fatal error: {ex.Message}");
                return 1;
            }
        }

        static string? GetArg(string[] args, string key)
        {
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                    return (i + 1 < args.Length) ? args[i + 1] : null;
            return null;
        }

        static void LogMessage(string logPath, string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                string entry = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] {message}\n";
                File.AppendAllText(logPath, entry);
            }
            catch { /* Best effort logging */ }
        }
        
        /// <summary>
        /// Phase 1 Step 3: Disable Windows power throttling (Efficiency Mode)
        /// Prevents Windows from suspending this process to save power
        /// </summary>
        private static void DisablePowerThrottling(string logPath)
        {
            try
            {
                var throttling = new PROCESS_POWER_THROTTLING_STATE
                {
                    Version = 1,
                    ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask = 0 // 0 = disable throttling
                };

                bool success = SetProcessInformation(
                    Process.GetCurrentProcess().Handle,
                    PROCESS_INFORMATION_CLASS_POWER_THROTTLING,
                    ref throttling,
                    Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
                    
                if (success)
                {
                    LogMessage(logPath, "Power throttling disabled successfully");
                }
                else
                {
                    LogMessage(logPath, "Warning: Could not disable power throttling");
                }
            }
            catch (Exception ex)
            {
                LogMessage(logPath, $"Power throttling disable failed: {ex.Message}");
            }
        }
        
        /// <summary>
        /// Phase 1 Step 3: Set process priority to keep sidekick responsive
        /// </summary>
        private static void SetProcessPriority(string logPath)
        {
            try
            {
                Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.AboveNormal;
                LogMessage(logPath, "Process priority set to AboveNormal");
            }
            catch (Exception ex)
            {
                LogMessage(logPath, $"Failed to set process priority: {ex.Message}");
            }
        }
    }
}
