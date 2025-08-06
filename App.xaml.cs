using System.Configuration;
using System.Data;
using System.Windows;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// This class handles application-level events and configuration
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// Application startup event handler
        /// Called when the application starts up
        /// </summary>
        /// <param name="e">Startup event arguments</param>
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            
            // Initialize any application-wide resources or settings here
            // For example: logging, configuration loading, etc.
        }

        /// <summary>
        /// Application exit event handler
        /// Called when the application is shutting down
        /// </summary>
        /// <param name="e">Exit event arguments</param>
        protected override void OnExit(ExitEventArgs e)
        {
            // Cleanup code can go here
            // For example: dispose resources, save settings, etc.
            
            base.OnExit(e);
        }
    }
}
