using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using TaktisLiteDLP;

namespace TaktisLiteDLP
{
    /// <summary>
    /// Generates dynamic system tray icons with status overlays
    /// Provides visual feedback for protection status and activity
    /// </summary>
    public class TrayIconGenerator : IDisposable
    {
        #region Fields

        private readonly Logger? _logger;
        private Icon? _baseIcon;
        private Icon? _protectedIcon;
        private Icon? _unprotectedIcon;
        private Icon? _activityIcon;
        private bool _disposed = false;

        // Icon cache
        private readonly object _iconCacheLock = new object();
        private Icon? _cachedProtectedIcon;
        private Icon? _cachedUnprotectedIcon;
        private Icon? _cachedActivityIcon;

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes the tray icon generator
        /// </summary>
        /// <param name="logger">Logger instance for debugging</param>
        public TrayIconGenerator(Logger? logger = null)
        {
            _logger = logger;

            try
            {
                LoadBaseIcon();
                GenerateStatusIcons();
                _logger?.LogEvent("TrayIconGenerator initialized successfully", "TrayIconGenerator");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error initializing TrayIconGenerator: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                throw;
            }
        }

        #endregion

        #region Public Methods

        /// <summary>
        /// Generates an icon based on protection status and activity
        /// </summary>
        /// <param name="isProtected">Whether protection is active</param>
        /// <param name="hasActivity">Whether there's recent protection activity</param>
        /// <returns>Generated icon for the current state</returns>
        public Icon GenerateIcon(bool isProtected, bool hasActivity = false)
        {
            try
            {
                lock (_iconCacheLock)
                {
                    // Return cached icons if available
                    if (hasActivity && _cachedActivityIcon != null)
                    {
                        _logger?.LogEvent("Returning cached activity icon", "TrayIconGenerator");
                        return _cachedActivityIcon;
                    }
                    
                    if (isProtected && _cachedProtectedIcon != null)
                    {
                        _logger?.LogEvent("Returning cached protected icon", "TrayIconGenerator");
                        return _cachedProtectedIcon;
                    }
                    
                    if (!isProtected && _cachedUnprotectedIcon != null)
                    {
                        _logger?.LogEvent("Returning cached unprotected icon", "TrayIconGenerator");
                        return _cachedUnprotectedIcon;
                    }

                    // Generate new icon if not cached
                    var icon = GenerateNewIcon(isProtected, hasActivity);
                    
                    // Cache the generated icon
                    if (hasActivity)
                    {
                        _cachedActivityIcon = icon;
                    }
                    else if (isProtected)
                    {
                        _cachedProtectedIcon = icon;
                    }
                    else
                    {
                        _cachedUnprotectedIcon = icon;
                    }

                    _logger?.LogEvent($"Generated new icon - Protected: {isProtected}, Activity: {hasActivity}", "TrayIconGenerator");
                    return icon;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error generating icon: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                
                // Return base icon as fallback
                return _baseIcon ?? CreateFallbackIcon();
            }
        }

        /// <summary>
        /// Clears the icon cache to force regeneration
        /// </summary>
        public void ClearCache()
        {
            try
            {
                lock (_iconCacheLock)
                {
                    _cachedProtectedIcon?.Dispose();
                    _cachedUnprotectedIcon?.Dispose();
                    _cachedActivityIcon?.Dispose();

                    _cachedProtectedIcon = null;
                    _cachedUnprotectedIcon = null;
                    _cachedActivityIcon = null;

                    _logger?.LogEvent("Icon cache cleared", "TrayIconGenerator");
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error clearing icon cache: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// Loads the base icon from the application resources
        /// </summary>
        private void LoadBaseIcon()
        {
            try
            {
                // First try to load from logo.ico if it exists
                var icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logo.ico");
                if (File.Exists(icoPath))
                {
                    _baseIcon = new Icon(icoPath);
                    _logger?.LogEvent("Base icon loaded from logo.ico", "TrayIconGenerator");
                    return;
                }

                // Try to load from logo.png and convert to icon
                var pngPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logo.png");
                if (File.Exists(pngPath))
                {
                    using (var bitmap = new Bitmap(pngPath))
                    {
                        _baseIcon = ConvertBitmapToIcon(bitmap, 16); // System tray icons are typically 16x16
                        _logger?.LogEvent("Base icon loaded from logo.png and converted", "TrayIconGenerator");
                        return;
                    }
                }

                // Create a fallback icon if no logo files are found
                _baseIcon = CreateFallbackIcon();
                _logger?.LogEvent("Created fallback icon - no logo files found", "TrayIconGenerator", LogLevel.Warning);
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error loading base icon: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                _baseIcon = CreateFallbackIcon();
            }
        }

        /// <summary>
        /// Generates status-specific icons with overlays
        /// </summary>
        private void GenerateStatusIcons()
        {
            try
            {
                if (_baseIcon == null)
                {
                    _logger?.LogEvent("Cannot generate status icons - base icon is null", "TrayIconGenerator", LogLevel.Warning);
                    return;
                }

                // Generate protected icon (green shield overlay)
                _protectedIcon = GenerateIconWithOverlay(_baseIcon, CreateShieldOverlay(Color.FromArgb(46, 204, 113)));
                
                // Generate unprotected icon (red warning overlay)
                _unprotectedIcon = GenerateIconWithOverlay(_baseIcon, CreateWarningOverlay(Color.FromArgb(231, 76, 60)));
                
                // Generate activity icon (blue pulse overlay)
                _activityIcon = GenerateIconWithOverlay(_baseIcon, CreateActivityOverlay(Color.FromArgb(52, 152, 219)));

                _logger?.LogEvent("Status icons generated successfully", "TrayIconGenerator");
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error generating status icons: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
            }
        }

        /// <summary>
        /// Generates a new icon based on status and activity
        /// </summary>
        /// <param name="isProtected">Protection status</param>
        /// <param name="hasActivity">Activity indicator</param>
        /// <returns>Generated icon</returns>
        private Icon GenerateNewIcon(bool isProtected, bool hasActivity)
        {
            if (_baseIcon == null)
            {
                return CreateFallbackIcon();
            }

            if (hasActivity && _activityIcon != null)
            {
                return CloneIcon(_activityIcon);
            }

            if (isProtected && _protectedIcon != null)
            {
                return CloneIcon(_protectedIcon);
            }

            if (!isProtected && _unprotectedIcon != null)
            {
                return CloneIcon(_unprotectedIcon);
            }

            // Fallback to base icon
            return CloneIcon(_baseIcon);
        }

        /// <summary>
        /// Generates an icon with an overlay bitmap
        /// </summary>
        /// <param name="baseIcon">Base icon to overlay</param>
        /// <param name="overlay">Overlay bitmap</param>
        /// <returns>Combined icon</returns>
        private Icon GenerateIconWithOverlay(Icon baseIcon, Bitmap overlay)
        {
            try
            {
                using (var bitmap = new Bitmap(16, 16))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    // Set high quality rendering
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;

                    // Draw base icon
                    graphics.DrawIcon(baseIcon, 0, 0);

                    // Draw overlay
                    graphics.DrawImage(overlay, 8, 8, 8, 8); // Bottom right corner

                    return ConvertBitmapToIcon(bitmap, 16);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error generating icon with overlay: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                return CloneIcon(baseIcon);
            }
        }

        /// <summary>
        /// Creates a shield overlay bitmap for protected status
        /// </summary>
        /// <param name="color">Shield color</param>
        /// <returns>Shield overlay bitmap</returns>
        private Bitmap CreateShieldOverlay(Color color)
        {
            var bitmap = new Bitmap(8, 8);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                
                // Create shield shape
                var points = new PointF[]
                {
                    new PointF(4, 0),   // Top center
                    new PointF(7, 2),   // Top right
                    new PointF(7, 5),   // Middle right
                    new PointF(4, 8),   // Bottom center
                    new PointF(1, 5),   // Middle left
                    new PointF(1, 2)    // Top left
                };

                using (var brush = new SolidBrush(color))
                using (var pen = new Pen(Color.White, 0.5f))
                {
                    graphics.FillPolygon(brush, points);
                    graphics.DrawPolygon(pen, points);
                }

                // Add checkmark
                using (var pen = new Pen(Color.White, 1.0f))
                {
                    graphics.DrawLine(pen, 2, 4, 3, 5);
                    graphics.DrawLine(pen, 3, 5, 6, 2);
                }
            }
            
            return bitmap;
        }

        /// <summary>
        /// Creates a warning overlay bitmap for unprotected status
        /// </summary>
        /// <param name="color">Warning color</param>
        /// <returns>Warning overlay bitmap</returns>
        private Bitmap CreateWarningOverlay(Color color)
        {
            var bitmap = new Bitmap(8, 8);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                
                // Create triangle shape
                var points = new PointF[]
                {
                    new PointF(4, 1),   // Top center
                    new PointF(7, 7),   // Bottom right
                    new PointF(1, 7)    // Bottom left
                };

                using (var brush = new SolidBrush(color))
                using (var pen = new Pen(Color.White, 0.5f))
                {
                    graphics.FillPolygon(brush, points);
                    graphics.DrawPolygon(pen, points);
                }

                // Add exclamation mark
                using (var pen = new Pen(Color.White, 1.0f))
                {
                    graphics.DrawLine(pen, 4, 3, 4, 5); // Exclamation line
                    graphics.FillRectangle(Brushes.White, 3.5f, 5.5f, 1, 1); // Exclamation dot
                }
            }
            
            return bitmap;
        }

        /// <summary>
        /// Creates an activity overlay bitmap for active monitoring
        /// </summary>
        /// <param name="color">Activity color</param>
        /// <returns>Activity overlay bitmap</returns>
        private Bitmap CreateActivityOverlay(Color color)
        {
            var bitmap = new Bitmap(8, 8);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                
                // Create circle
                using (var brush = new SolidBrush(color))
                using (var pen = new Pen(Color.White, 0.5f))
                {
                    graphics.FillEllipse(brush, 1, 1, 6, 6);
                    graphics.DrawEllipse(pen, 1, 1, 6, 6);
                }

                // Add pulse effect (inner circle)
                using (var brush = new SolidBrush(Color.FromArgb(100, Color.White)))
                {
                    graphics.FillEllipse(brush, 2.5f, 2.5f, 3, 3);
                }
            }
            
            return bitmap;
        }

        /// <summary>
        /// Converts a bitmap to an icon
        /// </summary>
        /// <param name="bitmap">Source bitmap</param>
        /// <param name="size">Icon size</param>
        /// <returns>Generated icon</returns>
        private Icon ConvertBitmapToIcon(Bitmap bitmap, int size)
        {
            try
            {
                using (var resized = new Bitmap(bitmap, size, size))
                {
                    return Icon.FromHandle(resized.GetHicon());
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error converting bitmap to icon: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                return CreateFallbackIcon();
            }
        }

        /// <summary>
        /// Creates a fallback icon when no logo is available
        /// </summary>
        /// <returns>Simple fallback icon</returns>
        private Icon CreateFallbackIcon()
        {
            try
            {
                using (var bitmap = new Bitmap(16, 16))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    
                    // Create a simple "T" icon for Taktis
                    using (var brush = new SolidBrush(Color.FromArgb(0, 168, 168))) // Teal color
                    using (var pen = new Pen(Color.White, 1))
                    {
                        // Fill background circle
                        graphics.FillEllipse(brush, 1, 1, 14, 14);
                        graphics.DrawEllipse(pen, 1, 1, 14, 14);
                        
                        // Draw "T" letter
                        using (var whiteBrush = new SolidBrush(Color.White))
                        {
                            // Top horizontal line
                            graphics.FillRectangle(whiteBrush, 4, 4, 8, 2);
                            // Vertical line
                            graphics.FillRectangle(whiteBrush, 7, 4, 2, 8);
                        }
                    }
                    
                    return ConvertBitmapToIcon(bitmap, 16);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error creating fallback icon: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                
                // Ultimate fallback - return system application icon
                return SystemIcons.Application;
            }
        }

        /// <summary>
        /// Creates a copy of an icon
        /// </summary>
        /// <param name="source">Source icon</param>
        /// <returns>Cloned icon</returns>
        private Icon CloneIcon(Icon source)
        {
            try
            {
                using (var bitmap = source.ToBitmap())
                {
                    return ConvertBitmapToIcon(bitmap, 16);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogEvent($"Error cloning icon: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                return source; // Return original if cloning fails
            }
        }

        #endregion

        #region IDisposable Implementation

        /// <summary>
        /// Disposes the icon generator resources
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Protected dispose method
        /// </summary>
        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                try
                {
                    lock (_iconCacheLock)
                    {
                        _baseIcon?.Dispose();
                        _protectedIcon?.Dispose();
                        _unprotectedIcon?.Dispose();
                        _activityIcon?.Dispose();
                        
                        _cachedProtectedIcon?.Dispose();
                        _cachedUnprotectedIcon?.Dispose();
                        _cachedActivityIcon?.Dispose();

                        _baseIcon = null;
                        _protectedIcon = null;
                        _unprotectedIcon = null;
                        _activityIcon = null;
                        
                        _cachedProtectedIcon = null;
                        _cachedUnprotectedIcon = null;
                        _cachedActivityIcon = null;
                    }

                    _logger?.LogEvent("TrayIconGenerator disposed", "TrayIconGenerator");
                }
                catch (Exception ex)
                {
                    _logger?.LogEvent($"Error disposing TrayIconGenerator: {ex.Message}", "TrayIconGenerator", LogLevel.Error);
                }

                _disposed = true;
            }
        }

        #endregion
    }
}
