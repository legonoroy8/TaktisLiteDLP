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

            var done = new ManualResetEventSlim(false);
            string resultPath = "";
            string resultSource = "";
            bool ok = false;

            Thread t = new Thread(() =>
            {
                try
                {
                    foreach (var r in _adapters)
                    {
                        try
                        {
                            if (!r.CanHandle(pid, processPathLower)) continue;
                            if (r.TryGetActiveDocumentPath(out var path, out var src))
                            {
                                if (!string.IsNullOrWhiteSpace(path))
                                {
                                    resultPath = path;
                                    resultSource = src;
                                    ok = true;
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
                finally
                {
                    done.Set();
                }
            });

            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();

            if (!done.Wait(timeoutMs))
            {
                try { t.Abort(); } catch { /* ignore */ }
                // timed out; ok remains false
            }

            if (ok)
            {
                fullPath = resultPath;
                source = resultSource;
            }

            return ok;
        }
    }
}
