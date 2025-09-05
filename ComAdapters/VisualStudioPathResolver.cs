// ComAdapters/VisualStudioPathResolver.cs
namespace TaktisLiteDLP.ComAdapters
{
    public sealed class VisualStudioPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\devenv.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "VS DTE";
            var progIds = new[]
            {
                "VisualStudio.DTE.17.0","VisualStudio.DTE.16.0","VisualStudio.DTE.15.0",
                "VisualStudio.DTE.14.0","VisualStudio.DTE.12.0"
            };
            foreach (var id in progIds)
            {
                try
                {
                    if (!ComHelpers.TryGetActiveObject(id, out var obj)) continue;
                    dynamic dte = obj;
                    dynamic doc = dte?.ActiveDocument;
                    if (doc == null) continue;
                    fullPath = (string)doc.FullName;
                    if (!string.IsNullOrWhiteSpace(fullPath)) return true;
                }
                catch { /* try next */ }
            }
            return false;
        }
    }
}
