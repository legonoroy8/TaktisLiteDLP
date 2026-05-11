using System.Configuration;
using System.Data;
using System.Threading;
using System.Windows;
using System.IO;
using System;
using System.Linq;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// This class handles application-level events and configuration
    /// Issue #3: Prevents multiple instances of TaktisLiteDLP from running
    /// Handles initial setup UI flow to ensure proper authorization
    /// </summary>
    public partial class App : Application
    {
        #region Single Instance Handling
        
        /// <summary>
        /// Mutex used to ensure only one instance of the application runs at a time
        /// </summary>
        private static Mutex? _singleInstanceMutex;
        private const string MUTEX_NAME = "TaktisLiteDLP_SingleInstance_Mutex";
        private volatile bool _shutdownInitiated;
        private static readonly object _crashLogLock = new();
        [ThreadStatic] private static bool _inWriteCrashLog;
        
        #endregion
        
        #region Setup Tracking
        
        /// <summary>
        /// Flag file to track if initial setup has been completed
        /// </summary>
        private static readonly string SetupCompletedFlagFile = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "TaktisLiteDLP", "setup_completed.flag");
        
        #endregion
        /// <summary>
        /// Application startup event handler
        /// Called when the application starts up
        /// Issue #3: Implements single instance logic
        /// Enhanced: Added command line argument processing for --autorun
        /// </summary>
        /// <param name="e">Startup event arguments</param>
        protected override void OnStartup(StartupEventArgs e)
        {
            // Wire up crash logging before anything else
            AppDomain.CurrentDomain.UnhandledException += (s, ex) =>
            {
                var detail = ex.IsTerminating ? " [FATAL – process terminating]" : "";
                WriteCrashLog((ex.ExceptionObject?.ToString() ?? "unknown fatal error") + detail, "AppDomain");
            };
            DispatcherUnhandledException += (s, ex) =>
            {
                WriteCrashLog(ex.Exception?.ToString() ?? "unknown dispatcher error", "Dispatcher");
                ex.Handled = true;
                if (!_shutdownInitiated) { _shutdownInitiated = true; Shutdown(1); }
            };
            TaskScheduler.UnobservedTaskException += (s, ex) =>
            {
                WriteCrashLog(ex.Exception?.ToString() ?? "unknown task error", "TaskScheduler");
                ex.SetObserved();
            };

            // Check for autorun argument before any other processing
            bool isAutorun = e.Args != null && e.Args.Any(arg => 
                string.Equals(arg, "--autorun", StringComparison.OrdinalIgnoreCase));
            
            // Log startup mode for debugging
            System.Diagnostics.Debug.WriteLine($"TaktisLiteDLP starting - Autorun mode: {isAutorun}");
            
            // Issue #3: Check for single instance before proceeding
            if (!CheckSingleInstance())
            {
                if (!isAutorun)
                {
                    // Only show message for manual launches, not autorun to avoid startup popup
                    MessageBox.Show(
                        "TaktisLite DLP is already running.\n\n" +
                        "Only one instance of the application can run at a time for security reasons.\n\n" +
                        "Please check your system tray or taskbar for the running instance.",
                        "Application Already Running",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                    
                // Shutdown this instance
                Shutdown(0);
                return;
            }
            
            base.OnStartup(e);
            
            // Initialize any application-wide resources or settings here
            // For example: logging, configuration loading, etc.
            
            // Check if initial setup has been completed
            if (!IsSetupCompleted())
            {
                if (isAutorun)
                {
                    WriteCrashLog("Setup flag missing — autorun exited silently. Re-run setup or check: " + SetupCompletedFlagFile, "Setup");
                    Shutdown(0);
                    return;
                }
                // Show setup UI instead of main window
                ShowSetupUI();
            }
            else
            {
                // Normal startup - show main window
                StartupUri = new Uri("MainWindow.xaml", UriKind.Relative);
                
                // Store autorun flag for MainWindow to use
                if (isAutorun)
                {
                    Application.Current.Properties["IsAutorun"] = true;
                    System.Diagnostics.Debug.WriteLine("Autorun flag set for MainWindow");
                }
            }
        }

        /// <summary>
        /// Checks if this is the only instance of the application running.
        /// Issue #3: Single instance enforcement implementation
        /// </summary>
        /// <returns>True if this is the only instance, false if another instance is already running</returns>
        private static bool CheckSingleInstance()
        {
            try
            {
                // Try to create or open the mutex
                bool createdNew;
                _singleInstanceMutex = new Mutex(true, MUTEX_NAME, out createdNew);
                
                if (createdNew)
                {
                    // This is the first instance
                    return true;
                }
                else
                {
                    // Another instance is already running
                    _singleInstanceMutex?.Close();
                    _singleInstanceMutex = null;
                    return false;
                }
            }
            catch
            {
                // If there's an error creating the mutex, allow the application to run
                // This ensures the application doesn't fail to start due to mutex issues
                return true;
            }
        }
        
        /// <summary>
        /// Checks if the initial setup has been completed
        /// </summary>
        /// <returns>True if setup is completed, false otherwise</returns>
        private static bool IsSetupCompleted()
        {
            return File.Exists(SetupCompletedFlagFile);
        }
        
        /// <summary>
        /// Marks the initial setup as completed
        /// </summary>
        private static void MarkSetupCompleted()
        {
            try
            {
                // Ensure directory exists
                var directory = Path.GetDirectoryName(SetupCompletedFlagFile);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory!);
                }
                
                // Create setup completion flag file
                File.WriteAllText(SetupCompletedFlagFile, DateTime.Now.ToString());
            }
            catch
            {
                // Ignore errors in flag file creation
            }
        }
        
        /// <summary>
        /// Shows the setup UI and handles the setup flow
        /// </summary>
        private void ShowSetupUI()
        {
            try
            {
                // Add detailed logging
                System.Diagnostics.Debug.WriteLine("ShowSetupUI: Creating SetupWindow...");
                
                SetupWindow? setupWindow = null;
                try
                {
                    setupWindow = new SetupWindow();
                }
                catch (Exception ctorEx)
                {
                    // Show detailed error for constructor failure
                    MessageBox.Show(
                        $"Failed to create SetupWindow:\n\n{ctorEx.GetType().Name}: {ctorEx.Message}\n\n" +
                        $"Stack Trace:\n{ctorEx.StackTrace}\n\n" +
                        $"Inner Exception: {ctorEx.InnerException?.Message ?? "None"}",
                        "Setup Window Creation Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    throw;
                }
                
                System.Diagnostics.Debug.WriteLine("ShowSetupUI: SetupWindow created, showing dialog...");
                var result = setupWindow.ShowDialog();
                
                if (result == true)
                {
                    // Setup completed successfully
                    MarkSetupCompleted();
                    
                    // SetupWindow will handle MainWindow creation
                    // Do NOT create MainWindow here to avoid duplicates
                }
                else
                {
                    // Setup was cancelled or failed
                    MessageBox.Show(
                        "Initial setup is required to use TaktisLite DLP.\n\n" +
                        "The application will now close.",
                        "Setup Required",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    
                    Shutdown(0);
                }
            }
            catch (Exception ex)
            {
                // Show more detailed error information
                string innerException = ex.InnerException != null 
                    ? $"\n\nInner Exception: {ex.InnerException.GetType().Name}: {ex.InnerException.Message}" 
                    : "";
                
                MessageBox.Show(
                    $"An error occurred during setup:\n\n{ex.GetType().Name}: {ex.Message}{innerException}\n\n" +
                    $"Stack Trace:\n{ex.StackTrace}",
                    "Setup Error - Detailed Information",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                    
                Shutdown(1);
            }
        }
        
        /// <summary>
        /// Appends a timestamped entry to %LOCALAPPDATA%\TLDLP\crash.log.
        /// All errors are swallowed so this can be called from exception handlers safely.
        /// </summary>
        private static void WriteCrashLog(string message, string source)
        {
            if (_inWriteCrashLog) return;
            _inWriteCrashLog = true;
            try
            {
                var path = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TLDLP", "crash.log");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                lock (_crashLogLock)
                {
                    File.AppendAllText(path,
                        $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}] [{source}] {message}{Environment.NewLine}{Environment.NewLine}");
                }
            }
            catch { }
            finally { _inWriteCrashLog = false; }
        }

        /// <summary>
        /// Application exit event handler
        /// Called when the application is shutting down
        /// Issue #3: Cleanup single instance mutex
        /// Fixed: Ensure proper cleanup of all MainWindow components via PerformCompleteCleanup
        /// </summary>
        /// <param name="e">Exit event arguments</param>
        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                // Perform complete cleanup on MainWindow if it exists
                // This ensures all background services, hooks, and monitoring are properly disposed
                if (MainWindow is TaktisLiteDLP.MainWindow mainWindow)
                {
                    try
                    {
                        // Call PerformCompleteCleanup synchronously to ensure cleanup completes before exit
                        // Use Wait with timeout to prevent hanging during shutdown
                        mainWindow.PerformCompleteCleanup().Wait(TimeSpan.FromSeconds(10));
                    }
                    catch (Exception cleanupEx)
                    {
                        // Log cleanup error but don't prevent shutdown
                        System.Diagnostics.Debug.WriteLine($"Error during MainWindow cleanup: {cleanupEx.Message}");
                    }
                }
                
                // Issue #3: Clean up the single instance mutex
                if (_singleInstanceMutex != null)
                {
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Close();
                    _singleInstanceMutex = null;
                }
            }
            catch
            {
                // Ignore cleanup errors to prevent application exit issues
            }
            // Call base cleanup
            base.OnExit(e);
        }
    }
}
