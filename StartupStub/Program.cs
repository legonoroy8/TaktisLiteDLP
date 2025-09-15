using System;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;

namespace TaktisLiteDLP.StartupStub
{
    /// <summary>
    /// Startup stub for Taktis Lite DLP
    /// This executable exists only to provide visibility in Windows Startup Apps.
    /// The real DLP is launched via Windows Task Scheduler with elevated privileges.
    /// </summary>
    internal class Program
    {
        private const string TaskName = "TaktisLiteDLP_AutoStart";

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                bool quiet = args.Any(a => a.Equals("--quiet", StringComparison.OrdinalIgnoreCase));

                // Check if the scheduled task exists and is enabled
                if (IsScheduledTaskRunning())
                {
                    // Everything OK — the real DLP will be launched by Task Scheduler
                    // Exit quickly to avoid delaying startup
                    return 0;
                }

                // Task is missing or disabled - notify user if not in quiet mode
                if (!quiet)
                {
                    ShowTaskMissingAlert();
                }

                return 1; // Indicate task is missing
            }
            catch (Exception ex)
            {
                // Log error but don't show to user during startup
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TaktisLiteDLP_Stub_Error.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} - Startup stub error: {ex.Message}\n");
                return 2;
            }
        }

        /// <summary>
        /// Check if the scheduled task exists and is properly configured
        /// </summary>
        private static bool IsScheduledTaskRunning()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = $"/Query /TN \"{TaskName}\" /V /FO LIST",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                using var process = Process.Start(psi);
                if (process == null) return false;

                string output = process.StandardOutput.ReadToEnd();
                bool exited = process.WaitForExit(3000); // 3 second timeout
                
                if (!exited)
                {
                    process.Kill();
                    return false;
                }

                bool exists = process.ExitCode == 0;
                if (!exists) return false;

                // Check that the task is not disabled and has logon trigger
                bool disabled = output.IndexOf("Disabled", StringComparison.OrdinalIgnoreCase) >= 0;
                bool hasLogonTrigger = output.IndexOf("At log on", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                      output.IndexOf("At logon", StringComparison.OrdinalIgnoreCase) >= 0;

                return exists && !disabled && hasLogonTrigger;
            }
            catch
            {
                // If we can't check the task, assume it's missing
                return false;
            }
        }

        /// <summary>
        /// Show alert to user that they need to start TaktisLiteDLP.exe manually
        /// </summary>
        private static void ShowTaskMissingAlert()
        {
            try
            {
                // Use MessageBox.Show for a simple, reliable alert
                MessageBox.Show(
                    "Taktis Lite DLP startup task is missing or disabled.\n\n" +
                    "Please start TaktisLiteDLP.exe manually to restore protection.\n\n" +
                    "You can also re-enable startup in the application Settings.",
                    "Taktis Lite DLP - Manual Start Required",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch
            {
                // If WPF MessageBox fails, try alternative notification
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "mshta.exe",
                        Arguments = "javascript:alert('Taktis Lite DLP: Startup task missing. Please start TaktisLiteDLP.exe manually.');close();",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    });
                }
                catch
                {
                    // If all else fails, just exit silently
                }
            }
        }
    }
}