using System;
using System.Linq;
using System.Threading;

namespace TaktisLiteDLP.ComAdapters
{
    public static class ComAdapterRegistry
    {
        // Add new resolvers here as you implement them.
        private static readonly IActiveDocPathResolver[] _adapters = new IActiveDocPathResolver[]
        {
            new WordPathResolver(),
            new ExcelPathResolver(),
            new PowerPointPathResolver(),
            new AccessPathResolver(),
            new OneNotePathResolver(),     // best-effort
            new AcrobatPathResolver(),     // full Acrobat only
            new LibreOfficePathResolver(),
            new VisualStudioPathResolver(),
            new PhotoshopPathResolver(),
            // new ExplorerContextResolver(), // optional; add when implemented
        };

        /// <summary>
        /// Try resolving active document path on an STA thread with a small timeout.
        /// Returns true only if a full local filesystem path is obtained.
        /// </summary>
        public static bool TryResolveWithTimeoutSTA(
            uint pid,
            string processPathLower,
            int timeoutMs,
            out string fullPath,
            out string source)
        {
            fullPath = "";
            source = "";

            using (var cts = new CancellationTokenSource(timeoutMs))
            {
                // Use local variables to capture results from the thread
                var result = new { path = "", source = "", success = false };
                
                var staThread = new Thread(() =>
                {
                    try
                    {
                        foreach (var r in _adapters)
                        {
                            // Check for cancellation periodically
                            if (cts.Token.IsCancellationRequested)
                                return;
                                
                            try
                            {
                                if (!r.CanHandle(pid, processPathLower)) continue;
                                if (r.TryGetActiveDocumentPath(out var path, out var src))
                                {
                                    if (!string.IsNullOrWhiteSpace(path))
                                    {
                                        result = new { path = path, source = src, success = true };
                                        break;
                                    }
                                }
                            }
                            catch
                            {
                                // Adapter failed — keep trying others
                            }
                        }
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
                    if (result.success)
                    {
                        fullPath = result.path;
                        source = result.source;
                        return true;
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

            return false;
        }
    }
}
