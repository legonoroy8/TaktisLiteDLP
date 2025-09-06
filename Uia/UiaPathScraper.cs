// Uia/UiaPathScraper.cs
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace TaktisLiteDLP.Uia
{
    /// <summary>
    /// Best-effort UIA scraper to discover either a full file path or a filename
    /// from the active window's UI tree. Runs on an STA worker with a timeout.
    /// </summary>
    public static class UiaPathScraper
    {
        /// <summary>
        /// Try scraping either a full filesystem path or, failing that, a filename token
        /// from the UIA tree rooted at the window 'hwnd'.
        /// </summary>
        /// <param name="hwnd">Foreground window handle</param>
        /// <param name="timeoutMs">Max time budget in milliseconds (e.g., 120)</param>
        /// <param name="fullPath">If found, a full filesystem path (C:\..., \\server\..., file:///...)</param>
        /// <param name="fileName">If found, a filename token like "Report.docx"</param>
        /// <param name="source">Short origin label for diagnostics (e.g. "UIA Name", "UIA Value")</param>
        /// <returns>true when either fullPath or fileName is produced; false otherwise</returns>
        public static bool TryScrapeWithTimeout(
            IntPtr hwnd,
            int timeoutMs,
            out string fullPath,
            out string fileName,
            out string source)
        {
            fullPath = "";
            fileName = "";
            source   = "UIA";

            if (hwnd == IntPtr.Zero) return false;

            try
            {
                using (var cts = new CancellationTokenSource(timeoutMs))
                {
                    // Use local variables to capture results from the thread
                    ScrapeResult threadResult = new ScrapeResult();
                    
                    var staThread = new Thread(() =>
                    {
                        try
                        {
                            threadResult = TryScrapeSTA(hwnd, cts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            // Expected when cancelled - do nothing
                        }
                    })
                    {
                        IsBackground = true
                    };
                    
                    staThread.SetApartmentState(ApartmentState.STA);
                    staThread.Start();
                    
                    // Wait for completion or timeout
                    if (staThread.Join(timeoutMs))
                    {
                        if (threadResult.success)
                        {
                            fullPath = threadResult.fullPath;
                            fileName = threadResult.fileName;
                            source = threadResult.source;
                            return !string.IsNullOrWhiteSpace(fullPath) || !string.IsNullOrWhiteSpace(fileName);
                        }
                    }
                    else
                    {
                        // Timeout occurred - signal cancellation
                        cts.Cancel();
                        // Give the thread a brief moment to clean up gracefully
                        staThread.Join(100);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Timeout occurred - this is expected behavior
            }
            catch (AggregateException ex) when (ex.InnerException is OperationCanceledException)
            {
                // Timeout occurred - this is expected behavior
            }
            catch
            {
                // Other exceptions - ignore and return false
            }

            return false;
        }

        // ----------------- STA worker -----------------
        
        /// <summary>
        /// Result structure for TryScrapeSTA method
        /// </summary>
        private struct ScrapeResult
        {
            public bool success;
            public string fullPath;
            public string fileName;
            public string source;
        }

        private static ScrapeResult TryScrapeSTA(IntPtr hwnd, CancellationToken cancellationToken)
        {
            var result = new ScrapeResult
            {
                success = false,
                fullPath = "",
                fileName = "",
                source = "UIA"
            };

            // Check for cancellation early
            cancellationToken.ThrowIfCancellationRequested();

            AutomationElement root;
            try
            {
                root = AutomationElement.FromHandle(hwnd);
            }
            catch
            {
                return result;
            }

            if (root == null) return result;

            // Fast checks on the root itself
            if (CheckElement(root, out var fullPath, out var fileName, out var source))
            {
                result.success = true;
                result.fullPath = fullPath;
                result.fileName = fileName;
                result.source = source;
                return result;
            }

            // Bounded breadth-first walk: keep it tiny and fast.
            // We'll look at up to ~200 elements max, shallow first.
            const int maxNodes = 200;
            var q = new Queue<AutomationElement>();
            EnqueueChildrenSafe(q, root, cancellationToken);

            int visited = 0;
            while (q.Count > 0 && visited < maxNodes)
            {
                // Check for cancellation periodically during the loop
                if (cancellationToken.IsCancellationRequested)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var el = q.Dequeue();
                visited++;

                if (CheckElement(el, out fullPath, out fileName, out source))
                {
                    result.success = true;
                    result.fullPath = fullPath;
                    result.fileName = fileName;
                    result.source = source;
                    return result;
                }

                EnqueueChildrenSafe(q, el, cancellationToken);
            }

            // Final check - if we found something, mark as successful
            if (!string.IsNullOrWhiteSpace(result.fullPath) || !string.IsNullOrWhiteSpace(result.fileName))
            {
                result.success = true;
            }

            return result;
        }

        private static void EnqueueChildrenSafe(Queue<AutomationElement> q, AutomationElement parent, CancellationToken cancellationToken)
        {
            try
            {
                // Check for cancellation before expensive UI Automation call
                cancellationToken.ThrowIfCancellationRequested();
                
                var children = parent.FindAll(TreeScope.Children, Condition.TrueCondition);
                // cap per-level breadth to keep scan cheap
                int cap = Math.Min(children?.Count ?? 0, 20);
                for (int i = 0; i < cap; i++)
                {
                    // Check cancellation periodically during child enumeration
                    if (i % 5 == 0) // Check every 5 items
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    
                    var child = children[i];
                    if (child != null) q.Enqueue(child);
                }
            }
            catch (OperationCanceledException)
            {
                // Re-throw cancellation to propagate it up
                throw;
            }
            catch { /* ignored */ }
        }

        // Heuristics to detect a filesystem path vs a filename.
        private static bool LooksLikeFullPath(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();

            // file:/// URLs or UNC or drive-rooted
            if (s.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.StartsWith(@"\\", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Length >= 3 && char.IsLetter(s[0]) && s[1] == ':' && (s[2] == '\\' || s[2] == '/')) return true;

            return false;
        }

        private static bool LooksLikeFilename(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim();

            // Must contain a dot and may not contain path separators
            if (!s.Contains('.')) return false;
            if (s.Contains('\\') || s.Contains('/')) return false;

            // Basic extension sanity: last token after dot is [1..10] letters/digits
            var idx = s.LastIndexOf('.');
            if (idx <= 0 || idx == s.Length - 1) return false;

            var ext = s.Substring(idx + 1);
            if (ext.Length == 0 || ext.Length > 10) return false;

            return true;
        }

        private static string CleanCandidate(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            // Strip common brackets/quotes around labels
            s = s.Trim().Trim('"').Trim('\'').Trim('[', ']').Trim();
            return s;
        }

        private static bool CheckElement(
            AutomationElement el,
            out string fullPath,
            out string fileName,
            out string source)
        {
            fullPath = "";
            fileName = "";
            source   = "UIA";

            try
            {
                // 1) Name
                var name = CleanCandidate(el.Current.Name ?? "");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    if (LooksLikeFullPath(name)) { fullPath = name; source = "UIA Name"; return true; }
                    if (LooksLikeFilename(name)) { fileName = name; source = "UIA Name"; /* keep scanning for full path */ }
                }

                // 2) ValuePattern (common for text boxes / address bars / read-only labels)
                if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
                {
                    var val = CleanCandidate(vp.Current.Value ?? "");
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (LooksLikeFullPath(val)) { fullPath = val; source = "UIA Value"; return true; }
                        if (LooksLikeFilename(val)) { fileName = val; source = "UIA Value"; }
                    }
                }

                // 3) HelpText (some apps put path hints here)
                var help = CleanCandidate(el.Current.HelpText ?? "");
                if (!string.IsNullOrWhiteSpace(help))
                {
                    if (LooksLikeFullPath(help)) { fullPath = help; source = "UIA HelpText"; return true; }
                    if (LooksLikeFilename(help)) { fileName = help; source = "UIA HelpText"; }
                }

                // 4) Legacy IAccessible name/value (appears via Name/Value above in most providers; keep as-is)

                // If we reached here and captured a filename but not a path, report success
                if (!string.IsNullOrWhiteSpace(fileName)) return true;
            }
            catch
            {
                // ignore flaky providers and keep scanning
            }

            return false;
        }
    }
}
