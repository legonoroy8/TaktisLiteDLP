namespace TaktisLiteDLP.ComAdapters
{
    // Late-binding version (no hard reference to Office PIA).
    public sealed class WordPathResolver : IActiveDocPathResolver
    {
        public bool CanHandle(uint pid, string processPathLower)
            => processPathLower.EndsWith("\\winword.exe");

        public bool TryGetActiveDocumentPath(out string fullPath, out string source)
        {
            fullPath = ""; source = "Word COM";
            try
            {
                if (!ComHelpers.TryGetActiveObject("Word.Application", out var obj)) return false;
                dynamic app = obj;
                dynamic doc = app?.ActiveDocument;
                if (doc == null) return false;

                fullPath = (string)(doc.FullName ?? "");
                return !string.IsNullOrWhiteSpace(fullPath);
            }
            catch
            {
                return false;
            }
        }
    }
}
